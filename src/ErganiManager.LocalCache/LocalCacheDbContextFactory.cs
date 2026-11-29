using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ErganiManager.LocalCache;

public static class LocalCacheDbContextFactory
{
    private static readonly object Gate = new();
    private static bool _schemaChecked;

    /// <summary>
    /// Builds a working LocalCacheDbContext pointed at the standard OS-specific
    /// local cache file. This always uses SQLite — the local cache is never
    /// configurable, by design, since it must work with zero setup.
    ///
    /// The cache contains durable offline work, including attendance scans that may not
    /// have reached the server. Startup upgrades are additive and fail closed: they never
    /// rebuild or delete an existing cache database.
    /// </summary>
    public static LocalCacheDbContext Create()
    {
        var dbPath = AppPaths.GetLocalCacheDbPath();
        EnsureSchemaCurrent(dbPath);

        var context = new LocalCacheDbContext(BuildOptions(dbPath));
        context.Database.EnsureCreated();
        return context;
    }

    private static DbContextOptions<LocalCacheDbContext> BuildOptions(string dbPath) =>
        new DbContextOptionsBuilder<LocalCacheDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

    // ── Schema signature ──────────────────────────────────────────────────────

    /// <summary>Hash of the cache model (entities, columns, nullability, indexes).</summary>
    public static string ComputeModelSignature()
    {
        using var ctx = new LocalCacheDbContext(BuildOptions(AppPaths.GetLocalCacheDbPath()));
        var sb = new StringBuilder();

        foreach (var entity in ctx.Model.GetEntityTypes().OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            sb.Append(entity.Name).Append('{');
            foreach (var prop in entity.GetProperties().OrderBy(p => p.Name, StringComparer.Ordinal))
                sb.Append(prop.Name).Append(':').Append(prop.ClrType.FullName)
                  .Append(prop.IsNullable ? "?" : string.Empty).Append(';');
            foreach (var index in entity.GetIndexes()
                         .OrderBy(i => string.Join(",", i.Properties.Select(p => p.Name)), StringComparer.Ordinal))
                sb.Append("ix(").Append(string.Join(",", index.Properties.Select(p => p.Name)))
                  .Append(index.IsUnique ? ",unique" : string.Empty).Append(");");
            sb.Append('}');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string SignaturePath(string dbPath) => dbPath + ".schema";

    /// <summary>Adds columns that newer releases need to an existing cache file.
    /// Returns true when something was added.</summary>
    private static bool AddMissingColumns(string dbPath)
    {
        using var connection = new SqliteConnection($"Data Source={dbPath}");
            connection.Open();

            bool TableExists(string table)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n";
                cmd.Parameters.AddWithValue("$n", table);
                return cmd.ExecuteScalar() != null;
            }

            bool ColumnExists(string table, string column)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = $"PRAGMA table_info({table})";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                        return true;
                return false;
            }

            bool IndexExists(string index)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='index' AND name=$n";
                cmd.Parameters.AddWithValue("$n", index);
                return cmd.ExecuteScalar() != null;
            }

            var added = false;
            void AddColumn(string table, string column, string ddl)
            {
                if (!TableExists(table) || ColumnExists(table, column)) return;
                using var alter = connection.CreateCommand();
                alter.CommandText = ddl;
                alter.ExecuteNonQuery();
                added = true;
            }

            AddColumn("PendingSubmissions", "LateJustification",
                "ALTER TABLE PendingSubmissions ADD COLUMN LateJustification TEXT NULL");
            AddColumn("PendingSubmissions", "ClientEventId",
                "ALTER TABLE PendingSubmissions ADD COLUMN ClientEventId TEXT NULL");
            AddColumn("PendingSubmissions", "ProcessingUntilUtc",
                "ALTER TABLE PendingSubmissions ADD COLUMN ProcessingUntilUtc TEXT NULL");
            AddColumn("PendingSubmissions", "ErganiProtocol",
                "ALTER TABLE PendingSubmissions ADD COLUMN ErganiProtocol TEXT NULL");
            AddColumn("PendingSubmissions", "ErganiSubmissionId",
                "ALTER TABLE PendingSubmissions ADD COLUMN ErganiSubmissionId TEXT NULL");
            AddColumn("PendingSubmissions", "ErganiResponseRawJson",
                "ALTER TABLE PendingSubmissions ADD COLUMN ErganiResponseRawJson TEXT NULL");
            AddColumn("PendingSubmissions", "ReviewRequired",
                "ALTER TABLE PendingSubmissions ADD COLUMN ReviewRequired INTEGER NOT NULL DEFAULT 0");
            AddColumn("PendingSubmissions", "ReviewReason",
                "ALTER TABLE PendingSubmissions ADD COLUMN ReviewReason TEXT NULL");
            AddColumn("FailedSubmissions", "ReviewRequired",
                "ALTER TABLE FailedSubmissions ADD COLUMN ReviewRequired INTEGER NOT NULL DEFAULT 0");
            AddColumn("FailedSubmissions", "ReviewReason",
                "ALTER TABLE FailedSubmissions ADD COLUMN ReviewReason TEXT NULL");
            if (TableExists("PendingSubmissions") && !IndexExists("IX_PendingSubmissions_ClientEventId"))
            {
                using var eventIndex = connection.CreateCommand();
                eventIndex.CommandText = "CREATE UNIQUE INDEX IX_PendingSubmissions_ClientEventId ON PendingSubmissions (ClientEventId)";
                eventIndex.ExecuteNonQuery();
                added = true; // Preserve queued rows when the model signature changes for this index.
            }
            // Durable generic outbox for offline CRUD. Create the tables in-place so
            // upgrading an existing cache never rebuilds it or drops queued attendance scans.
            if (!TableExists("LocalSyncChanges"))
            {
                using var createChanges = connection.CreateCommand();
                createChanges.CommandText = """
                    CREATE TABLE LocalSyncChanges (
                        Id INTEGER NOT NULL CONSTRAINT PK_LocalSyncChanges PRIMARY KEY AUTOINCREMENT,
                        ChangeId TEXT NOT NULL,
                        EntityType TEXT NOT NULL,
                        Operation TEXT NOT NULL,
                        EntityKey TEXT NOT NULL,
                        CompanyId INTEGER NOT NULL,
                        DeviceId TEXT NOT NULL,
                        PayloadVersion INTEGER NOT NULL DEFAULT 1,
                        PayloadJson TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        LastAttemptAtUtc TEXT NULL,
                        LeaseUntilUtc TEXT NULL,
                        Status TEXT NOT NULL DEFAULT 'Pending',
                        AttemptCount INTEGER NOT NULL DEFAULT 0,
                        LastError TEXT NULL,
                        BaseServerVersion TEXT NULL,
                        AppliedAtUtc TEXT NULL,
                        ServerResultJson TEXT NULL
                    );
                    CREATE UNIQUE INDEX IX_LocalSyncChanges_ChangeId ON LocalSyncChanges (ChangeId);
                    CREATE INDEX IX_LocalSyncChanges_Status_CreatedAtUtc ON LocalSyncChanges (Status, CreatedAtUtc);
                    CREATE INDEX IX_LocalSyncChanges_CompanyId_EntityType_EntityKey ON LocalSyncChanges (CompanyId, EntityType, EntityKey);
                    """;
                createChanges.ExecuteNonQuery();
                added = true;
            }

            if (!TableExists("LocalSyncCheckpoints"))
            {
                using var createCheckpoints = connection.CreateCommand();
                createCheckpoints.CommandText = """
                    CREATE TABLE LocalSyncCheckpoints (
                        Key TEXT NOT NULL CONSTRAINT PK_LocalSyncCheckpoints PRIMARY KEY,
                        CompanyId INTEGER NOT NULL,
                        DeviceId TEXT NOT NULL,
                        LastPullAtUtc TEXT NULL,
                        LastPushAtUtc TEXT NULL,
                        LastSuccessfulSyncAtUtc TEXT NULL,
                        LastError TEXT NULL
                    );
                    CREATE INDEX IX_LocalSyncCheckpoints_CompanyId_DeviceId ON LocalSyncCheckpoints (CompanyId, DeviceId);
                    """;
                createCheckpoints.ExecuteNonQuery();
                added = true;
            }

            // The cached company settings are re-filled from the main database on every sync, so an
            // in-place column is enough (and queued scans are never lost to a rebuild).
            AddColumn("CachedCompanySettings", "AlertEvents",
                "ALTER TABLE CachedCompanySettings ADD COLUMN AlertEvents INTEGER NOT NULL DEFAULT 1");
            AddColumn("CachedCompanySettings", "ClockInAlertMinutes",
                "ALTER TABLE CachedCompanySettings ADD COLUMN ClockInAlertMinutes INTEGER NOT NULL DEFAULT 10");
            AddColumn("CachedCompanySettings", "EarlyClockInWarningMinutes",
                "ALTER TABLE CachedCompanySettings ADD COLUMN EarlyClockInWarningMinutes INTEGER NOT NULL DEFAULT 0");
            AddColumn("CachedCompanySettings", "EarlyClockOutWarningMinutes",
                "ALTER TABLE CachedCompanySettings ADD COLUMN EarlyClockOutWarningMinutes INTEGER NOT NULL DEFAULT 0");
            AddColumn("CachedCompanySettings", "CompanyName",
                "ALTER TABLE CachedCompanySettings ADD COLUMN CompanyName TEXT NOT NULL DEFAULT ''");
            AddColumn("CachedCompanySettings", "ShortClockInOutAlertEnabled",
                "ALTER TABLE CachedCompanySettings ADD COLUMN ShortClockInOutAlertEnabled INTEGER NOT NULL DEFAULT 0");
            AddColumn("CachedCompanySettings", "ShortClockInOutAlertMinutes",
                "ALTER TABLE CachedCompanySettings ADD COLUMN ShortClockInOutAlertMinutes INTEGER NOT NULL DEFAULT 10");
            AddColumn("CachedCompanySettings", "RepeatedClockInAlertEnabled",
                "ALTER TABLE CachedCompanySettings ADD COLUMN RepeatedClockInAlertEnabled INTEGER NOT NULL DEFAULT 0");
            AddColumn("CachedCompanySettings", "RepeatedClockInAlertMinutes",
                "ALTER TABLE CachedCompanySettings ADD COLUMN RepeatedClockInAlertMinutes INTEGER NOT NULL DEFAULT 10");
            AddColumn("CachedCompanySettings", "OfficialHolidayDatesJson",
                "ALTER TABLE CachedCompanySettings ADD COLUMN OfficialHolidayDatesJson TEXT NOT NULL DEFAULT '[]'");
        return added;
        }
    }

    private static void EnsureSchemaCurrent(string dbPath)
    {
        if (_schemaChecked) return;

        lock (Gate)
        {
            if (_schemaChecked) return;

            var signature = ComputeModelSignature();
            var sigPath = SignaturePath(dbPath);
            var stored = File.Exists(sigPath) ? File.ReadAllText(sigPath).Trim() : null;

            // Apply every known additive upgrade before recording the new signature.
            // If any ALTER/CREATE statement fails, let the exception reach the caller:
            // never turn a failed upgrade into an automatic database rebuild.
            var addedColumns = File.Exists(dbPath) && AddMissingColumns(dbPath);

            // A changed model with no recognized additive upgrade is not safe to guess at.
            // Preserve the database and require an explicit, reviewed recovery/upgrade path.
            if (stored != null && stored != signature && !addedColumns)
            {
                throw new InvalidOperationException(
                    "The local offline cache schema differs from the application model, " +
                    "and no safe automatic upgrade was identified. The cache was preserved. " +
                    "Do not delete it while unsynchronized attendance scans may exist.");
            }

            // A cache from before signatures existed is upgraded using the known additive
            // patches above. The signature is written only after all patches have succeeded.
            File.WriteAllText(sigPath, signature);
            _schemaChecked = true;
        }
    }

    // ── Maintenance (also used by the Administration screen) ──────────────────

    /// <summary>
    /// Deletes the local cache database. With <paramref name="backup"/> the old file is first copied
    /// to a timestamped .bak (the 3 newest are kept) because it may hold scans that were not
    /// synced yet. It is recreated empty on the next <see cref="Create"/>.
    /// </summary>
    public static string? DeleteLocalCache(bool backup)
    {
        lock (Gate)
        {
            var dbPath = AppPaths.GetLocalCacheDbPath();
            var bak = RebuildCore(dbPath, backup);
            _schemaChecked = false; // next Create() recreates the file and writes the signature
            return bak;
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

        // Release the SQLite file handles held by the connection pool
        SqliteConnection.ClearAllPools();

        if (backup && File.Exists(dbPath))
        {
            bakPath = $"{dbPath}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(dbPath, bakPath, overwrite: true);

            var dir  = Path.GetDirectoryName(dbPath)!;
            var name = Path.GetFileName(dbPath);
            foreach (var old in Directory.GetFiles(dir, name + ".*.bak")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(3))
            {
                try { File.Delete(old); } catch { /* best effort */ }
            }
        }

        foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm", dbPath + "-journal", SignaturePath(dbPath) })
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }

        return bakPath;
    }
}

/// <summary>
/// Used by `dotnet ef migrations add` design-time tooling only.
/// </summary>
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
