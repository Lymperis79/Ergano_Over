using System.Security.Claims;
using System.Data;
using System.Collections.Concurrent;
using ErganiManager.Core;
using ErganiManager.Core.Interfaces;
using ErganiManager.Core.Models;
using ErganiManager.Core.Services;
using ErganiManager.ErganiApi;
using ErganiManager.Licensing;
using ErganiManager.Data;
using ErganiManager.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using ErganiManager.LocalCache;
using ErganiManager.LocalCache.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection.Extensions;

// The API runs in a separate process from the desktop UI; load the same machine-bound licence before Core checks menu access.
var isMenuLicensed = LoadMobileLicense();

var builder = WebApplication.CreateBuilder(args);

// Keep the PFX outside the repository and supply its password through protected
// deployment configuration (for example, environment variables).
var httpsCertificatePath = builder.Configuration["ErganiMobileApi:Https:CertificatePath"];
var httpsCertificatePassword = builder.Configuration["ErganiMobileApi:Https:CertificatePassword"];

if (string.IsNullOrWhiteSpace(httpsCertificatePath))
{
    throw new InvalidOperationException(
        "Mobile API HTTPS certificate path is not configured. Set " +
        "ErganiMobileApi__Https__CertificatePath.");
}

if (string.IsNullOrWhiteSpace(httpsCertificatePassword))
{
    throw new InvalidOperationException(
        "Mobile API HTTPS certificate password is not configured. Set " +
        "ErganiMobileApi__Https__CertificatePassword.");
}

httpsCertificatePath = Path.GetFullPath(httpsCertificatePath);
if (!File.Exists(httpsCertificatePath))
{
    throw new FileNotFoundException(
        "The configured Mobile API HTTPS certificate file was not found.",
        httpsCertificatePath);
}

builder.WebHost.ConfigureKestrel(options =>
{
    // HTTP is retained only for HTTPS redirection; authenticated API traffic
    // must use the HTTPS endpoint.
    options.ListenAnyIP(5000);
    options.ListenAnyIP(5001, listenOptions =>
        listenOptions.UseHttps(httpsCertificatePath, httpsCertificatePassword));
});

// Honor forwarded client IP/protocol only from explicitly trusted reverse proxies.
var knownProxyAddresses = builder.Configuration
    .GetSection("ErganiMobileApi:ForwardedHeaders:KnownProxies")
    .Get<string[]>() ?? Array.Empty<string>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    foreach (var address in knownProxyAddresses)
    {
        if (IPAddress.TryParse(address, out var parsed))
            options.KnownProxies.Add(parsed);
    }
});
builder.Services.AddHttpsRedirection(options => options.HttpsPort = 5001);

// This host is intended to run beside the existing Ergani II installation and
// use its configured database. It deliberately reuses Core services.
builder.Services.AddLogging();
builder.Services.AddErganiManagerCore();
builder.Services.AddErganiApiClient();

// Distributed login alerts are handled outside the request pipeline with fresh DI scopes.
builder.Services.AddSingleton<MobileLoginAlertQueue>();
builder.Services.AddHostedService<MobileLoginAlertBackgroundService>();

// A server can handle many mobile users concurrently. The desktop app uses a
// process-wide context; the API must instead have one context per HTTP request.
builder.Services.RemoveAll<ICompanyContext>();
builder.Services.AddScoped<ICompanyContext, CompanyContextService>();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "__Host-ErganiMobile";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.Events.OnValidatePrincipal = async context =>
        {
            const string startedClaim = "session_started_utc";
            var authenticatedPrincipal = context.Principal;
            if (authenticatedPrincipal?.Identity is not ClaimsIdentity identity)
            {
                context.RejectPrincipal();
                return;
            }
            var startedText = authenticatedPrincipal.FindFirstValue(startedClaim);
            if (!long.TryParse(startedText, out var startedTicks) ||
                DateTime.UtcNow - new DateTime(startedTicks, DateTimeKind.Utc) > TimeSpan.FromHours(24))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            if (!int.TryParse(authenticatedPrincipal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                context.RejectPrincipal();
                return;
            }

            var activeCompanyText = authenticatedPrincipal.FindFirstValue("active_company_id");
            var cacheKey = $"{userId}:{activeCompanyText ?? string.Empty}";
            var hasCached = MobileSessionValidationCache.TryGet(
                cacheKey, out var cachedClaims, out var cacheIsFresh);

            if (hasCached && cacheIsFresh)
            {
                ApplyCachedMobileClaims(context, identity, authenticatedPrincipal, cachedClaims);
                return;
            }

            try
            {
                var connectionState = context.HttpContext.RequestServices
                    .GetRequiredService<IConnectionStateService>();
                var state = await connectionState.EvaluateAsync();
                if (state != AppConnectionState.Normal)
                {
                    if (hasCached)
                    {
                        ApplyCachedMobileClaims(context, identity, authenticatedPrincipal, cachedClaims);
                        return;
                    }

                    context.RejectPrincipal();
                    return;
                }

                await using var db = new AppDbContext(connectionState.GetDbOptions());
                var user = await db.Users
                    .Include(u => u.Company)
                    .Include(u => u.Branch)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Id == userId && u.IsActive);
                if (user is null ||
                    (user.CompanyId.HasValue && (user.Company is null || !user.Company.IsActive)) ||
                    (user.BranchId.HasValue &&
                        (user.Branch is null || !user.Branch.IsActive ||
                         user.Branch.CompanyId != user.CompanyId)))
                {
                    MobileSessionValidationCache.Remove(cacheKey);
                    context.RejectPrincipal();
                    return;
                }

                var role = user.Role.ToAppRole();
                var claims = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    [ClaimTypes.Name] = user.Username,
                    [ClaimTypes.Role] = role.ToString(),
                    ["company_id"] = user.CompanyId?.ToString(),
                    ["company_name"] = user.Company?.Name,
                    ["branch_id"] = user.BranchId?.ToString(),
                    ["branch_name"] = user.Branch?.Name,
                    ["allowed_menus"] = user.AllowedMenus
                };

                // A super-admin's selected company is separate from their account company.
                if (role == AppUserRole.Admin &&
                    int.TryParse(activeCompanyText, out var activeCompanyId))
                {
                    var activeCompany = await db.Companies.AsNoTracking()
                        .Where(x => x.Id == activeCompanyId && x.IsActive)
                        .Select(x => new { x.Id, x.Name })
                        .FirstOrDefaultAsync();
                    claims["active_company_id"] = activeCompany?.Id.ToString();
                    claims["active_company_name"] = activeCompany?.Name;
                }
                else
                {
                    claims["active_company_id"] = null;
                    claims["active_company_name"] = null;
                }

                var changed = false;
                foreach (var claim in claims)
                    changed |= SetClaim(identity, claim.Key, claim.Value);

                MobileSessionValidationCache.Store(cacheKey, claims);
                if (changed)
                {
                    context.ReplacePrincipal(authenticatedPrincipal);
                    context.ShouldRenew = true;
                }
            }
            catch (Exception ex)
            {
                var logger = context.HttpContext.RequestServices
                    .GetRequiredService<ILoggerFactory>().CreateLogger("MobileCookieValidation");
                if (hasCached)
                {
                    logger.LogWarning(ex,
                        "Mobile session database validation failed; using the last successful validation for up to 60 seconds.");
                    ApplyCachedMobileClaims(context, identity, authenticatedPrincipal, cachedClaims);
                    return;
                }

                logger.LogError(ex, "Could not validate the mobile session against the user database.");
                context.RejectPrincipal();
            }
        };
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();

// Mobile login failures are throttled by source IP and normalized username.


var app = builder.Build();

// Process trusted proxy metadata before HSTS and HTTPS redirection.
app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
    app.UseHsts();

app.UseHttpsRedirection();
app.UseAuthentication();

// Rehydrate the existing Core session model for this request. Core services
// continue to enforce company scoping using ICompanyContext.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var contextService = context.RequestServices.GetRequiredService<ICompanyContext>();
        var userId = int.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;
        var roleText = context.User.FindFirstValue(ClaimTypes.Role);
        var companyIdText = context.User.FindFirstValue("company_id");
        var branchIdText = context.User.FindFirstValue("branch_id");
        var session = new UserSession
        {
            UserId = userId,
            Username = context.User.Identity.Name ?? string.Empty,
            Role = Enum.TryParse<AppUserRole>(roleText, out var role) ? role : AppUserRole.Limited,
            CompanyId = int.TryParse(companyIdText, out var cid) ? cid : null,
            CompanyName = context.User.FindFirstValue("company_name"),
            BranchId = int.TryParse(branchIdText, out var bid) ? bid : null,
            BranchName = context.User.FindFirstValue("branch_name"),
            AllowedMenus = Enum.TryParse<AppUserRole>(roleText, out var mobileRole) && mobileRole == AppUserRole.Operator
                ? new HashSet<string>(StringComparer.Ordinal) { MenuKeys.Terminal }
                : MenuKeys.Parse(context.User.FindFirstValue("allowed_menus")),
            IsOfflineSession = false
        };
        contextService.SetSession(session);

        // Keep a super-admin's identity (CompanyId == null) separate from the
        // company currently selected for this request.
        var activeCompanyIdText = context.User.FindFirstValue("active_company_id");
        var activeCompanyName = context.User.FindFirstValue("active_company_name");
        if (session.IsSuperAdmin &&
            int.TryParse(activeCompanyIdText, out var activeCompanyId) &&
            !string.IsNullOrWhiteSpace(activeCompanyName))
        {
            contextService.SwitchCompany(activeCompanyId, activeCompanyName);
        }
    }

    await next();
});

app.UseAuthorization();

app.MapGet("/api/mobile/health", () => Results.Ok(new { status = "ok", service = "ErganiManager.MobileApi" }));

app.MapPost("/api/mobile/login", async Task<IResult> (
    LoginRequest request, IAuthService auth, MobileLoginAlertQueue alertQueue,
    HttpContext http, ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        return Results.BadRequest(new { message = "Username and password are required." });

    var remoteIp = MobileLoginAttemptLimiter.GetClientIpKey(http.Connection.RemoteIpAddress);
    var throttle = MobileLoginAttemptLimiter.Check(remoteIp, request.Username);
    if (throttle.Blocked)
    {
        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(throttle.RetryAfter.TotalSeconds)).ToString();
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    var result = await auth.LoginAsync(request.Username, request.Password);
    if (!result.Success || result.Session is null)
    {
        MobileLoginAttemptLimiter.RecordFailure(
            remoteIp, request.Username, logger, alertQueue);
        return Results.Unauthorized();
    }

    MobileLoginAttemptLimiter.ClearIpUsernameFailures(remoteIp, request.Username);

    // Offline-cache login is intentionally not accepted for remote access.
    // A mobile client must reach the authoritative company database.
    if (result.Session.IsOfflineSession)
    {
        auth.Logout();
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    var session = result.Session;
    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, session.UserId.ToString()),
        new(ClaimTypes.Name, session.Username),
        new(ClaimTypes.Role, session.Role.ToString())
    };
    if (session.CompanyId.HasValue) claims.Add(new("company_id", session.CompanyId.Value.ToString()));
    if (!string.IsNullOrWhiteSpace(session.CompanyName)) claims.Add(new("company_name", session.CompanyName));
    if (session.BranchId.HasValue) claims.Add(new("branch_id", session.BranchId.Value.ToString()));
    if (!string.IsNullOrWhiteSpace(session.BranchName)) claims.Add(new("branch_name", session.BranchName));
    if (session.AllowedMenus is not null) claims.Add(new("allowed_menus", string.Join(",", session.AllowedMenus)));

    claims.Add(new Claim("session_started_utc", DateTime.UtcNow.Ticks.ToString()));
    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    return Results.Ok(new MobileSessionResponse(session.Username, session.Role.ToString(),
        session.CompanyId, session.CompanyName, session.BranchId, session.BranchName,
        (session.Role == AppUserRole.Operator
            ? new[] { MenuKeys.Terminal }
            : MenuKeys.Configurable.Where(menuKey => session.CanSee(menuKey, isMenuLicensed)).ToArray())));
}).AllowAnonymous();

app.MapPost("/api/mobile/logout", async (HttpContext http, IAuthService auth) =>
{
    auth.Logout();
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.NoContent();
}).RequireAuthorization();

app.MapGet("/api/mobile/me", (ICompanyContext companyContext) =>
{
    var session = companyContext.CurrentSession!;
    return Results.Ok(new MobileSessionResponse(session.Username, session.Role.ToString(),
        session.CompanyId, session.CompanyName, session.BranchId, session.BranchName,
        (session.Role == AppUserRole.Operator
            ? new[] { MenuKeys.Terminal }
            : MenuKeys.Configurable.Where(menuKey => session.CanSee(menuKey, isMenuLicensed)).ToArray())));
}).RequireAuthorization();

app.MapGet("/api/mobile/companies", async Task<IResult> (ICompanyContext context, ICompanyService companies) =>
{
    var session = context.CurrentSession!;
    if (!session.CanSee(MenuKeys.Companies, isMenuLicensed)) return Results.Forbid();
    var all = await companies.GetAllAsync();
    var visible = session.IsSuperAdmin
        ? all.Where(c => c.IsActive)
        : all.Where(c => c.Id == session.CompanyId && c.IsActive);
    return Results.Ok(visible.Select(c => new MobileCompanyResponse(c.Id, c.Name, c.TaxId)));
}).RequireAuthorization();

app.MapPost("/api/mobile/company/select", async Task<IResult> (
    SelectMobileCompanyRequest request,
    ICompanyContext context,
    ICompanyService companies,
    HttpContext http) =>
{
    var session = context.CurrentSession!;
    var company = await companies.GetByIdAsync(request.CompanyId);
    if (company is null || !company.IsActive)
        return Results.NotFound(new { message = "The selected company does not exist or is inactive." });

    if (session.IsSuperAdmin)
    {
        // SwitchCompany enforces the Core super-admin rule. The selected tenant
        // is stored in separate claims so the user's super-admin identity remains intact.
        context.SwitchCompany(company.Id, company.Name);
        var claims = http.User.Claims
            .Where(c => c.Type is not ("active_company_id" or "active_company_name"))
            .ToList();
        claims.Add(new Claim("active_company_id", company.Id.ToString()));
        claims.Add(new Claim("active_company_name", company.Name));
        await http.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
    }
    else if (session.CompanyId != company.Id)
    {
        return Results.Forbid();
    }

    return Results.Ok(new MobileCompanyResponse(company.Id, company.Name, company.TaxId));
}).RequireAuthorization();

app.MapGet("/api/mobile/employees", async Task<IResult> (ICompanyContext context, IEmployeeService employees) =>
{
    var session = context.CurrentSession!;
    if (!session.CanSee(MenuKeys.Employees, isMenuLicensed) && !session.CanSee(MenuKeys.WorkCards, isMenuLicensed) && !session.CanSee(MenuKeys.Schedules, isMenuLicensed)) return Results.Forbid();
    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue) return Results.Conflict(new { message = "Select a company before requesting company data." });

    var rows = await employees.GetByCompanyAsync(companyId.Value, activeOnly: true);
    return Results.Ok(rows.Select(e => new MobileEmployeeResponse(e.Id, e.BranchId, e.FirstName, e.LastName, e.FatherName, e.TaxId, e.IsActive)));
}).RequireAuthorization();

app.MapGet("/api/mobile/today", async Task<IResult> (ICompanyContext context, ITodayStatusService today,
    DateOnly? date, int? graceMinutes) =>
{
    var session = context.CurrentSession!;
    if (!session.CanSee(MenuKeys.Today, isMenuLicensed)) return Results.Forbid();
    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue) return Results.Conflict(new { message = "Select a company before requesting company data." });

    var selectedDate = date ?? DateOnly.FromDateTime(DateTime.Today);
    var grace = Math.Clamp(graceMinutes ?? 10, 0, 240);
    var rows = await today.GetAsync(companyId.Value, selectedDate, grace);
    return Results.Ok(rows);
}).RequireAuthorization();


app.MapGet("/api/mobile/schedules/{employeeId:int}/{year:int}/{month:int}", async Task<IResult> (
    int employeeId, int year, int month, ICompanyContext context,
    IEmployeeService employees, IScheduleService schedules) =>
{
    var session = context.CurrentSession!;
    if (!session.CanSee(MenuKeys.Schedules, isMenuLicensed)) return Results.Forbid();
    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue)
        return Results.Conflict(new { message = "Select a company before requesting company data." });
    if (year < 2000 || year > 2100 || month is < 1 or > 12)
        return Results.BadRequest(new { message = "Invalid calendar month." });

    var employee = await employees.GetByIdAsync(employeeId);
    if (employee is null || employee.CompanyId != companyId.Value || !employee.IsActive)
        return Results.NotFound(new { message = "The employee was not found in the active company." });

    var rows = await schedules.GetMonthAsync(employeeId, year, month);
    return Results.Ok(rows);
}).RequireAuthorization();

app.MapPost("/api/mobile/schedules/day", async Task<IResult> (
    MobileScheduleUpsertRequest request, ICompanyContext context,
    IEmployeeService employees, IScheduleService schedules) =>
{
    var session = context.CurrentSession!;
    if (!session.CanSee(MenuKeys.Schedules, isMenuLicensed)) return Results.Forbid();

    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue)
        return Results.Conflict(new { message = "Select a company before editing schedules." });

    if (request.WorkType is < 0 or > 3)
        return Results.BadRequest(new { message = "Select a valid work type." });

    var employee = await employees.GetByIdAsync(request.EmployeeId);
    if (employee is null || employee.CompanyId != companyId.Value || !employee.IsActive)
        return Results.NotFound(new { message = "The employee was not found in the active company." });

    if ((request.WorkType is 0 or 1) && (!request.StartTime.HasValue || !request.EndTime.HasValue))
        return Results.BadRequest(new { message = "Start and end times are required for Office/Home work days." });

    var periods = (request.WorkType is 0 or 1)
        ? new List<ScheduleWorkingPeriodDto>
        {
            new() { PeriodNumber = 1, StartTime = request.StartTime!.Value, EndTime = request.EndTime!.Value }
        }
        : new List<ScheduleWorkingPeriodDto>();

    try
    {
        var id = await schedules.UpsertDayAsync(new ScheduleDayDto
        {
            EmployeeId = employee.Id,
            BranchId = employee.BranchId,
            ScheduleDate = request.ScheduleDate,
            WorkType = (AppWorkType)request.WorkType,
            Source = ErganiManager.Core.Interfaces.ScheduleSource.Manual,
            StartTime = request.StartTime,
            EndTime = request.EndTime,
            WorkingPeriods = periods,
            Comments = request.Comments
        });

        return Results.Ok(new { id, message = "Schedule day saved. It is pending submission to Ergani." });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { message = ex.Message });
    }
}).RequireAuthorization();

app.MapGet("/api/mobile/workcards/history", async Task<IResult> (
    ICompanyContext context,
    IWorkCardHistoryService history,
    IEmployeeService employees,
    DateOnly? fromDate,
    DateOnly? toDate,
    int? employeeId) =>
{
    var session = context.CurrentSession!;
    if (!session.CanSee(MenuKeys.WorkCards, isMenuLicensed)) return Results.Forbid();

    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue)
        return Results.Conflict(new { message = "Select a company before requesting company data." });

    if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
        return Results.BadRequest(new { message = "The start date must be on or before the end date." });

    if (employeeId.HasValue)
    {
        var employee = await employees.GetByIdAsync(employeeId.Value);
        if (employee is null || employee.CompanyId != companyId.Value || !employee.IsActive)
            return Results.NotFound(new { message = "The employee was not found in the active company." });
    }

    var filter = new WorkCardHistoryFilter
    {
        FromDate = fromDate,
        ToDate = toDate,
        EmployeeId = employeeId
    };
    var rows = await history.GetAsync(companyId.Value, filter);
    return Results.Ok(rows);
}).RequireAuthorization();

app.MapPost("/api/mobile/workcards/review", async Task<IResult> (
    MobileWorkCardReviewRequest request,
    ICompanyContext context,
    ErganiManager.ErganiApi.Services.ErganiRetryService retryService) =>
{
    var session = context.CurrentSession!;
    if (session.Role != AppUserRole.Admin || !session.CanSee(MenuKeys.WorkCards, isMenuLicensed))
        return Results.Forbid();

    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue)
        return Results.Conflict(new { message = "Select a company before reviewing attendance records." });

    if ((request.PendingId.HasValue ? 1 : 0) + (request.FailedId.HasValue ? 1 : 0) != 1)
        return Results.BadRequest(new { message = "Specify exactly one pending or failed record." });

    var decision = request.Decision?.Trim();
    if (decision is not ("Retry" or "DoNotSubmit"))
        return Results.BadRequest(new { message = "Choose Retry or DoNotSubmit." });

    using var cache = LocalCacheDbContextFactory.Create();
    if (request.PendingId is int pendingId)
    {
        var row = await cache.PendingSubmissions.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == pendingId && p.CompanyId == companyId.Value);
        if (row is null) return Results.NotFound(new { message = "The pending scan was not found in the selected company." });
        if (!string.IsNullOrWhiteSpace(row.ErganiProtocol))
            return Results.Conflict(new { message = "This scan already has an Ergani protocol and is protected from changes or resubmission." });
        if (!row.ReviewRequired || row.Synced)
            return Results.Conflict(new { message = "This scan is no longer awaiting manual review." });

        if (decision == "DoNotSubmit")
        {
            var changed = await retryService.MarkReviewedDoNotSubmitAsync(companyId.Value, pendingId, null);
            return changed
                ? Results.Ok(new { message = "Reviewed. This scan was retained in the audit history and will not be submitted." })
                : Results.Conflict(new { message = "The scan changed before the review decision could be saved. Refresh history." });
        }

        var results = await retryService.RetryPendingAsync(new[] { pendingId });
        var result = results.FirstOrDefault();
        return Results.Ok(new
        {
            message = result.Success
                ? "Manual retry completed. " + (result.Protocol is null ? string.Empty : "Protocol: " + result.Protocol)
                : "Manual retry attempted but not confirmed: " + (result.Error ?? "Check the updated history and API log.")
        });
    }

    var failedId = request.FailedId!.Value;
    var failed = await cache.FailedSubmissions.AsNoTracking()
        .FirstOrDefaultAsync(p => p.Id == failedId && p.CompanyId == companyId.Value);
    if (failed is null) return Results.NotFound(new { message = "The failed scan was not found in the selected company." });
    if (!string.IsNullOrWhiteSpace(failed.ResolvedProtocol))
        return Results.Conflict(new { message = "This scan already has an Ergani protocol and is protected from changes or resubmission." });
    if (!failed.ReviewRequired || failed.Resolved)
        return Results.Conflict(new { message = "This scan is no longer awaiting manual review." });

    if (decision == "DoNotSubmit")
    {
        var changed = await retryService.MarkReviewedDoNotSubmitAsync(companyId.Value, null, failedId);
        return changed
            ? Results.Ok(new { message = "Reviewed. This scan was retained in the audit history and will not be submitted." })
            : Results.Conflict(new { message = "The scan changed before the review decision could be saved. Refresh history." });
    }

    await retryService.RetryFailedManuallyAsync(companyId.Value, new[] { failedId });
    return Results.Ok(new { message = "Manual retry attempted. Check the updated history and protocol in the API log." });
}).RequireAuthorization();

app.MapPost("/api/mobile/workcards/scan", async Task<IResult> (
    MobileWorkCardScanRequest request,
    ICompanyContext context,
    ICacheSyncService cacheSync,
    IConnectionStateService connectionState,
    IWorkCardSubmitter submitter,
    IEmailAlertService emailAlerts,
    WorkCardIntervalAlertService intervalAlerts,
    ILogger<Program> logger) =>
{
    var session = context.CurrentSession!;
    if (!session.CanSee(MenuKeys.WorkCards, isMenuLicensed) && !session.CanSee(MenuKeys.Terminal, isMenuLicensed)) return Results.Forbid();
    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue)
        return Results.Conflict(new { message = "Select a company before scanning a work card." });
    if (string.IsNullOrWhiteSpace(request.ScanValue))
        return Results.BadRequest(new { message = "Enter an employee number or scan a barcode." });

    var raw = request.ScanValue.Trim();
    if (!string.IsNullOrWhiteSpace(request.EventId) && request.EventId.Length > 64)
        return Results.BadRequest(new { message = "The client event ID is invalid." });

    // Capture receipt time before cache refreshes or employee/database lookups.
    var serverReceivedAtUtc = DateTime.UtcNow;
    var serverNow = DateTime.Now;

    // Match the Windows Terminal parser: a plain AFM must be exactly nine digits;
    // serialized Ergani QR values use the explicit "afm:" field.
    string? afm = null;
    if (raw.Length == 9 && raw.All(char.IsDigit))
    {
        afm = raw;
    }
    else if (raw.Contains(':'))
    {
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf(':');
            if (separator <= 0 ||
                !part[..separator].Trim().Equals("afm", StringComparison.OrdinalIgnoreCase))
                continue;

            var digits = new string(part[(separator + 1)..].Where(char.IsDigit).ToArray());
            if (digits.Length == 9) afm = digits;
            break;
        }
    }

    // Refresh when the main database is reachable, but do not make clocking depend
    // on it: Windows Terminal uses the local cache when the database is offline.
    try
    {
        var sync = await cacheSync.RefreshCacheFromMainDatabaseAsync(companyId.Value);
        if (!sync.Success)
            logger.LogWarning("Mobile work-card scan is using cached employee data for company {CompanyId}: {Reason}",
                companyId.Value, sync.ErrorMessage);
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Mobile work-card scan is using cached employee data for company {CompanyId}.",
            companyId.Value);
    }

    using var cache = LocalCacheDbContextFactory.Create();

    // A client may retry because the HTTP acknowledgement was lost. Return the
    // already-recorded result instead of processing the same event a second time.
    if (!string.IsNullOrWhiteSpace(request.EventId))
    {
        var prior = await cache.PendingSubmissions.AsNoTracking()
            .FirstOrDefaultAsync(p => p.CompanyId == companyId.Value && p.ClientEventId == request.EventId);
        if (prior is not null)
        {
            var priorHasProtocol = !string.IsNullOrWhiteSpace(prior.ErganiProtocol);
            var priorStatus = priorHasProtocol || (prior.Synced && string.IsNullOrWhiteSpace(prior.LastSyncError))
                ? "Submitted" : prior.ReviewRequired ? "ReviewRequired" : !prior.Synced ? "Queued" : "Rejected";
            return Results.Ok(new MobileWorkCardScanResponse(
                string.Empty, prior.MovementType, prior.ScannedAt, priorStatus,
                "This event was already received by the server. " + (prior.ReviewReason ?? prior.LastSyncError ?? string.Empty),
                prior.ErganiProtocol, prior.EmployeeId, prior.Id));
        }
    }

    // Prefer an exact barcode match before AFM, matching the Windows Terminal.
    // This prevents a nine-digit barcode from resolving to another employee's AFM.
    var employee = await cache.CachedEmployees.FirstOrDefaultAsync(e =>
        e.CompanyId == companyId.Value && e.IsActive && e.BarcodeId == raw);
    if (employee is null && afm is not null)
    {
        employee = await cache.CachedEmployees.FirstOrDefaultAsync(e =>
            e.CompanyId == companyId.Value && e.IsActive && e.TaxId == afm);
    }
    if (employee is null)
        return Results.NotFound(new { message = "No active employee matches that AFM or barcode in the selected company." });

    // Online scans are timestamped by this server, not by a client-controlled clock.
    // Offline outbox replays explicitly opt in to retaining their original capture time.
    var clientScannedAt = request.ScannedAt;
    if (request.IsOfflineReplay && !clientScannedAt.HasValue)
        return Results.BadRequest(new { message = "An offline replay must include its original scan time." });

    var offlineTimestampIsFuture = request.IsOfflineReplay &&
        clientScannedAt.GetValueOrDefault() > serverNow.AddMinutes(5);
    // Retain a legitimate offline capture time. If the device reports a future
    // timestamp, use server time for processing and hold the event for review.
    var now = request.IsOfflineReplay && !offlineTimestampIsFuture
        ? clientScannedAt.GetValueOrDefault()
        : serverNow;
    int? clientClockDifferenceSeconds = null;
    string? timestampReviewReason = null;
    if (!request.IsOfflineReplay && clientScannedAt.HasValue)
    {
        clientClockDifferenceSeconds = (int)Math.Clamp(
            Math.Round((clientScannedAt.Value - serverNow).TotalSeconds),
            int.MinValue, int.MaxValue);
        if (Math.Abs((long)clientClockDifferenceSeconds.Value) > 300)
        {
            timestampReviewReason =
                $"The device clock differed from the API server by {clientClockDifferenceSeconds.Value} seconds when this scan was received. " +
                $"The recorded attendance time uses the server time ({serverNow:dd/MM/yyyy HH:mm:ss}); the device-reported time was {clientScannedAt.Value:dd/MM/yyyy HH:mm:ss}.";
        }
    }
    else if (offlineTimestampIsFuture)
    {
        // A replay can legitimately be old because the device was offline. A timestamp
        // materially in the future, however, cannot be explained by the outage duration.
        timestampReviewReason =
            $"The offline scan time ({clientScannedAt.GetValueOrDefault():dd/MM/yyyy HH:mm:ss}) is more than five minutes ahead of the API server time ({serverNow:dd/MM/yyyy HH:mm:ss}). Check the device clock before accepting this attendance event.";
    }
    var offlineReplayOlderThanWindow = request.IsOfflineReplay &&
        clientScannedAt.GetValueOrDefault() < serverNow.AddMinutes(-30);
    var offlineReplayFromDifferentWorkday = request.IsOfflineReplay &&
        clientScannedAt.GetValueOrDefault().Date != serverNow.Date;
    var offlineReplayRequiresReview =
        offlineReplayOlderThanWindow || offlineReplayFromDifferentWorkday;
    if (offlineReplayRequiresReview)
    {
        var replayReviewReasons = new List<string>();
        if (offlineReplayOlderThanWindow)
            replayReviewReasons.Add("the delay exceeds the 30-minute automatic replay window");
        if (offlineReplayFromDifferentWorkday)
            replayReviewReasons.Add("the scan belongs to a different workday");

        var replayLag = serverNow - clientScannedAt.GetValueOrDefault();
        var replayLagText = replayLag < TimeSpan.Zero
            ? $"{replayLag.Duration():g} ahead of the server clock"
            : replayLag.ToString(@"d\.hh\:mm\:ss");

        timestampReviewReason =
            $"This offline replay requires administrator review because {string.Join(" and ", replayReviewReasons)}. " +
            $"Captured {clientScannedAt.GetValueOrDefault():dd/MM/yyyy HH:mm:ss}; received {serverNow:dd/MM/yyyy HH:mm:ss}; delay {replayLagText}. " +
            "It has been preserved and will not be submitted automatically until reviewed.";
    }
    var settings = await cache.CachedCompanySettings.FindAsync(companyId.Value);
    string? latestMainMovement = null;
    DateTime? latestMainMovementAt = null;
    var workdayEnd = now.Date.AddDays(1);
    var hasLaterProtocol = false;
    var companyName = $"#{companyId.Value}";
    try
    {
        await using var mainDb = new AppDbContext(connectionState.GetDbOptions());
        companyName = await mainDb.Companies.AsNoTracking()
            .Where(c => c.Id == companyId.Value).Select(c => c.Name).FirstOrDefaultAsync()
            ?? companyName;
        var latestMainCard = await mainDb.WorkCards.AsNoTracking()
            .Where(w => w.EmployeeId == employee.Id && w.MovementDateTime <= now)
            .OrderByDescending(w => w.MovementDateTime)
            .FirstOrDefaultAsync();
        if (latestMainCard != null)
        {
            latestMainMovement = latestMainCard.MovementType == MovementType.Arrival ? "Arrival" : "Departure";
            latestMainMovementAt = latestMainCard.MovementDateTime;
        }

        // A protocol at or after this scan's original time means a later/equivalent
        // event has already been acknowledged. An earlier arrival must not block a
        // legitimate later departure in the same workday.
        hasLaterProtocol = await mainDb.WorkCards.AsNoTracking()
            .AnyAsync(w => w.EmployeeId == employee.Id
                && w.Employee != null && w.Employee.CompanyId == companyId.Value
                && w.Protocol != null && w.Protocol != ""
                && w.MovementDateTime >= now && w.MovementDateTime < workdayEnd);
    }
    catch (Exception ex)
    {
        // Offline operation remains possible using the durable local pending queue.
        logger.LogWarning(ex, "Could not read main work-card history for movement resolution; using local queue.");
    }

    hasLaterProtocol |= await cache.PendingSubmissions.AnyAsync(p =>
        p.CompanyId == companyId.Value && p.EmployeeId == employee.Id
        && p.ErganiProtocol != null && p.ErganiProtocol != ""
        && p.ScannedAt >= now && p.ScannedAt < workdayEnd);
    hasLaterProtocol |= await cache.FailedSubmissions.AnyAsync(p =>
        p.CompanyId == companyId.Value && p.EmployeeId == employee.Id
        && p.ResolvedProtocol != null && p.ResolvedProtocol != ""
        && p.OriginalScannedAt >= now && p.OriginalScannedAt < workdayEnd);
    var shift = await ShiftResolver.ResolveAsync(cache, employee.Id, now,
        settings?.EarlyClockInBlockMinutes ?? 0, latestMainMovement: latestMainMovement,
        latestMainMovementAt: latestMainMovementAt);
    var movement = shift.Movement;
    var schedule = shift.Schedule;
    var officialHoliday = movement == "Arrival" &&
        CompanyHolidayCalendar.IsEnabled(settings?.OfficialHolidayDatesJson, DateOnly.FromDateTime(now));

    if (!offlineReplayRequiresReview && !officialHoliday && movement == "Arrival" && schedule != null &&
        schedule.WorkType is 2 or 3 &&
        (settings == null || settings.BlockClockInOnRestOrAbsentDay))
    {
        var dayType = schedule.WorkType == 2 ? "rest day" : "absence day";
        return Results.Conflict(new { message = $"Clock-in is blocked because today is marked as a {dayType}." });
    }

    if (!offlineReplayRequiresReview && !officialHoliday && movement == "Arrival" && schedule == null &&
        settings?.BlockClockInWithoutSchedule == true)
        return Results.Conflict(new { message = "Clock-in is blocked because no schedule exists for today." });

    if (!offlineReplayRequiresReview && !officialHoliday && movement == "Arrival" && shift.ShiftStart is { } shiftStart &&
        settings is { EarlyClockInBlockMinutes: > 0 })
    {
        var earliest = shiftStart.AddMinutes(-settings.EarlyClockInBlockMinutes);
        if (now < earliest)
            return Results.Conflict(new { message = $"Clock-in is too early. Earliest allowed time is {earliest:HH:mm}." });
    }


    // Reserve the scan under an immediate SQLite write transaction. This serializes
    // the same-employee 20-second check across concurrent API requests.
    PendingSubmission queued;
    try
    {
        // EF Core's SQLite provider uses an immediate transaction for Serializable
        // isolation. This overload is supported by the deployed Microsoft.Data.Sqlite versions.
        await using var scanReservation = await cache.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    if (!string.IsNullOrWhiteSpace(request.EventId))
    {
        var sameEvent = await cache.PendingSubmissions.AsNoTracking().FirstOrDefaultAsync(p =>
            p.CompanyId == companyId.Value && p.ClientEventId == request.EventId);
        if (sameEvent is not null) return ExistingMobileScanResult(sameEvent);
    }

    var duplicateSince = now.AddSeconds(-20);
    var duplicate = await cache.PendingSubmissions.AnyAsync(p =>
        p.CompanyId == companyId.Value && p.EmployeeId == employee.Id &&
        p.ScannedAt >= duplicateSince && p.ScannedAt <= now.AddSeconds(1));
    if (duplicate)
        return Results.Conflict(new { message = "This employee was scanned in the last 20 seconds. Please wait before scanning again." });

    // Reserve the event durably before calling Ergani.
    queued = new PendingSubmission
    {
        EmployeeId = employee.Id,
        CompanyId = companyId.Value,
        BranchId = employee.BranchId,
        EmployeeBarcodeId = employee.BarcodeId,
        ClientEventId = string.IsNullOrWhiteSpace(request.EventId) ? null : request.EventId,
        MovementType = movement,
        ScannedAt = now,
        ClientScannedAt = clientScannedAt,
        ServerReceivedAtUtc = serverReceivedAtUtc,
        IsOfflineReplay = request.IsOfflineReplay,
        ClientClockDifferenceSeconds = clientClockDifferenceSeconds,
        TimestampReviewRequired = timestampReviewReason is not null,
        TimestampReviewReason = timestampReviewReason,
        ReviewRequired = timestampReviewReason is not null,
        ReviewReason = timestampReviewReason,
        LastSyncError = timestampReviewReason,
        Synced = false,
        ProcessingUntilUtc = timestampReviewReason is null ? DateTime.UtcNow.AddMinutes(5) : null,
        SyncAttempts = 0
    };
    cache.PendingSubmissions.Add(queued);
    try
    {
        await cache.SaveChangesAsync();
    }
    catch (DbUpdateException ex) when (
        ex.InnerException is SqliteException sqlite && sqlite.SqliteErrorCode == 19)
    {
        await scanReservation.RollbackAsync();
        cache.Entry(queued).State = EntityState.Detached;
        if (!string.IsNullOrWhiteSpace(request.EventId))
        {
            var winner = await cache.PendingSubmissions.AsNoTracking().FirstOrDefaultAsync(p =>
                p.CompanyId == companyId.Value && p.ClientEventId == request.EventId);
            if (winner is not null) return ExistingMobileScanResult(winner);
        }
        throw;
    }
    catch (DbUpdateException ex) when (
        ex.InnerException is SqliteException sqlite && sqlite.SqliteErrorCode is 5 or 6)
    {
        logger.LogWarning(ex, "SQLite scan reservation write was busy for employee {EmployeeId} in company {CompanyId}.",
            employee.Id, companyId.Value);
        return Results.Conflict(new
        {
            message = "Another scan is being recorded at the same time. Please wait a moment and scan again."
        });
    }
    await scanReservation.CommitAsync();
    }
    catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
    {
        logger.LogWarning(ex, "SQLite scan reservation was busy for employee {EmployeeId} in company {CompanyId}.",
            employee.Id, companyId.Value);
        return Results.Conflict(new
        {
            message = "Another scan is being recorded at the same time. Please wait a moment and scan again."
        });
    }

    // Alerts are evaluated only after the scan has been durably reserved and
    // duplicate checks have passed, so rejected duplicates cannot send emails.
    var intervalWarning = await intervalAlerts.EvaluateAndAlertAsync(
        companyId.Value, employee.Id, employee.FullName, employee.TaxId, movement, now);

    const string chronologyReviewReason = "Another attendance event for this employee has an Ergani protocol on the same workday. Check the Ergani portal and API response before deciding whether to retry or mark this scan as not submitted.";
    var reviewReasons = new List<string>();
    if (!string.IsNullOrWhiteSpace(timestampReviewReason))
        reviewReasons.Add(timestampReviewReason);
    if (hasLaterProtocol)
        reviewReasons.Add(chronologyReviewReason);

    if (reviewReasons.Count > 0)
    {
        var combinedReviewReason = string.Join(" ", reviewReasons);
        queued.ReviewRequired = true;
        queued.ReviewReason = combinedReviewReason;
        queued.LastSyncError = combinedReviewReason;
        queued.ProcessingUntilUtc = null;
        await cache.SaveChangesAsync();

        if (hasLaterProtocol)
        {
            // Chronology alerts retain their existing email/notification workflow.
            await ChronologyReviewAlert.SendAsync(
                emailAlerts, cache,
                new Dictionary<int, string> { [companyId.Value] = companyName },
                new[]
                {
                    new ChronologyReviewAlertItem(companyId.Value, employee.Id, now, movement)
                });
        }

        return Results.Ok(new MobileWorkCardScanResponse(
            employee.FullName, movement, now, "ReviewRequired",
            combinedReviewReason + " " + (intervalWarning ?? string.Empty), null, employee.Id, queued.Id));
    }

    // Use the same synchronous submitter as the Windows manual Work Cards form.
    WorkCardSubmissionOutcome? outcome = null;
    string? submissionException = null;
    try
    {
        outcome = await submitter.SubmitAsync(new WorkCardSubmissionRequest
        {
            EmployeeId = employee.Id,
            CompanyId = companyId.Value,
            BranchId = employee.BranchId,
            MovementType = movement,
            MovementDateTime = now
        });
    }
    catch (Exception ex)
    {
        logger.LogError(ex,
            "Unexpected exception while submitting mobile work card for employee {EmployeeId} in company {CompanyId}.",
            employee.Id, companyId.Value);
        submissionException =
            "The submission encountered an unexpected server error. The scan is saved; check the API log before retrying.";
    }

    var hasProtocol = !string.IsNullOrWhiteSpace(outcome?.Protocol);
    var submitted = outcome?.Success == true || hasProtocol;
    var rejected = !submitted && outcome is { Success: false, IsBusinessError: true };
    var error = outcome?.ErrorMessage ?? submissionException;

    queued.SyncAttempts = 1;
    queued.ProcessingUntilUtc = null;
    queued.Synced = submitted || rejected;
    queued.SyncedAt = submitted || rejected ? DateTime.UtcNow : null;
    queued.LastSyncError = submitted ? null : error;
    queued.ErganiProtocol = outcome?.Protocol ?? queued.ErganiProtocol;
    queued.ErganiSubmissionId = outcome?.SubmissionId ?? queued.ErganiSubmissionId;
    queued.ErganiResponseRawJson = outcome?.ResponseRawJson ?? queued.ErganiResponseRawJson;
    await cache.SaveChangesAsync();

    if (submitted)
    {
        return Results.Ok(new MobileWorkCardScanResponse(
            employee.FullName, movement, now, "Submitted",
            $"Successfully submitted to Ergani. Protocol: {outcome!.Protocol ?? "not returned"}. " + (intervalWarning ?? string.Empty),
            outcome.Protocol, employee.Id, queued.Id));
    }

    if (rejected)
    {
        return Results.Ok(new MobileWorkCardScanResponse(
            employee.FullName, movement, now, "Rejected",
            (error ?? "Ergani rejected the work card. Check the API submission log.") + " " + (intervalWarning ?? string.Empty),
            outcome?.Protocol, employee.Id, queued.Id));
    }

    return Results.Ok(new MobileWorkCardScanResponse(
        employee.FullName, movement, now, "Queued",
        "Ergani could not be reached or the submission failed temporarily. The scan is saved and will be retried by the Windows retry service. " +
        (string.IsNullOrWhiteSpace(error) ? string.Empty : error) + " " + (intervalWarning ?? string.Empty),
        null, employee.Id, queued.Id));
}).RequireAuthorization();

app.MapGet("/api/mobile/notifications", async Task<IResult> (
    ICompanyContext context, IConnectionStateService connectionState, long? afterId) =>
{
    var session = context.CurrentSession!;
    if (session.Role == AppUserRole.Operator) return Results.Forbid();
    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue)
        return Results.Conflict(new { message = "Select a company before requesting notifications." });

    await using var db = new AppDbContext(connectionState.GetDbOptions());
    var query = db.NotificationLogs.AsNoTracking()
        .Where(x => x.CompanyId == companyId.Value);
    if (afterId.HasValue && afterId.Value > 0)
        query = query.Where(x => x.Id > afterId.Value);

    var rows = await query.OrderBy(x => x.Id).Take(100)
        .Select(x => new MobileNotificationResponse(
            x.Id, x.EventCode, x.Title, x.Message, x.CreatedAt, x.IsRead))
        .ToListAsync();
    return Results.Ok(rows);
}).RequireAuthorization();

app.MapPost("/api/mobile/notifications/{notificationId:long}/read", async Task<IResult> (
    long notificationId, ICompanyContext context, IConnectionStateService connectionState) =>
{
    var session = context.CurrentSession!;
    if (session.Role == AppUserRole.Operator) return Results.Forbid();
    var companyId = context.ActiveCompanyId;
    if (!companyId.HasValue)
        return Results.Conflict(new { message = "Select a company before updating notifications." });

    await using var db = new AppDbContext(connectionState.GetDbOptions());
    var notification = await db.NotificationLogs.FirstOrDefaultAsync(
        x => x.Id == notificationId && x.CompanyId == companyId.Value);
    if (notification is null) return Results.NotFound();
    notification.IsRead = true;
    await db.SaveChangesAsync();
    return Results.NoContent();
}).RequireAuthorization();

var retryService = app.Services.GetRequiredService<ErganiManager.ErganiApi.Services.ErganiRetryService>();
retryService.Start();
await app.RunAsync();
await retryService.StopAsync();



static IResult ExistingMobileScanResult(PendingSubmission prior)
{
    var hasProtocol = !string.IsNullOrWhiteSpace(prior.ErganiProtocol);
    var status = hasProtocol || (prior.Synced && string.IsNullOrWhiteSpace(prior.LastSyncError))
        ? "Submitted" : prior.ReviewRequired ? "ReviewRequired" : !prior.Synced ? "Queued" : "Rejected";
    return Results.Ok(new MobileWorkCardScanResponse(
        string.Empty, prior.MovementType, prior.ScannedAt, status,
        "This event was already received by the server. " + (prior.ReviewReason ?? prior.LastSyncError ?? string.Empty),
        prior.ErganiProtocol, prior.EmployeeId, prior.Id));
}

static void ApplyCachedMobileClaims(
    CookieValidatePrincipalContext context,
    ClaimsIdentity identity,
    ClaimsPrincipal principal,
    IReadOnlyDictionary<string, string?> claims)
{
    var changed = false;
    foreach (var claim in claims)
        changed |= SetClaim(identity, claim.Key, claim.Value);

    if (changed)
    {
        context.ReplacePrincipal(principal);
        context.ShouldRenew = true;
    }
}

static bool SetClaim(ClaimsIdentity identity, string claimType, string? value)
{
    var existing = identity.FindFirst(claimType);
    if (string.IsNullOrWhiteSpace(value))
    {
        if (existing is null) return false;
        identity.RemoveClaim(existing);
        return true;
    }

    if (existing?.Value == value) return false;
    if (existing is not null) identity.RemoveClaim(existing);
    identity.AddClaim(new Claim(claimType, value));
    return true;
}

static Func<string, bool> LoadMobileLicense()
{
    if (!LicenseState.Enforced)
        return _ => true;

    try
    {
        var appData = AppPaths.GetAppDataFolder();
        var keyPath = Path.Combine(appData, "license.key");
        var clockPath = Path.Combine(appData, "license.clock");
        var key = File.Exists(keyPath) ? File.ReadAllText(keyPath) : null;
        var today = DateOnly.FromDateTime(DateTime.Now);

        var result = LicenseCodec.Evaluate(
            key,
            LicenseKeys.PublicKeyBase64,
            MachineCode.Get(),
            today);

        // Apply the same clock rollback protection used by the desktop licence manager.
        if (result.IsValid && result.Payload?.ExpiresDate is not null && File.Exists(clockPath))
        {
            var parts = File.ReadAllText(clockPath).Trim().Split('|');
            if (parts.Length == 2 &&
                DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var lastDay) &&
                SignLicenseClock(parts[0]) == parts[1] &&
                today < lastDay.AddDays(-1))
            {
                result = new LicenseResult(LicenseCheck.ClockTampered, result.Payload);
            }
        }

        var license = result.IsValid ? result.Payload : null;
        Console.WriteLine(result.IsValid
            ? "Mobile API licence validated."
            : "Mobile API licence validation failed: " + result.Check);

        return menuKey =>
        {
            var module = LicenseModules.ModuleOfMenu(menuKey);
            return module is null || license is not null &&
                (license.Modules.Contains(LicenseModules.All) ||
                 license.Modules.Contains(module, StringComparer.OrdinalIgnoreCase));
        };
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Mobile API licence initialization failed: " + ex.Message);
        return _ => false;
    }
}

static string SignLicenseClock(string value)
{
    var machineKey = System.Text.Encoding.UTF8.GetBytes(
        MachineCode.Normalize(MachineCode.Get()));
    return Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
        machineKey, System.Text.Encoding.UTF8.GetBytes(value)))[..16];
}

public sealed record LoginRequest(string Username, string Password);
public sealed record SelectMobileCompanyRequest(int CompanyId);
public sealed record MobileSessionResponse(string Username, string Role, int? CompanyId,
    string? CompanyName, int? BranchId, string? BranchName, string[]? AllowedMenus);
public sealed record MobileCompanyResponse(int Id, string Name, string TaxId);
public sealed record MobileEmployeeResponse(int Id, int BranchId, string FirstName, string LastName, string? FatherName, string TaxId, bool IsActive);

public sealed record MobileNotificationResponse(long Id, int EventCode, string Title,
    string Message, DateTime CreatedAt, bool IsRead);

public sealed record MobileWorkCardScanRequest(string ScanValue, string? EventId = null, DateTime? ScannedAt = null, bool IsOfflineReplay = false);
public sealed record MobileWorkCardReviewRequest(int? PendingId, int? FailedId, string Decision);
public sealed record MobileWorkCardScanResponse(string EmployeeName, string Movement, DateTime ScannedAt, string Status, string Message, string? Protocol = null, int EmployeeId = 0, int? PendingId = null);

public sealed record MobileScheduleUpsertRequest(int EmployeeId, DateOnly ScheduleDate, int WorkType, TimeOnly? StartTime, TimeOnly? EndTime, string? Comments);


internal static class MobileSessionValidationCache
{
    private sealed record Entry(DateTime ValidatedAtUtc, Dictionary<string, string?> Claims);

    private static readonly ConcurrentDictionary<string, Entry> Entries = new();
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaximumStaleAge = TimeSpan.FromSeconds(60);

    public static void Store(string key, Dictionary<string, string?> claims) =>
        Entries[key] = new Entry(DateTime.UtcNow, new Dictionary<string, string?>(claims, StringComparer.Ordinal));

    public static void Remove(string key) => Entries.TryRemove(key, out _);

    public static bool TryGet(string key, out Dictionary<string, string?> claims, out bool isFresh)
    {
        claims = new Dictionary<string, string?>(StringComparer.Ordinal);
        isFresh = false;
        if (!Entries.TryGetValue(key, out var entry)) return false;

        var age = DateTime.UtcNow - entry.ValidatedAtUtc;
        if (age > MaximumStaleAge)
        {
            Entries.TryRemove(key, out _);
            return false;
        }

        claims = new Dictionary<string, string?>(entry.Claims, StringComparer.Ordinal);
        isFresh = age <= FreshFor;
        return true;
    }
}

/// <summary>
/// In-memory failed-login throttling for the mobile API process.
/// Limits each source IP to 10 failed attempts/minute and each source-IP /
/// normalized-username pair to 5 failed attempts/15 minutes. Cross-IP alerts
/// are raised for visibility without globally locking a username.
/// </summary>
internal static class MobileLoginAttemptLimiter
{
    private sealed class Window
    {
        public readonly object Sync = new();
        public int Failures;
        public DateTime WindowStartedUtc;
        public DateTime LastFailureUtc;
    }

    private static readonly ConcurrentDictionary<string, Window> IpWindows =
        new(StringComparer.OrdinalIgnoreCase);
    // Username throttling is scoped to the source IP as well. This prevents a
    // remote party from locking a known username for every legitimate user.
    private static readonly ConcurrentDictionary<string, Window> IpUsernameWindows =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed class UsernameFailureWindow
    {
        public readonly object Sync = new();
        public readonly HashSet<string> SourceIps = new(StringComparer.OrdinalIgnoreCase);
        public int Failures;
        public int LastAlertFailureCount;
        public DateTime WindowStartedUtc;
        public DateTime LastFailureUtc;
    }

    private static readonly ConcurrentDictionary<string, UsernameFailureWindow> CrossIpUsernameWindows =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTime> LoginAlertCooldowns =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan LoginAlertEmailCooldown = TimeSpan.FromMinutes(45);
    private static readonly TimeSpan CrossIpWindowDuration = TimeSpan.FromMinutes(15);
    private const int CrossIpAlertFailureThreshold = 10;
    private const int CrossIpAlertDistinctIpThreshold = 3;

    private static readonly TimeSpan IpWindowDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UsernameWindowDuration = TimeSpan.FromMinutes(15);
    private const int IpFailureLimit = 10;
    private const int UsernameFailureLimit = 5;

    public static string GetClientIpKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            // Group native IPv6 clients by /64 so privacy-address rotation does
            // not bypass throttling. The raw client address is never logged here.
            var bytes = address.GetAddressBytes();
            Array.Clear(bytes, 8, 8);
            return new IPAddress(bytes) + "/64";
        }

        return address.ToString();
    }

    public static (bool Blocked, TimeSpan RetryAfter) Check(string ip, string username)
    {
        var ipRetry = GetRetryAfter(IpWindows, ip, IpWindowDuration, IpFailureLimit);
        var pairKey = BuildIpUsernameKey(ip, username);
        var usernameRetry = GetRetryAfter(IpUsernameWindows, pairKey,
            UsernameWindowDuration, UsernameFailureLimit);
        var retry = ipRetry > usernameRetry ? ipRetry : usernameRetry;
        return (retry > TimeSpan.Zero, retry);
    }

    public static void RecordFailure(
        string ip, string username, ILogger logger,
        MobileLoginAlertQueue alertQueue)
    {
        RegisterFailure(IpWindows, ip, IpWindowDuration);
        RegisterFailure(IpUsernameWindows, BuildIpUsernameKey(ip, username), UsernameWindowDuration);

        // This cross-IP tracker raises visibility only; it never blocks an account.
        var normalizedUsername = NormalizeUsername(username);
        var crossIpState = CrossIpUsernameWindows.GetOrAdd(
            normalizedUsername, _ => new UsernameFailureWindow());
        var shouldAlert = false;
        var failureCount = 0;
        var distinctIpCount = 0;
        lock (crossIpState.Sync)
        {
            var now = DateTime.UtcNow;
            if (crossIpState.WindowStartedUtc == default ||
                now - crossIpState.WindowStartedUtc >= CrossIpWindowDuration)
            {
                crossIpState.Failures = 0;
                crossIpState.LastAlertFailureCount = 0;
                crossIpState.SourceIps.Clear();
                crossIpState.WindowStartedUtc = now;
            }

            crossIpState.Failures++;
            crossIpState.LastFailureUtc = now;
            if (crossIpState.SourceIps.Count < 128)
                crossIpState.SourceIps.Add(ip);

            failureCount = crossIpState.Failures;
            distinctIpCount = crossIpState.SourceIps.Count;
            if (failureCount >= CrossIpAlertFailureThreshold &&
                distinctIpCount >= CrossIpAlertDistinctIpThreshold &&
                (crossIpState.LastAlertFailureCount == 0 ||
                 failureCount - crossIpState.LastAlertFailureCount >= 5))
            {
                crossIpState.LastAlertFailureCount = failureCount;
                shouldAlert = true;
            }
        }

        if (shouldAlert)
        {
            logger.LogWarning(
                "Possible distributed mobile login attack: username {Username} had {FailureCount} failed attempts from {DistinctIpCount} distinct source IPs within {WindowMinutes} minutes.",
                normalizedUsername, failureCount, distinctIpCount, (int)CrossIpWindowDuration.TotalMinutes);

            // Every detection is logged, but email is limited to one per username per 45 minutes.
            if (TryAcquireLoginAlertCooldown(normalizedUsername))
            {
                if (!alertQueue.TryEnqueue(new MobileLoginAttackAlert(
                    normalizedUsername, failureCount, distinctIpCount, DateTime.UtcNow)))
                {
                    ReleaseLoginAlertCooldown(normalizedUsername);
                    logger.LogWarning(
                        "Distributed login alert queue is full; email alert for username {Username} was not queued.",
                        normalizedUsername);
                }
            }
            else
            {
                logger.LogInformation(
                    "Distributed login alert email for username {Username} suppressed by the 45-minute cooldown.",
                    normalizedUsername);
            }
        }

        PruneIfNeeded(IpWindows);
        PruneIfNeeded(IpUsernameWindows);
        if (CrossIpUsernameWindows.Count > 4096)
        {
            var cutoff = DateTime.UtcNow - TimeSpan.FromHours(1);
            foreach (var entry in CrossIpUsernameWindows)
            {
                lock (entry.Value.Sync)
                {
                    if (entry.Value.LastFailureUtc < cutoff)
                        CrossIpUsernameWindows.TryRemove(entry.Key, out _);
                }
            }
        }
    }

    private static bool TryAcquireLoginAlertCooldown(string username)
    {
        var now = DateTime.UtcNow;
        var nextAllowed = now.Add(LoginAlertEmailCooldown);
        while (true)
        {
            if (LoginAlertCooldowns.TryGetValue(username, out var existing))
            {
                if (existing > now) return false;
                if (LoginAlertCooldowns.TryUpdate(username, nextAllowed, existing))
                    break;
            }
            else if (LoginAlertCooldowns.TryAdd(username, nextAllowed))
            {
                break;
            }
        }

        if (LoginAlertCooldowns.Count > 4096)
        {
            foreach (var entry in LoginAlertCooldowns)
            {
                if (entry.Value <= now)
                    LoginAlertCooldowns.TryRemove(entry.Key, out _);
            }
        }

        return true;
    }

    private static void ReleaseLoginAlertCooldown(string username) =>
        LoginAlertCooldowns.TryRemove(username, out _);

    public static void ClearIpUsernameFailures(string ip, string username) =>
        IpUsernameWindows.TryRemove(BuildIpUsernameKey(ip, username), out _);

    private static string BuildIpUsernameKey(string ip, string username) =>
        ip + "|" + NormalizeUsername(username);

    private static string NormalizeUsername(string username) =>
        username.Trim().Normalize(System.Text.NormalizationForm.FormKC);

    private static TimeSpan GetRetryAfter(
        ConcurrentDictionary<string, Window> windows,
        string key,
        TimeSpan duration,
        int limit)
    {
        if (!windows.TryGetValue(key, out var state)) return TimeSpan.Zero;
        lock (state.Sync)
        {
            var now = DateTime.UtcNow;
            var elapsed = now - state.WindowStartedUtc;
            if (elapsed >= duration)
            {
                state.Failures = 0;
                state.WindowStartedUtc = now;
                return TimeSpan.Zero;
            }

            return state.Failures >= limit ? duration - elapsed : TimeSpan.Zero;
        }
    }

    private static void RegisterFailure(
        ConcurrentDictionary<string, Window> windows,
        string key,
        TimeSpan duration)
    {
        var state = windows.GetOrAdd(key, _ => new Window());
        lock (state.Sync)
        {
            var now = DateTime.UtcNow;
            if (state.WindowStartedUtc == default || now - state.WindowStartedUtc >= duration)
            {
                state.Failures = 0;
                state.WindowStartedUtc = now;
            }

            state.Failures++;
            state.LastFailureUtc = now;
        }
    }

    private static void PruneIfNeeded(ConcurrentDictionary<string, Window> windows)
    {
        if (windows.Count <= 4096) return;
        var cutoff = DateTime.UtcNow - TimeSpan.FromHours(1);
        foreach (var entry in windows)
        {
            lock (entry.Value.Sync)
            {
                if (entry.Value.LastFailureUtc < cutoff)
                    windows.TryRemove(entry.Key, out _);
            }
        }
    }
}

public sealed record MobileLoginAttackAlert(
    string Username, int FailureCount, int DistinctIpCount, DateTime DetectedAtUtc);

public sealed class MobileLoginAlertQueue
{
    private readonly Channel<MobileLoginAttackAlert> _channel =
        Channel.CreateBounded<MobileLoginAttackAlert>(new BoundedChannelOptions(100)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

    public bool TryEnqueue(MobileLoginAttackAlert alert) => _channel.Writer.TryWrite(alert);

    public IAsyncEnumerable<MobileLoginAttackAlert> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}

public sealed class MobileLoginAlertBackgroundService : BackgroundService
{
    private static readonly TimeSpan UsernameCompanyCacheDuration = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MobileLoginAlertQueue _queue;
    private readonly ILogger<MobileLoginAlertBackgroundService> _logger;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private Dictionary<string, int?> _companyByUsername = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _cacheExpiresAtUtc;

    public MobileLoginAlertBackgroundService(
        IServiceScopeFactory scopeFactory,
        MobileLoginAlertQueue queue,
        ILogger<MobileLoginAlertBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _queue = queue;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var alert in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var account = await ResolveCompanyIdAsync(services, alert.Username, stoppingToken);
                if (!account.Found)
                {
                    _logger.LogWarning(
                        "Distributed login attack detected for an unknown username {Username}; no email was sent.",
                        alert.Username);
                    continue;
                }

                var emailAlerts = services.GetRequiredService<IEmailAlertService>();

                var message = new AlertMessage
                {
                    Event = AlertEvent.MobileLoginAttack,
                    Title = "Possible distributed mobile login attack",
                    OccurredAt = alert.DetectedAtUtc.ToLocalTime()
                }
                .Add("Username", alert.Username)
                .Add("Failed attempts", alert.FailureCount.ToString())
                .Add("Distinct source IPs", alert.DistinctIpCount.ToString())
                .Add("Detection window", "15 minutes")
                .Add("Source addresses", "Not included in this alert");

                var result = account.CompanyId is int id
                    ? await emailAlerts.SendAlertAsync(id, message)
                    : await emailAlerts.SendSystemAlertAsync(message);

                if (account.CompanyId is null)
                    _logger.LogWarning(
                        "Login target {Username} is an active account without a company; system-level security alert delivery was attempted.",
                        alert.Username);

                if (!result.Success)
                {
                    _logger.LogWarning(
                        "Distributed mobile login alert email was not sent for username {Username}: {Error}",
                        alert.Username, result.ErrorMessage);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Could not dispatch distributed mobile login alert for username {Username}.",
                    alert.Username);
            }
        }
    }

    private async Task<(bool Found, int? CompanyId)> ResolveCompanyIdAsync(
        IServiceProvider services, string normalizedUsername, CancellationToken cancellationToken)
    {
        if (_cacheExpiresAtUtc > DateTime.UtcNow &&
            _companyByUsername.TryGetValue(normalizedUsername, out var cachedCompanyId))
            return (true, cachedCompanyId);

        await _cacheLock.WaitAsync(cancellationToken);
        try
        {
            if (_cacheExpiresAtUtc > DateTime.UtcNow &&
                _companyByUsername.TryGetValue(normalizedUsername, out cachedCompanyId))
                return (true, cachedCompanyId);

            var connectionState = services.GetRequiredService<IConnectionStateService>();
            await using var db = new AppDbContext(connectionState.GetDbOptions());
            var activeUsers = await db.Users.AsNoTracking()
                .Where(user => user.IsActive)
                .Select(user => new { user.Username, user.CompanyId })
                .ToListAsync(cancellationToken);

            var refreshed = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
            foreach (var user in activeUsers)
            {
                if (!string.IsNullOrWhiteSpace(user.Username))
                    refreshed[user.Username.Trim().Normalize(System.Text.NormalizationForm.FormKC)] =
                        user.CompanyId;
            }

            _companyByUsername = refreshed;
            _cacheExpiresAtUtc = DateTime.UtcNow.Add(UsernameCompanyCacheDuration);
            return refreshed.TryGetValue(normalizedUsername, out var companyId)
                ? (true, companyId)
                : (false, (int?)null);
        }
        finally
        {
            _cacheLock.Release();
        }
    }
}

