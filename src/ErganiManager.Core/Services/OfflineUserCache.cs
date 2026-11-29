using System.Text;
using ErganiManager.Data.Entities;
using ErganiManager.Core.Interfaces;
using ErganiManager.LocalCache;
using ErganiManager.LocalCache.Entities;
using Microsoft.EntityFrameworkCore;

namespace ErganiManager.Core.Services;

/// <summary>
/// Writes copies of main-database users into the local (offline) cache so they can
/// still log in when the main database is not available.
/// </summary>
internal static class OfflineUserCache
{
    // AuthService is transient, so serialize cache refreshes across all instances.
    // This closes the lookup/insert race that can otherwise violate the unique username index.
    private static readonly SemaphoreSlim RefreshGate = new(1, 1);

    /// <summary>Adds or updates and saves the cached copy of <paramref name="user"/>.</summary>
    public static async Task UpsertAsync(LocalCacheDbContext cache, AppUser user, IOfflineMenuStore offlineMenuStore)
    {
        await RefreshGate.WaitAsync();
        try
        {
            // The main-database user can be recreated with a new primary key while keeping
            // the same username. Match by source ID first, then by normalized username so
            // we update that existing offline row instead of inserting a duplicate.
            var cachedUsers = await cache.CachedUsers.ToListAsync();
            var normalizedUsername = NormalizeUsername(user.Username);

            var existing = cachedUsers.FirstOrDefault(u => u.SourceUserId == user.Id);
            var usernameOwner = cachedUsers.FirstOrDefault(u =>
                string.Equals(NormalizeUsername(u.Username), normalizedUsername, StringComparison.OrdinalIgnoreCase));

            if (existing != null && usernameOwner != null && existing.Id != usernameOwner.Id)
            {
                // Do not silently overwrite a different cached account if the source user
                // has been renamed to a username already owned by another offline account.
                throw new InvalidOperationException(
                    $"Cannot refresh offline user '{user.Username}': the username is already assigned to a different cached user.");
            }

            if (existing == null)
            {
                existing = usernameOwner ?? new CachedUser();
                if (usernameOwner == null)
                    cache.CachedUsers.Add(existing);
            }

            existing.SourceUserId = user.Id;
            existing.Username = user.Username;
            existing.PasswordHash = user.PasswordHash;
            existing.Role = user.Role.ToString();
            existing.CompanyId = user.CompanyId;
            existing.CompanyName = user.Company?.Name;
            existing.BranchId = user.BranchId;
            existing.BranchName = user.Branch?.Name;
            existing.IsActive = user.IsActive;
            existing.LastSyncAt = DateTime.UtcNow;

            // Menu restrictions live in a small file next to the cache (see OfflineMenuStore).
            offlineMenuStore.Set(user.Id, user.AllowedMenus);
            await cache.SaveChangesAsync();
        }
        finally
        {
            RefreshGate.Release();
        }
    }

    private static string NormalizeUsername(string username) =>
        username.Trim().Normalize(NormalizationForm.FormKC);
}
