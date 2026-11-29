using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ErganiManager.LocalCache;

public static class LocalCacheDbContextFactory
{
    private static readonly object Gate = new();
    private static bool _schemaChecked;
    private const int CurrentSchemaVersion = 1;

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
        try
        {
            EnsureSchemaCurrent(dbPath);

            var context = new LocalCacheDbContext(BuildOptions(dbPath));
            context.Database.EnsureCreated();
            return context;
        }
        catch (LocalCacheUpgradeException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LocalCacheUpgradeException(
                "The local offline cache could not be opened safely. The existing cache has been preserved.", ex);
        }
    }

    private static DbContextOptions<LocalCacheDbContext> BuildOptions(string dbPath) =>
        new DbContextOptionsBuilder<LocalCacheDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

    // ── Versioned SQLite schema upgrades ──────────────────────────────────────

    private static void EnsureSchemaCurrent(string dbPath)
    {
        if (_schemaChecked) return;

        lock (Gate)
        {
            if (_schemaChecked) return;

            try
            {
                using var connection = new SqliteConnection($"Data Source={dbPath}");
                connection.Open();

                using var transaction = connection.BeginTransaction();
                var version = ReadUserVersion(connection, transaction);

                if (version > CurrentSchemaVersion)
                {
                    throw new LocalCacheUpgradeException(
                        $"The local cache was created by a newer application version (schema {version}; " +
                        $"this application supports up to {CurrentSchemaVersion}). Update the application before opening this cache.");
                }

                // Each numbered patch is applied once. The version is written only after
                // every statement in that patch succeeds, in the same transaction.
                if (version < 1)
                {
                    ApplyVersion1(connection, transaction);
                    SetUserVersion(connection, transaction, 1);
                }

                transaction.Commit();
                _schemaChecked = true;
            }
            catch (LocalCacheUpgradeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new LocalCacheUpgradeException(
                    "The local offline cache could not be upgraded. Its contents have been preserved; no partial schema upgrade was committed.",
                    ex);
            }
        }
    }

    private static int ReadUserVersion(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = CreateCommand(connection, transaction, "PRAGMA user_version");
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void SetUserVersion(
        SqliteConnection connection, SqliteTransaction transaction, int version)
    {
        using var command = CreateCommand(connection, transaction, $"PRAGMA user_version = {version}");
        command.ExecuteNonQuery();
    }

    private static SqliteCommand CreateCommand(
        SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    /// <summary>
    /// Version 1 collects the known additive upgrades previously applied by the
    /// signature-based updater. Keep this method idempotent for databases that
    /// were created by older releases before PRAGMA user_version was introduced.
    /// </summary>
    private static void ApplyVersion1(
        SqliteConnection connection, SqliteTransaction transaction)
    {
        bool TableExists(string table)
        {
            using var command = CreateCommand(connection, transaction,
                "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n");
            command.Parameters.AddWithValue("$n", table);
            return command.ExecuteScalar() != null;
        }

        bool ColumnExists(string table, string column)
        {
            using var command = CreateCommand(connection, transaction, $"PRAGMA table_info({table})");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        bool IndexExists(string index)
        {
            using var command = CreateCommand(connection, transaction,
                "SELECT 1 FROM sqlite_master WHERE type='index' AND name=$n");
            command.Parameters.AddWithValue("$n", index);
            return command.ExecuteScalar() != null;
        }

        void AddColumn(string table, string column, string ddl)
        {
            if (!TableExists(table) || ColumnExists(table, column)) return;
            using var command = CreateCommand(connection, transaction, ddl);
            command.ExecuteNonQuery();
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
            using var command = CreateCommand(connection, transaction,
                "CREATE UNIQUE INDEX IX_PendingSubmissions_ClientEventId ON PendingSubmissions (ClientEventId)");
            command.ExecuteNonQuery();
        }

        if (!TableExists("LocalSyncChanges"))
        {
            using var command = CreateCommand(connection, transaction, """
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
                """);
            command.ExecuteNonQuery();
        }

        if (!TableExists("LocalSyncCheckpoints"))
        {
            using var command = CreateCommand(connection, transaction, """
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
                """);
            command.ExecuteNonQuery();
        }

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
            bakPath = $"{dbPath}.{DateTime.Now:yyyyMMdd-HHmmssfff}.bak";
            // Use SQLite's backup API so the .bak includes a consistent snapshot
            // even when the source database is using WAL mode.
            using var source = new SqliteConnection($"Data Source={dbPath}");
            using var destination = new SqliteConnection($"Data Source={bakPath}");
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);

            var dir  = Path.GetDirectoryName(dbPath)!;
            var name = Path.GetFileName(dbPath);
            foreach (var old in Directory.GetFiles(dir, name + ".*.bak")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(3))
            {
                try { File.Delete(old); } catch { /* best effort */ }
            }
        }

        // Do not report a successful rebuild if any live database file remains.
        // The backup has already been completed, so a deletion failure is safe to report
        // and the user can retry without losing the original snapshot.
        foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm", dbPath + "-journal", dbPath + ".schema" })
        {
            if (File.Exists(f))
                File.Delete(f);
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
