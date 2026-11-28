using System.Collections.Concurrent;
using System.Text;
using ErganiManager.Core.Interfaces;
using ErganiManager.Core.Models;
using ErganiManager.Data;
using ErganiManager.Data.Entities;
using ErganiManager.LocalCache;
using ErganiManager.LocalCache.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ErganiManager.Core.Services;

public class AuthService : IAuthService
{
    private readonly IConnectionStateService _connectionState;
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ICompanyContext _companyContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IOfflineMenuStore _offlineMenuStore;
    private readonly ILogger<AuthService> _logger;
    private readonly ITextTranslator _text;

    // Process-wide throttle shared by transient AuthService instances.
    private static readonly ConcurrentDictionary<string, LoginAttemptState> LoginAttempts =
        new(StringComparer.OrdinalIgnoreCase);

    // A valid BCrypt hash at the same work factor as real user hashes. This keeps
    // the unknown-user path doing comparable password-verification work.
    private static readonly Lazy<string> DummyPasswordHash = new(
        () => BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N"), workFactor: 12));

    private sealed class LoginAttemptState
    {
        public readonly object Sync = new();
        public int ConsecutiveFailures;
        public DateTime BlockedUntilUtc;
        public DateTime LastAttemptUtc;
    }

    private static readonly TimeSpan[] FailureDelays =
    {
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30)
    };

    private static readonly TimeSpan FailureResetWindow = TimeSpan.FromMinutes(15);

    public AuthService(
        IConnectionStateService connectionState,
        IDbContextFactory<AppDbContext> dbFactory,
        ICompanyContext companyContext,
        IPasswordHasher passwordHasher,
        IOfflineMenuStore offlineMenuStore,
        ILogger<AuthService> logger,
        ITextTranslator text)
    {
        _connectionState = connectionState;
        _dbFactory = dbFactory;
        _companyContext = companyContext;
        _passwordHasher = passwordHasher;
        _offlineMenuStore = offlineMenuStore;
        _logger = logger;
        _text = text;
    }

    public async Task<LoginResult> LoginAsync(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            return LoginResult.Fail(_text.Translate("Username and password are required."));

        username = username.Trim();

        var throttleKey = NormalizeUsername(username);
        var remaining = GetThrottleDelay(throttleKey);
        if (remaining > TimeSpan.Zero)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
            _logger.LogWarning("Login temporarily throttled for username {Username}.", username);
            return LoginResult.Fail(_text.Format("Too many failed login attempts. Try again in {0} seconds.", seconds));
        }

        var state = await _connectionState.EvaluateAsync();

        string? onlineError = null;
        if (state == AppConnectionState.Normal)
        {
            try
            {
                var onlineResult = await TryOnlineLoginAsync(username, password);
                if (onlineResult.Success) ClearLoginFailures(throttleKey);
                return onlineResult;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Online login failed unexpectedly; trying the offline user database.");
                onlineError = ex.GetBaseException().Message;
            }
        }

        if (!await _connectionState.HasCachedUsersAsync())
        {
            _logger.LogWarning(
                "Login blocked for {Username}: main database state {State} ({Reason}) and no offline users exist.",
                username, state, _connectionState.LastFailureReason);

            var failure = string.IsNullOrWhiteSpace(_connectionState.LastFailureReason) ? onlineError : _connectionState.LastFailureReason;
            var reason = string.IsNullOrWhiteSpace(failure) ? string.Empty : $" ({failure})";

            return LoginResult.Fail(state == AppConnectionState.SchemaIncomplete
                ? _text.Format("The database schema is incomplete{0}. Restart the application to run database setup.", reason)
                : _text.Format("The database is not available and there is no offline user database yet{0}. Restart the application to run database setup.", reason));
        }

        _logger.LogWarning("Main database not available ({State}). Falling back to offline login for user {Username}.",
            state, username);
        var offline = await TryOfflineLoginAsync(username, password);
        if (offline.Success) ClearLoginFailures(throttleKey);

        if (!offline.Success && onlineError != null)
            return LoginResult.Fail(_text.Format("{0} Database error: {1}", offline.ErrorMessage, onlineError));

        return offline;
    }

    private async Task<LoginResult> TryOnlineLoginAsync(string username, string password)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();

        // Do Unicode-aware, culture-independent matching in .NET. SQLite's UPPER()
        // only handles ASCII, so applying it in SQL can break Greek usernames.
        var activeUsers = await db.Users
            .AsNoTracking()
            .Where(u => u.IsActive)
            .Select(u => new { u.Id, u.Username })
            .ToListAsync();

        var match = activeUsers.FirstOrDefault(u =>
            string.Equals(NormalizeUsername(u.Username), NormalizeUsername(username), StringComparison.OrdinalIgnoreCase));

        AppUser? user = match == null
            ? null
            : await db.Users
                .Include(u => u.Company)
                .Include(u => u.Branch)
                .FirstOrDefaultAsync(u => u.Id == match.Id && u.IsActive);

        var passwordValid = user == null
            ? _passwordHasher.Verify(password, DummyPasswordHash.Value)
            : _passwordHasher.Verify(password, user.PasswordHash);

        if (user == null || !passwordValid)
        {
            RegisterLoginFailure(username);
            _logger.LogWarning("Login failed for user {Username}: invalid credentials.", username);
            return LoginResult.Fail(_text.Translate("Invalid username or password."));
        }

        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        var session = new UserSession
        {
            UserId = user.Id,
            Username = user.Username,
            Role = user.Role.ToAppRole(),
            CompanyId = user.CompanyId,
            CompanyName = user.Company?.Name,
            BranchId = user.BranchId,
            BranchName = user.Branch?.Name,
            AllowedMenus = MenuKeys.Parse(user.AllowedMenus),
            CanSaveCredentials = user.CanSaveCredentials,
            IsOfflineSession = false
        };

        _companyContext.SetSession(session);
        await RefreshCachedUserAsync(user);
        return LoginResult.Ok(session);
    }

    private async Task<LoginResult> TryOfflineLoginAsync(string username, string password)
    {
        var cachePath = ErganiManager.LocalCache.AppPaths.GetLocalCacheDbPath();
        if (!File.Exists(cachePath))
            return LoginResult.Fail(_text.Translate("Database setup is required. No local offline user database exists."));

        var options = new DbContextOptionsBuilder<LocalCacheDbContext>()
            .UseSqlite($"Data Source={cachePath}")
            .Options;
        using var cache = new LocalCacheDbContext(options);

        // Compare in .NET so offline matching follows the same Unicode and case rules
        // as online login, independent of SQLite's limited case conversion.
        var cachedUsers = await cache.CachedUsers
            .Where(u => u.IsActive)
            .ToListAsync();

        var cachedUser = cachedUsers.FirstOrDefault(u =>
            string.Equals(NormalizeUsername(u.Username), NormalizeUsername(username), StringComparison.OrdinalIgnoreCase));

        var passwordValid = cachedUser == null
            ? _passwordHasher.Verify(password, DummyPasswordHash.Value)
            : _passwordHasher.Verify(password, cachedUser.PasswordHash);

        if (cachedUser == null || !passwordValid)
        {
            RegisterLoginFailure(username);
            _logger.LogWarning("Offline login failed for user {Username}: invalid credentials or not cached.", username);
            return LoginResult.Fail(_text.Translate("Invalid username or password. (Offline mode — only previously synced users can log in.)"));
        }

        var session = new UserSession
        {
            UserId = cachedUser.SourceUserId,
            Username = cachedUser.Username,
            Role = RoleMapping.FromCachedText(cachedUser.Role),
            CompanyId = cachedUser.CompanyId,
            CompanyName = cachedUser.CompanyName,
            BranchId = cachedUser.BranchId,
            BranchName = cachedUser.BranchName,
            AllowedMenus = MenuKeys.Parse(_offlineMenuStore.Get(cachedUser.SourceUserId)),
            CanSaveCredentials = false,
            IsOfflineSession = true
        };

        _companyContext.SetSession(session);
        return LoginResult.Ok(session);
    }

    private static string NormalizeUsername(string username) =>
        username.Trim().Normalize(NormalizationForm.FormKC);

    private static TimeSpan GetThrottleDelay(string key)
    {
        if (!LoginAttempts.TryGetValue(key, out var state)) return TimeSpan.Zero;
        lock (state.Sync)
        {
            var remaining = state.BlockedUntilUtc - DateTime.UtcNow;
            if (remaining > TimeSpan.Zero) return remaining;
            if (state.BlockedUntilUtc != DateTime.MinValue) state.BlockedUntilUtc = DateTime.MinValue;
            return TimeSpan.Zero;
        }
    }

    private static void RegisterLoginFailure(string username)
    {
        var key = NormalizeUsername(username);
        var state = LoginAttempts.GetOrAdd(key, _ => new LoginAttemptState());
        lock (state.Sync)
        {
            var now = DateTime.UtcNow;
            if (state.LastAttemptUtc != DateTime.MinValue &&
                now - state.LastAttemptUtc > FailureResetWindow)
            {
                state.ConsecutiveFailures = 0;
                state.BlockedUntilUtc = DateTime.MinValue;
            }

            state.ConsecutiveFailures++;
            state.LastAttemptUtc = now;
            if (state.ConsecutiveFailures >= 3)
            {
                var delayIndex = Math.Min(state.ConsecutiveFailures - 3, FailureDelays.Length - 1);
                state.BlockedUntilUtc = now.Add(FailureDelays[delayIndex]);
            }
        }

        if (LoginAttempts.Count > 4096)
        {
            foreach (var entry in LoginAttempts)
            {
                lock (entry.Value.Sync)
                {
                    if (DateTime.UtcNow - entry.Value.LastAttemptUtc > TimeSpan.FromHours(1))
                        LoginAttempts.TryRemove(entry.Key, out _);
                }
            }
        }
    }

    private static void ClearLoginFailures(string username)
    {
        LoginAttempts.TryRemove(NormalizeUsername(username), out _);
    }

    private async Task RefreshCachedUserAsync(AppUser user)
    {
        try
        {
            using var cache = LocalCacheDbContextFactory.Create();
            await OfflineUserCache.UpsertAsync(cache, user, _offlineMenuStore);
            await cache.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not refresh the offline copy of user {Username}.", user.Username);
        }
    }

    public void Logout()
    {
        _companyContext.Clear();
    }
}
