using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ErganiManager.Core.Interfaces;
using ErganiManager.Core.Models;
using ErganiManager.Core.Services;
using ErganiManager.Data;
using ErganiManager.Data.Entities;
using ErganiManager.ErganiApi.Models;
using ErganiManager.LocalCache;
using ErganiManager.LocalCache.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ErganiManager.ErganiApi.Services;

public enum QueuedScanStatus
{
    /// <summary>Ergani accepted the card.</summary>
    Sent,
    /// <summary>A queued work card is currently being sent to Ergani.</summary>
    Retrying,
    /// <summary>Not delivered yet (no connection / Ergani down) — will be retried automatically.</summary>
    Waiting,
    /// <summary>Ergani rejected the card; it needs attention (see the API log).</summary>
    Rejected
}

public record QueuedScanUpdate(int PendingId, QueuedScanStatus Status, string? Protocol, string? Error, int Attempts = 0);

public class ErganiRetryService
{
    /// <summary>
    /// Raised from the background thread whenever a queued scan changes state. Subscribers that
    /// touch the UI must marshal to the UI thread themselves.
    /// </summary>
    public event EventHandler<QueuedScanUpdate>? QueuedScanUpdated;

    private void Notify(int pendingId, QueuedScanStatus status, string? protocol, string? error, int attempts = 0)
    {
        try { QueuedScanUpdated?.Invoke(this, new QueuedScanUpdate(pendingId, status, protocol, error, attempts)); }
        catch (Exception ex) { _logger.LogWarning(ex, "QueuedScanUpdated handler failed."); }
    }

    private readonly IErganiClient _erganiClient;
    private readonly IErganiHealthCheckService _healthCheck;
    private readonly IInternetCheckService _internetCheck;
    private readonly IConnectionStateService _connectionState;
    private readonly ICredentialProtector _credentialProtector;
    private readonly IWorkCardSubmitter _workCardSubmitter;
    private readonly IEmailAlertService _emailAlerts;
    private readonly ILogger<ErganiRetryService> _logger;

    private CancellationTokenSource? _cts;
    private Task? _runnerTask;
    private bool _started;

    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromMinutes(1);
    private static readonly Semaphore CrossProcessWorkerGate =
        new(1, 1, "ErganiManager.ErganiRetryService.PendingQueue");

    // Lets the scan screens wake the loop immediately after queuing a scan, instead of
    // waiting for the next interval.
    private readonly SemaphoreSlim _wake = new(0, 1);

    // Prevent a manual selected retry from racing the automatic queue worker.
    private readonly SemaphoreSlim _pendingGate = new(1, 1);

    /// <summary>
    /// Ask the background loop to run right now (e.g. a scan was just saved, or the user
    /// pressed Retry Now). Returns immediately; never blocks the caller.
    /// </summary>
    public void TriggerNow()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* a run is already requested */ }
    }
    private const int MaxRetryAttempts = 10;

    public ErganiRetryService(
        IErganiClient erganiClient,
        IErganiHealthCheckService healthCheck,
        IInternetCheckService internetCheck,
        IConnectionStateService connectionState,
        ICredentialProtector credentialProtector,
        IWorkCardSubmitter workCardSubmitter,
        IEmailAlertService emailAlerts,
        ILogger<ErganiRetryService> logger)
    {
        _erganiClient = erganiClient;
        _healthCheck = healthCheck;
        _internetCheck = internetCheck;
        _connectionState = connectionState;
        _credentialProtector = credentialProtector;
        _workCardSubmitter = workCardSubmitter;
        _emailAlerts = emailAlerts;
        _logger = logger;
    }

    /// <summary>Idempotent — safe to call multiple times.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _cts = new CancellationTokenSource();
        _runnerTask = Task.Run(() => RunAsync(_cts.Token));
        _logger.LogInformation("Ergani retry service started.");
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_runnerTask != null)
            try { await _runnerTask; } catch (OperationCanceledException) { }
        _logger.LogInformation("Ergani retry service stopped.");
    }

    private async Task RunAsync(CancellationToken ct)
    {
        // Wait before first run so we don't compete with app startup and login
        await _wake.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            try { await ProcessAllCompaniesAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Error in Ergani retry loop."); }

            // Sleeps until the next interval, or until TriggerNow() wakes it.
            await _wake.WaitAsync(HealthCheckInterval, ct).ConfigureAwait(false);
        }
    }

    private async Task ProcessAllCompaniesAsync(CancellationToken ct)
    {
        if (!CrossProcessWorkerGate.WaitOne(0))
        {
            _logger.LogDebug("Another Ergani retry worker owns the shared queue; this cycle is skipped.");
            return;
        }
        try { await ProcessAllCompaniesCoreAsync(ct); }
        finally { CrossProcessWorkerGate.Release(); }
    }

    private async Task ProcessAllCompaniesCoreAsync(CancellationToken ct)
    {
        // Refresh the cached connection state here, off the UI thread, so the scan screens can
        // read it instantly instead of probing the database during a scan.
        var state = await _connectionState.EvaluateAsync();
        if (state != AppConnectionState.Normal)
        {
            _logger.LogDebug("Main database not available ({State}) — queued scans stay queued.", state);
            return;
        }

        await using var db = new AppDbContext(_connectionState.GetDbOptions());

        var companies = await db.Companies.Where(c => c.IsActive).ToListAsync(ct);
        using var cache = LocalCacheDbContextFactory.Create();

        foreach (var company in companies)
        {
            if (ct.IsCancellationRequested) break;
            try { await ProcessCompanyAsync(company, db, cache, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // One company's problem (e.g. missing credentials) must not block the others.
                _logger.LogError(ex, "Retry processing failed for company {Id}.", company.Id);
            }
        }
    }

    private async Task ProcessCompanyAsync(
        Company company, AppDbContext db,
        LocalCache.LocalCacheDbContext cache, CancellationToken ct)
    {
        var credentials = new ErganiCredentials
        {
            Username = company.ErganiUsername,
            Password = _credentialProtector.Unprotect(company.ErganiPasswordEncrypted),
            Usertype = company.ErganiUsertype,
            BaseUrl  = company.ErganiBaseUrl
        };

        var status = await _healthCheck.CheckAsync(credentials, ct);
        if (status == ErganiServiceStatus.Offline)
        {
            _logger.LogDebug("Ergani offline for company {Id} — retry deferred.", company.Id);

            // Alert mails: "Ergani is down" now, "internet was down" once the connection is back.
            await TrackOutageAsync(company, cache, ct);

            // SMTP only needs internet, not a healthy Ergani endpoint. If the internet is
            // back while Ergani is still down, deliver any previously queued alert emails now.
            if (await _internetCheck.IsOnlineAsync(ct))
                await _emailAlerts.FlushOutboxAsync(company.Id);

            // Remember WHY the queued cards are waiting: they will be sent later with their
            // original scan time and this reason.
            await RecordOutageReasonAsync(company.Id, cache, ct);
            return;
        }

        // Ergani answers again, so the internet works: update the queued internet-outage email
        // in place before flushing the outbox. The Email Log keeps the original row and its final body.
        await EndOutageAsync(company);
        await _emailAlerts.FlushOutboxAsync(company.Id);

        // A protocol later in the same employee/workday makes unresolved scans chronology-sensitive.
        // Pause them before either retry path can submit anything else.
        await ProtectChronologyConflictsAsync(company.Id, db, cache, ct);

        // Scans saved by the scan screens are the first delivery, so they are always sent.
        await FlushPendingSubmissionsAsync(company, cache, ct);

        // The older failed-submission table is only retried when auto-retry is enabled.
        if (company.AutoRetryFailedSubmissions)
            await FlushFailedSubmissionsAsync(company, credentials, db, cache, ct);
    }

    // -- Alert mails -----------------------------------------------------------

    private enum OutageKind { Ergani, Internet }

    private sealed class Outage
    {
        public OutageKind Kind;
        public DateTime Since = DateTime.Now;
        public int Checks = 1;          // consecutive failed checks
        public bool Alerted;
    }

    private readonly Dictionary<int, Outage> _outages = new();

    /// <summary>
    /// Called on every check where Ergani did not answer. Two failed checks in a row (about a minute)
    /// make a real outage, so a short blip sends nothing. When internet is down, create the queued
    /// alert immediately so it appears in Email Log while the outage is still happening.
    /// </summary>
    private async Task TrackOutageAsync(Company company, LocalCache.LocalCacheDbContext cache, CancellationToken ct)
    {
        try
        {
            var internetOnline = await _internetCheck.IsOnlineAsync(ct);
            var kind = internetOnline ? OutageKind.Ergani : OutageKind.Internet;

            Outage? finished = null;
            Outage current;
            lock (_outages)
            {
                if (_outages.TryGetValue(company.Id, out var existing) && existing.Kind == kind)
                {
                    existing.Checks++;
                    current = existing;
                }
                else
                {
                    if (existing is { Kind: OutageKind.Internet }) finished = existing;   // internet is back, Ergani is not
                    current = new Outage { Kind = kind };
                    _outages[company.Id] = current;
                }
            }

            if (finished != null) await UpdateInternetRestoredAsync(company.Id, finished);

            if (current.Checks >= 2 && !current.Alerted)
            {
                current.Alerted = true;
                var queued = await cache.PendingSubmissions.CountAsync(p => p.CompanyId == company.Id && !p.Synced, ct);

                var alert = kind == OutageKind.Internet
                    ? new AlertMessage
                    {
                        Event = AlertEvent.InternetDown,
                        Title = ErganiManager.Data.UiText.T("Internet connection is down"),
                        OccurredAt = current.Since
                    }
                    .Add("Status", ErganiManager.Data.UiText.T("The device cannot reach the internet."))
                    .Add("Down since", current.Since.ToString("dd/MM/yyyy HH:mm"))
                    .Add("Scans waiting", queued.ToString())
                    .Add("What happens now", ErganiManager.Data.UiText.T("This alert is queued if email cannot be sent and will be updated when the internet returns."))
                    : new AlertMessage
                    {
                        Event = AlertEvent.ErganiDown,
                        Title = ErganiManager.Data.UiText.T("Ergani service is down"),
                        OccurredAt = current.Since
                    }
                    .Add("Status", ErganiManager.Data.UiText.T("The internet connection works, but Ergani does not answer."))
                    .Add("Down since", current.Since.ToString("dd/MM/yyyy HH:mm"))
                    .Add("Scans waiting", queued.ToString())
                    .Add("What happens now", ErganiManager.Data.UiText.T("Scans are kept and sent automatically when Ergani answers again."));

                // Await this so the Email Log/outbox write completes before this health-check cycle ends.
                await _emailAlerts.SendAlertAsync(company.Id, alert);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not track the outage for company {Id}.", company.Id);
        }
    }

    /// <summary>Close the outage and update the existing queued email instead of creating a duplicate.</summary>
    private async Task EndOutageAsync(Company company)
    {
        Outage? finished;
        lock (_outages)
        {
            if (!_outages.Remove(company.Id, out finished)) return;
        }

        if (finished.Kind == OutageKind.Internet)
            await UpdateInternetRestoredAsync(company.Id, finished);
    }

    private async Task UpdateInternetRestoredAsync(int companyId, Outage outage)
    {
        if (outage.Checks < 2 || !outage.Alerted) return; // a blip, or no alert was queued

        var end = DateTime.Now;
        var updated = await _emailAlerts.UpdateQueuedAlertAsync(companyId, new AlertMessage
        {
            Event = AlertEvent.InternetDown,
            Title = ErganiManager.Data.UiText.T("Internet connection was down"),
            OccurredAt = outage.Since
        }
        .Add("Down from", outage.Since.ToString("dd/MM/yyyy HH:mm"))
        .Add("Back at", end.ToString("dd/MM/yyyy HH:mm"))
        .Add("Duration", ErganiManager.Data.UiText.F("{0} minute(s)", Math.Max(1, (int)Math.Round((end - outage.Since).TotalMinutes))))
        .Add("What happened", ErganiManager.Data.UiText.T("Scans made during this time were saved and are sent to Ergani automatically.")));

        if (!updated)
            _logger.LogWarning("Internet outage for company {Id} ended, but no queued email was available to update.", companyId);
    }

    /// <summary>Ergani refused a queued scan: mail the details (the employee name is read before the
    /// mail is sent in the background, so the database context is not used after this returns).</summary>
    private async Task AlertRejectedAsync(LocalCache.LocalCacheDbContext cache, PendingSubmission item, string? error)
    {
        try
        {
            var employee = await cache.CachedEmployees.FindAsync(item.EmployeeId);
            var who = employee != null ? $"{employee.FullName} (AFM: {employee.TaxId})" : $"#{item.EmployeeId}";

            _ = _emailAlerts.SendAlertAsync(item.CompanyId, new AlertMessage
            {
                Event = AlertEvent.ScanRejected,
                Title = ErganiManager.Data.UiText.F("Scan rejected by Ergani – {0}", employee?.FullName ?? $"#{item.EmployeeId}")
            }
            .Add("Employee", who)
            .Add("Movement", ErganiManager.Data.UiText.T(item.MovementType))
            .Add("Scan time", item.ScannedAt.ToString("dd/MM/yyyy HH:mm:ss"))
            .Add("Attempts", item.SyncAttempts.ToString())
            .Add("Ergani answer", error)
            .Add("What to do", ErganiManager.Data.UiText.T("Check the API log and correct the card manually in Work card history.")));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not prepare the rejected-scan alert for scan {Id}.", item.Id);
        }
    }

    /// <summary>
    /// Gives the queued cards that have no reason yet the f_aitiologia code that matches the
    /// outage happening right now: no internet → 001 (power / telecommunications), internet fine
    /// but Ergani not answering → 003 (problem connecting to ERGANI). A reason that was already
    /// recorded is never replaced, so it keeps describing the moment the card could not be sent.
    /// </summary>
    private async Task RecordOutageReasonAsync(int companyId, LocalCache.LocalCacheDbContext cache, CancellationToken ct)
    {
        try
        {
            var unmarked = await cache.PendingSubmissions
                .Where(p => p.CompanyId == companyId && !p.Synced && p.LateJustification == null)
                .ToListAsync(ct);
            if (unmarked.Count == 0) return;

            var internetOnline = await _internetCheck.IsOnlineAsync(ct);
            var code = AitiologiaCodes.AutoDetect(erganiOnline: false, internetOnline: internetOnline);

            foreach (var p in unmarked) p.LateJustification = code;
            await cache.SaveChangesAsync(ct);

            _logger.LogInformation(
                "{Count} queued scan(s) of company {Id} waiting: internet {Internet} → f_aitiologia {Code}.",
                unmarked.Count, companyId, internetOnline ? "up" : "down", code);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record the outage reason for company {Id}.", companyId);
        }
    }

    /// <summary>The recorded outage reason is only used when the card is really late; on time
    /// (≤ 10 minutes after the scan) Ergani gets an empty f_aitiologia.</summary>
    private static string? ReasonFor(PendingSubmission item) =>
        DateTime.Now - item.ScannedAt > WorkCardLogRetryService.OnTimeWindow ? item.LateJustification : null;

    /// <summary>
    /// Explicit administrator retry for selected legacy failed submissions. Unlike the
    /// automatic worker, this may process ReviewRequired rows, but only the supplied IDs.
    /// </summary>
    public async Task RetryFailedManuallyAsync(
        int companyId, IEnumerable<int> failedIds, CancellationToken ct = default)
    {
        var ids = failedIds.Distinct().ToList();
        if (ids.Count == 0) return;

        await _pendingGate.WaitAsync(ct);
        var crossProcessAcquired = false;
        try
        {
            crossProcessAcquired = CrossProcessWorkerGate.WaitOne(0);
            if (!crossProcessAcquired)
                throw new InvalidOperationException("Another retry worker is processing the queue. Please try again shortly.");

            if (await _connectionState.EvaluateAsync() != AppConnectionState.Normal)
                throw new InvalidOperationException("The main database is not available. The selected records remain paused.");

            await using var db = new AppDbContext(_connectionState.GetDbOptions());
            var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct);
            if (company == null)
                throw new InvalidOperationException("The selected company could not be found.");

            using var cache = LocalCacheDbContextFactory.Create();
            var credentials = new ErganiCredentials
            {
                Username = company.ErganiUsername,
                Password = _credentialProtector.Unprotect(company.ErganiPasswordEncrypted),
                Usertype = company.ErganiUsertype,
                BaseUrl = company.ErganiBaseUrl
            };

            await FlushFailedSubmissionsAsync(company, credentials, db, cache, ct, ids);
        }
        finally
        {
            if (crossProcessAcquired) CrossProcessWorkerGate.Release();
            _pendingGate.Release();
        }
    }

    /// <summary>
    /// Records an administrator's decision not to submit one chronology-review record.
    /// The row remains in the local cache as an audit record. The shared worker gate
    /// prevents a concurrent automatic retry from submitting it during this decision.
    /// </summary>
    public async Task<bool> MarkReviewedDoNotSubmitAsync(
        int companyId, int? pendingId, int? failedId, CancellationToken ct = default)
    {
        if ((pendingId.HasValue ? 1 : 0) + (failedId.HasValue ? 1 : 0) != 1)
            throw new ArgumentException("Specify exactly one pending or failed record ID.");

        await _pendingGate.WaitAsync(ct);
        var crossProcessAcquired = false;
        try
        {
            crossProcessAcquired = CrossProcessWorkerGate.WaitOne(0);
            if (!crossProcessAcquired)
                throw new InvalidOperationException("Another retry worker is processing the queue. Please try again shortly.");

            using var cache = LocalCacheDbContextFactory.Create();
            const string decision = "Administrator reviewed the chronology conflict and chose not to submit this scan.";

            if (pendingId.HasValue)
            {
                var item = await cache.PendingSubmissions.FirstOrDefaultAsync(
                    p => p.Id == pendingId.Value && p.CompanyId == companyId && p.ReviewRequired, ct);
                if (item is null) return false;
                if (!string.IsNullOrWhiteSpace(item.ErganiProtocol))
                    throw new InvalidOperationException("This record has an Ergani protocol and is protected; it cannot be changed.");

                item.Synced = true;
                item.SyncedAt = DateTime.UtcNow;
                item.ProcessingUntilUtc = null;
                item.LastSyncError = decision;
                item.ReviewRequired = false;
            }
            else
            {
                var item = await cache.FailedSubmissions.FirstOrDefaultAsync(
                    p => p.Id == failedId!.Value && p.CompanyId == companyId && !p.Resolved && p.ReviewRequired, ct);
                if (item is null) return false;
                if (!string.IsNullOrWhiteSpace(item.ResolvedProtocol))
                    throw new InvalidOperationException("This record has an Ergani protocol and is protected; it cannot be changed.");

                item.Resolved = true;
                item.ResolvedAt = DateTime.UtcNow;
                item.LastRetryError = decision;
                item.ReviewRequired = false;
            }

            await cache.SaveChangesAsync(ct);
            return true;
        }
        finally
        {
            if (crossProcessAcquired) CrossProcessWorkerGate.Release();
            _pendingGate.Release();
        }
    }

    private async Task FlushFailedSubmissionsAsync(
        Company company, ErganiCredentials credentials,
        AppDbContext db, LocalCache.LocalCacheDbContext cache, CancellationToken ct,
        IReadOnlyCollection<int>? selectedIds = null)
    {
        var failedQuery = cache.FailedSubmissions
            .Where(f => f.CompanyId == company.Id && !f.Resolved
                        && (f.ResolvedProtocol == null || f.ResolvedProtocol == ""));
        if (selectedIds != null)
            failedQuery = failedQuery.Where(f => selectedIds.Contains(f.Id));
        else
            failedQuery = failedQuery.Where(f => !f.ReviewRequired && f.RetryCount < MaxRetryAttempts);

        var failed = await failedQuery
            .OrderBy(f => f.OriginalScannedAt)
            .ToListAsync(ct);

        if (failed.Count == 0) return;
        _logger.LogInformation("Retrying {Count} failed submission(s) for company {Id}.", failed.Count, company.Id);

        foreach (var item in failed)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                var employee = await db.Employees.FindAsync(new object[] { item.EmployeeId }, ct);
                var branch   = await db.Branches.FindAsync(new object[] { item.BranchId }, ct);

                if (employee == null || branch == null)
                {
                    item.Resolved = true;
                    item.ResolvedAt = DateTime.UtcNow;
                    item.LastRetryError = "Employee or branch deleted.";
                    await cache.SaveChangesAsync(ct);
                    continue;
                }

                var movementTypeCode = WorkCardMovementTypeCodes.FromString(item.MovementType);

                var submission = new CompanyWorkCardSubmission
                {
                    EmployerTaxIdentificationNumber = company.TaxId,
                    BusinessBranchNumber            = branch.BranchNumber,
                    Comments                        = $"Retry — original error: {item.FailureReason}",
                    Details = new WorkCardDetails
                    {
                        CardDetails = new List<WorkCardEntry>
                        {
                            new()
                            {
                                EmployeeTaxIdentificationNumber = employee.TaxId,
                                EmployeeLastName                = employee.LastName,
                                EmployeeFirstName               = employee.FirstName,
                                MovementType                    = movementTypeCode,
                                SubmissionDate                  = DateOnly.FromDateTime(item.OriginalScannedAt.Date),
                                MovementDateTime                = new DateTimeOffset(item.OriginalScannedAt,
                                                                    TimeZoneInfo.Local.GetUtcOffset(item.OriginalScannedAt)),
                                LateDeclarationJustification    = "EMPLOYER_SYSTEMS_UNAVAILABLE"
                            }
                        }
                    }
                };

                var envelope = new WorkCardSubmissionEnvelope
                {
                    Cards = new WorkCardCardArray { Card = new List<CompanyWorkCardSubmission> { submission } }
                };

                var result = await _erganiClient.SubmitWorkCardAsync(credentials, envelope, ct);

                var first = result.Data?.FirstOrDefault();
                item.RetryCount++;
                item.LastRetryAt = DateTime.UtcNow;

                if (result.Success && first != null && !first.IsBusinessError)
                {
                    item.Resolved = true;
                    item.ResolvedAt = DateTime.UtcNow;
                    item.ResolvedProtocol = first.Protocol;
                    item.LastRetryError = null;
                    // The administrator explicitly approved this retry and Ergani accepted it.
                    // Clear the chronology-review flag so this resolved record no longer counts
                    // as an outstanding error or blocks later scans.
                    item.ReviewRequired = false;
                    item.ReviewReason = null;

                    var wc = await db.WorkCards
                        .FirstOrDefaultAsync(w => w.EmployeeId == item.EmployeeId
                            && w.MovementDateTime == item.OriginalScannedAt, ct);
                    if (wc != null)
                    {
                        wc.SubmittedToErgani = true;
                        wc.Protocol = first.Protocol;
                        wc.SubmissionId = first.SubmissionId;
                    }

                    db.ApiSubmissionLogs.Add(new ApiSubmissionLog
                    {
                        CompanyId = company.Id, EmployeeId = employee.Id,
                        SubmissionType = "WorkCard-Retry",
                        WorkCardId = wc?.Id,
                        RequestPayloadJson = result.RequestPayloadJson,
                        ResponseRawJson = result.ResponseRawJson,
                        SubmissionId = first.SubmissionId,
                        Protocol = first.Protocol,
                        SubmissionDate = DateTime.UtcNow,
                        HttpStatusCode = result.HttpStatusCode,
                        Success = true, DurationMs = result.DurationMs
                    });

                    await db.SaveChangesAsync(ct);
                    _logger.LogInformation("Retry succeeded for employee {EId}, Protocol: {P}",
                        item.EmployeeId, first.Protocol);
                }
                else if (result.IsOutcomeUnknown)
                {
                    item.ReviewRequired = true;
                    item.ReviewReason = "Outcome unknown – verify in Ergani before resending.";
                    item.LastRetryError = result.ErrorMessage;
                }
                else
                {
                    item.LastRetryError = result.IsBusinessError
                        ? result.BusinessErrorDescription : result.ErrorMessage;
                    if (item.RetryCount >= MaxRetryAttempts)
                        _logger.LogWarning("Max retries reached for FailedSubmission {Id}.", item.Id);
                }

                await cache.SaveChangesAsync(ct);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (Exception ex)
            {
                item.RetryCount++;
                item.LastRetryAt = DateTime.UtcNow;
                item.LastRetryError = ex.Message;
                await cache.SaveChangesAsync(ct);
                _logger.LogError(ex, "Exception retrying FailedSubmission {Id}.", item.Id);
            }
        }
    }

    /// <summary>
    /// Sends scans that the scan screens saved locally. Runs in the background, so a slow or
    /// unreachable Ergani never holds up the next person scanning.
    ///
    /// * Success                        → marked synced.
    /// * Ergani rejected the card       → marked handled; the failed API-log row (updated in place
    ///                                    by the submitter) can be retried from the API Log page.
    /// * Network / Ergani outage        → stays queued and is retried on the next cycle, with no
    ///                                    attempt limit, so a long outage can never lose a scan.
    /// </summary>
    /// <summary>
    /// If an employee already has a protocol-bearing WorkCard on a workday, every unresolved
    /// local scan for that employee and calendar day is paused for administrator review. This
    /// deliberately includes scans both before and after the acknowledged event.
    /// </summary>
    private async Task ProtectChronologyConflictsAsync(
        int companyId, AppDbContext db, LocalCache.LocalCacheDbContext cache, CancellationToken ct)
    {
        // A protocol is conclusive evidence of an acknowledgement. Recover rows where the
        // process stopped after saving the protocol but before saving the queue acknowledgement.
        var protocolPending = await cache.PendingSubmissions
            .Where(p => p.CompanyId == companyId && !p.Synced
                        && p.ErganiProtocol != null && p.ErganiProtocol != "")
            .ToListAsync(ct);
        foreach (var item in protocolPending)
        {
            item.Synced = true;
            item.SyncedAt ??= DateTime.UtcNow;
            item.ProcessingUntilUtc = null;
        }

        var protocolFailed = await cache.FailedSubmissions
            .Where(f => f.CompanyId == companyId && !f.Resolved
                        && f.ResolvedProtocol != null && f.ResolvedProtocol != "")
            .ToListAsync(ct);
        foreach (var item in protocolFailed)
        {
            item.Resolved = true;
            item.ResolvedAt ??= DateTime.UtcNow;
        }

        var pending = await cache.PendingSubmissions
            .Where(p => p.CompanyId == companyId && !p.Synced && !p.ReviewRequired
                        && (p.ErganiProtocol == null || p.ErganiProtocol == ""))
            .ToListAsync(ct);
        var failed = await cache.FailedSubmissions
            .Where(f => f.CompanyId == companyId && !f.Resolved && !f.ReviewRequired
                        && (f.ResolvedProtocol == null || f.ResolvedProtocol == ""))
            .ToListAsync(ct);

        var unresolved = pending.Select(p => new { p.EmployeeId, WorkDate = p.ScannedAt.Date })
            .Concat(failed.Select(f => new { f.EmployeeId, WorkDate = f.OriginalScannedAt.Date }))
            .ToList();
        if (unresolved.Count == 0) return;

        var employeeIds = unresolved.Select(x => x.EmployeeId).Distinct().ToList();
        var minDate = unresolved.Min(x => x.WorkDate);
        var maxDate = unresolved.Max(x => x.WorkDate).AddDays(1);

        var acknowledged = await db.WorkCards
            .Where(w => employeeIds.Contains(w.EmployeeId)
                        && w.Employee != null && w.Employee.CompanyId == companyId
                        && w.Protocol != null && w.Protocol != ""
                        && w.MovementDateTime >= minDate && w.MovementDateTime < maxDate)
            .Select(w => new { w.EmployeeId, w.MovementDateTime })
            .ToListAsync(ct);
        var localAcknowledged = await cache.PendingSubmissions
            .Where(p => p.CompanyId == companyId && p.ErganiProtocol != null && p.ErganiProtocol != ""
                        && employeeIds.Contains(p.EmployeeId)
                        && p.ScannedAt >= minDate && p.ScannedAt < maxDate)
            .Select(p => new { p.EmployeeId, MovementDateTime = p.ScannedAt })
            .ToListAsync(ct);
        var legacyAcknowledged = await cache.FailedSubmissions
            .Where(f => f.CompanyId == companyId && f.ResolvedProtocol != null && f.ResolvedProtocol != ""
                        && employeeIds.Contains(f.EmployeeId)
                        && f.OriginalScannedAt >= minDate && f.OriginalScannedAt < maxDate)
            .Select(f => new { f.EmployeeId, MovementDateTime = f.OriginalScannedAt })
            .ToListAsync(ct);

        // Only a protocol at or after an unresolved scan makes that scan chronology-sensitive.
        // An earlier, already-approved arrival must not block a legitimate later departure.
        var acknowledgedEvents = acknowledged
            .Select(x => (x.EmployeeId, At: x.MovementDateTime))
            .Concat(localAcknowledged.Select(x => (x.EmployeeId, At: x.MovementDateTime)))
            .Concat(legacyAcknowledged.Select(x => (x.EmployeeId, At: x.MovementDateTime)))
            .ToList();

        const string reason = "A later or same-time attendance event for this employee already has an Ergani protocol. Check the Ergani portal and API response before deciding whether to retry or discard this earlier unsubmitted record.";

        var changed = false;
        var newlyPaused = new List<ChronologyReviewAlertItem>();
        foreach (var item in pending)
        {
            if (!acknowledgedEvents.Any(e => e.EmployeeId == item.EmployeeId && e.At >= item.ScannedAt)) continue;
            item.ReviewRequired = true;
            item.ReviewReason = reason;
            item.ProcessingUntilUtc = null;
            changed = true;
            newlyPaused.Add(new ChronologyReviewAlertItem(companyId, item.EmployeeId, item.ScannedAt, item.MovementType));
            _logger.LogWarning("Pending work card {Id} paused for manual chronology review (employee {EmployeeId}, {Date}).",
                item.Id, item.EmployeeId, item.ScannedAt.Date);
        }

        foreach (var item in failed)
        {
            if (!acknowledgedEvents.Any(e => e.EmployeeId == item.EmployeeId && e.At >= item.OriginalScannedAt)) continue;
            item.ReviewRequired = true;
            item.ReviewReason = reason;
            changed = true;
            newlyPaused.Add(new ChronologyReviewAlertItem(companyId, item.EmployeeId, item.OriginalScannedAt, item.MovementType));
            _logger.LogWarning("Failed work card {Id} paused for manual chronology review (employee {EmployeeId}, {Date}).",
                item.Id, item.EmployeeId, item.OriginalScannedAt.Date);
        }

        if (changed || protocolPending.Count > 0 || protocolFailed.Count > 0)
            await cache.SaveChangesAsync(ct);

        // Only newly paused records generate an alert. Subsequent retry cycles leave the
        // review state untouched and therefore cannot spam the administrator.
        if (newlyPaused.Count > 0)
        {
            var companyName = await db.Companies.AsNoTracking()
                .Where(c => c.Id == companyId)
                .Select(c => c.Name)
                .FirstOrDefaultAsync(ct) ?? $"#{companyId}";

            await ChronologyReviewAlert.SendAsync(
                _emailAlerts, cache,
                new Dictionary<int, string> { [companyId] = companyName },
                newlyPaused);
        }
    }

    private async Task FlushPendingSubmissionsAsync(
        Company company, LocalCache.LocalCacheDbContext cache, CancellationToken ct)
    {
        await _pendingGate.WaitAsync(ct);
        try
        {
            await FlushPendingSubmissionsCoreAsync(company, cache, ct);
        }
        finally
        {
            _pendingGate.Release();
        }
    }

    private async Task FlushPendingSubmissionsCoreAsync(
        Company company, LocalCache.LocalCacheDbContext cache, CancellationToken ct)
    {
        var pending = await cache.PendingSubmissions
            .Where(p => p.CompanyId == company.Id && !p.Synced && !p.ReviewRequired
                        && (p.ErganiProtocol == null || p.ErganiProtocol == "")
                        && (p.ProcessingUntilUtc == null || p.ProcessingUntilUtc <= DateTime.UtcNow))
            .OrderBy(p => p.ScannedAt)
            .ToListAsync(ct);

        if (pending.Count == 0) return;
        _logger.LogInformation("Sending {Count} queued scan(s) for company {Id}.",
            pending.Count, company.Id);

        foreach (var item in pending)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                // Claim before the external call; a five-minute lease recovers after crashes.
                item.ProcessingUntilUtc = DateTime.UtcNow.AddMinutes(5);
                item.SyncAttempts++;
                await cache.SaveChangesAsync(ct);
                Notify(item.Id, QueuedScanStatus.Retrying, null, item.LastSyncError, item.SyncAttempts);

                // The age of the scan decides f_aitiologia inside the submitter
                // (empty within 10 minutes, a justification code after that).
                var outcome = await _workCardSubmitter.SubmitAsync(new WorkCardSubmissionRequest
                {
                    EmployeeId = item.EmployeeId, CompanyId = item.CompanyId,
                    BranchId = item.BranchId, MovementType = item.MovementType,
                    MovementDateTime = item.ScannedAt          // always the time of the scan
                }, ReasonFor(item));

                item.ProcessingUntilUtc = null;

                if (!string.IsNullOrWhiteSpace(outcome.Protocol))
                    item.ErganiProtocol = outcome.Protocol;
                if (!string.IsNullOrWhiteSpace(outcome.SubmissionId))
                    item.ErganiSubmissionId = outcome.SubmissionId;
                if (!string.IsNullOrWhiteSpace(outcome.ResponseRawJson))
                    item.ErganiResponseRawJson = outcome.ResponseRawJson;

                if (outcome.Success || !string.IsNullOrWhiteSpace(outcome.Protocol))
                {
                    item.Synced = true;
                    item.SyncedAt = DateTime.UtcNow;
                    item.LastSyncError = null;
                    await cache.SaveChangesAsync(ct);
                    Notify(item.Id, QueuedScanStatus.Sent, outcome.Protocol, null, item.SyncAttempts);
                }
                else if (outcome.IsBusinessError)
                {
                    // Resending an unchanged card will not help; keep it visible in the API log.
                    item.Synced = true;
                    item.SyncedAt = DateTime.UtcNow;
                    item.LastSyncError = outcome.ErrorMessage;
                    await cache.SaveChangesAsync(ct);
                    _logger.LogWarning("Ergani rejected queued scan {Id}: {Error}", item.Id, outcome.ErrorMessage);
                    Notify(item.Id, QueuedScanStatus.Rejected, null, outcome.ErrorMessage, item.SyncAttempts);
                    await AlertRejectedAsync(cache, item, outcome.ErrorMessage);
                }
                else if (outcome.IsOutcomeUnknown)
                {
                    item.ReviewRequired = true;
                    item.ReviewReason = "Outcome unknown – verify in Ergani before resending.";
                    item.LastSyncError = outcome.ErrorMessage;
                    await cache.SaveChangesAsync(ct);
                    Notify(item.Id, QueuedScanStatus.Waiting, null, item.ReviewReason, item.SyncAttempts);
                    _logger.LogWarning("Queued scan {Id} paused for administrator review because the submission outcome is unknown.", item.Id);
                    break;
                }
                else
                {
                    // Failures before the submission request started are eligible for automatic retry.
                    item.LastSyncError = outcome.ErrorMessage;
                    await cache.SaveChangesAsync(ct);
                    await RecordOutageReasonAsync(company.Id, cache, ct);
                    _logger.LogInformation("Queued scan {Id} not delivered yet: {Error}", item.Id, outcome.ErrorMessage);
                    Notify(item.Id, QueuedScanStatus.Waiting, null, outcome.ErrorMessage, item.SyncAttempts);
                    break;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                item.ProcessingUntilUtc = null;
                item.LastSyncError = ex.Message;
                await cache.SaveChangesAsync(ct);
                _logger.LogError(ex, "Exception sending queued scan {Id}; will retry.", item.Id);
                await RecordOutageReasonAsync(company.Id, cache, ct);
                Notify(item.Id, QueuedScanStatus.Waiting, null, ex.Message, item.SyncAttempts);
                break;
            }
        }


    }

    /// <summary>
    /// Immediately retries only the selected locally queued scans. The normal background
    /// worker remains responsible for automatic retries; the gate prevents the two paths
    /// from sending the same PendingSubmission concurrently.
    /// </summary>
    public async Task<IReadOnlyList<(int PendingId, bool Success, string? Protocol, string? Error)>>
        RetryPendingAsync(IEnumerable<int> pendingIds, CancellationToken ct = default)
    {
        var ids = pendingIds.Distinct().ToList();
        var results = new List<(int PendingId, bool Success, string? Protocol, string? Error)>();
        if (ids.Count == 0)
            return results;

        await _pendingGate.WaitAsync(ct);
        var crossProcessAcquired = false;
        try
        {
            crossProcessAcquired = CrossProcessWorkerGate.WaitOne(0);
            if (!crossProcessAcquired)
            {
                foreach (var id in ids)
                    results.Add((id, false, null, "Another retry worker is processing the queue. Automatic retry will continue."));
                return results;
            }

            using var cache = LocalCacheDbContextFactory.Create();
            var items = await cache.PendingSubmissions
                .Where(p => ids.Contains(p.Id) && (!p.Synced || p.ReviewRequired)
                    && (p.ErganiProtocol == null || p.ErganiProtocol == "")
                    && (p.ProcessingUntilUtc == null || p.ProcessingUntilUtc <= DateTime.UtcNow))
                .OrderBy(p => p.ScannedAt)
                .ToListAsync(ct);

            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                item.ProcessingUntilUtc = DateTime.UtcNow.AddMinutes(5);
                item.SyncAttempts++;
                await cache.SaveChangesAsync(ct);

                try
                {
                    Notify(item.Id, QueuedScanStatus.Retrying, null, item.LastSyncError, item.SyncAttempts);

                    var outcome = await _workCardSubmitter.SubmitAsync(new WorkCardSubmissionRequest
                    {
                        EmployeeId = item.EmployeeId,
                        CompanyId = item.CompanyId,
                        BranchId = item.BranchId,
                        MovementType = item.MovementType,
                        MovementDateTime = item.ScannedAt
                    }, ReasonFor(item));

                    item.ErganiProtocol = outcome.Protocol ?? item.ErganiProtocol;
                    item.ErganiSubmissionId = outcome.SubmissionId ?? item.ErganiSubmissionId;
                    item.ErganiResponseRawJson = outcome.ResponseRawJson ?? item.ErganiResponseRawJson;

                    if (outcome.Success || !string.IsNullOrWhiteSpace(outcome.Protocol))
                    {
                        item.Synced = true;
                        item.SyncedAt = DateTime.UtcNow;
                        item.LastSyncError = null;
                        // Successful administrator retry resolves the chronology review.
                        item.ReviewRequired = false;
                        item.ReviewReason = null;
                        results.Add((item.Id, true, outcome.Protocol, null));
                        Notify(item.Id, QueuedScanStatus.Sent, outcome.Protocol, null, item.SyncAttempts);
                    }
                    else if (outcome.IsBusinessError)
                    {
                        // Ergani rejected the card; do not keep hammering the same invalid request.
                        item.Synced = true;
                        item.SyncedAt = DateTime.UtcNow;
                        item.LastSyncError = outcome.ErrorMessage;
                        results.Add((item.Id, false, null, outcome.ErrorMessage));
                        Notify(item.Id, QueuedScanStatus.Rejected, null, outcome.ErrorMessage, item.SyncAttempts);
                        await AlertRejectedAsync(cache, item, outcome.ErrorMessage);
                    }
                    else if (outcome.IsOutcomeUnknown)
                    {
                        item.ReviewRequired = true;
                        item.ReviewReason = "Outcome unknown – verify in Ergani before resending.";
                        item.LastSyncError = outcome.ErrorMessage;
                        results.Add((item.Id, false, null, item.ReviewReason));
                        Notify(item.Id, QueuedScanStatus.Waiting, null, item.ReviewReason, item.SyncAttempts);
                    }
                    else
                    {
                        item.LastSyncError = outcome.ErrorMessage;
                        results.Add((item.Id, false, null, outcome.ErrorMessage));
                        Notify(item.Id, QueuedScanStatus.Waiting, null, outcome.ErrorMessage, item.SyncAttempts);
                    }
                }
                catch (Exception ex)
                {
                    item.LastSyncError = ex.Message;
                    results.Add((item.Id, false, null, ex.Message));
                    Notify(item.Id, QueuedScanStatus.Waiting, null, ex.Message, item.SyncAttempts);
                }

                item.ProcessingUntilUtc = null;
                await cache.SaveChangesAsync(ct);
            }

            // Distinguish completed rows from rows currently leased by another process.
            var stillPending = await cache.PendingSubmissions
                .Where(p => ids.Contains(p.Id) && !p.Synced)
                .Select(p => p.Id).ToListAsync(ct);
            foreach (var missing in ids.Except(items.Select(i => i.Id)))
                results.Add(stillPending.Contains(missing)
                    ? (missing, false, null, "Already being processed; automatic retry will continue.")
                    : (missing, true, null, "Already sent or no longer queued."));

            return results;
        }
        finally
        {
            if (crossProcessAcquired) CrossProcessWorkerGate.Release();
            _pendingGate.Release();
        }
    }
}
