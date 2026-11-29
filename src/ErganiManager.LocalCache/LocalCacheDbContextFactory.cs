using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ErganiManager.LocalCache;

public static class LocalCacheDbContextFactory
{
    // One process-wide gate protects the first-run migration/adoption sequence and
    // maintenance operations from racing each other.
    internal static readonly object MigrationGate = new();

    // Migrations/adoption only need to run once for each database path per process.
    // The value is assigned only after successful initialization and cleared by cache deletion.
    private static string? _migratedDbPath;

    /// <summary>
    /// Opens the durable local SQLite cache and applies EF Core migrations once per database path
    /// per process. Existing pre-migrations databases are adopted only after exact schema validation.
    /// No existing cache is deleted or rebuilt automatically.
    /// </summary>
    public static LocalCacheDbContext Create()
    {
        var dbPath = Path.GetFullPath(AppPaths.GetLocalCacheDbPath());
        LocalCacheDbContext? context = null;

        try
        {
            context = new LocalCacheDbContext(BuildOptions(dbPath));

            lock (MigrationGate)
            {
                var pathComparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;

                if (!string.Equals(_migratedDbPath, dbPath, pathComparison))
                {
                    LocalCacheSchemaAdoption.EnsureMigrated(context, dbPath);

                    // Record initialization only after adoption/migration and validation succeed.
                    _migratedDbPath = dbPath;
                }
            }

            return context;
        }
        catch (LocalCacheUpgradeException)
        {
            context?.Dispose();
            throw;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            // SQLITE_BUSY / SQLITE_LOCKED are transient operational conditions, not schema failures.
            // Preserve the original exception so callers do not offer destructive cache recovery.
            context?.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            context?.Dispose();
            throw new LocalCacheUpgradeException(
                "The local offline cache could not be opened safely. The existing cache has been preserved.", ex);
        }
    }

    private static DbContextOptions<LocalCacheDbContext> BuildOptions(string dbPath) =>
        new DbContextOptionsBuilder<LocalCacheDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

    /// <summary>
    /// Deletes the local cache database. With <paramref name="backup"/> the old file is first copied
    /// to a timestamped .bak (the 3 newest are kept). This operation is intentionally explicit;
    /// startup migrations never call it.
    /// </summary>
    public static string? DeleteLocalCache(bool backup)
    {
        lock (MigrationGate)
        {
            var dbPath = Path.GetFullPath(AppPaths.GetLocalCacheDbPath());

            // Invalidate initialization state before deleting/rebuilding the database.
            // If deletion fails, the next Create() will retry safe initialization.
            _migratedDbPath = null;

            return RebuildCore(dbPath, backup);
        }
    }

    /// <summary>Number of scans not yet synced and failed submissions not yet resolved.</summary>
    public static (int Pending, int Failed) GetUnsyncedCounts()
    {
        if (!File.Exists(AppPaths.GetLocalCacheDbPath())) return (0, 0);
        using var cache = Create();
        return (cache.PendingSubmissions.Count(p => !p.Synced),
                cache.FailedSubmissions.Count(f => !f.Resolved));
    }

    private static string? RebuildCore(string dbPath, bool backup)
    {
        string? bakPath = null;

        // Release SQLite file handles held by the connection pool.
        SqliteConnection.ClearAllPools();

        if (backup && File.Exists(dbPath))
        {
            bakPath = $"{dbPath}.{DateTime.Now:yyyyMMdd-HHmmssfff}.bak";
            // Use SQLite's backup API so the .bak includes a consistent snapshot,
            // including committed data in WAL mode.
            using var source = new SqliteConnection($"Data Source={dbPath}");
            using var destination = new SqliteConnection($"Data Source={bakPath}");
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);

            var directory = Path.GetDirectoryName(dbPath)!;
            var name = Path.GetFileName(dbPath);
            foreach (var old in Directory.GetFiles(directory, name + ".*.bak")
                         .OrderByDescending(file => file, StringComparer.Ordinal).Skip(3))
            {
                try { File.Delete(old); } catch { /* best effort retention cleanup */ }
            }
        }

        // Do not report a successful rebuild if any live database file remains.
        // The backup has already completed, so a deletion failure is safe to report.
        foreach (var file in new[]
                 {
                     dbPath, dbPath + "-wal", dbPath + "-shm",
                     dbPath + "-journal", dbPath + ".schema"
                 })
        {
            if (File.Exists(file))
                File.Delete(file);
        }

        return bakPath;
    }
}

/// <summary>Used by dotnet-ef design-time tooling only.</summary>
public class LocalCacheDbContextDesignTimeFactory : IDesignTimeDbContextFactory<LocalCacheDbContext>
{
    public LocalCacheDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<LocalCacheDbContext>()
            .UseSqlite("Data Source=design_time_local_cache.db")
            .Options;

        return new LocalCacheDbContext(options);
    }
}