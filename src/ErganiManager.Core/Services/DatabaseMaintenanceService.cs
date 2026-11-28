using ErganiManager.Core.Interfaces;
using ErganiManager.Data;
using ErganiManager.LocalCache;
using Microsoft.EntityFrameworkCore;

namespace ErganiManager.Core.Services;

public class DatabaseMaintenanceService : IDatabaseMaintenanceService
{
    private readonly IConnectionStateService _connection;

    public DatabaseMaintenanceService(IConnectionStateService connection) => _connection = connection;

    private DbConfig Config => _connection.LoadConfig()
        ?? throw new InvalidOperationException(ErganiManager.Data.UiText.T("Database is not configured."));

    public string DescribeDatabase()
    {
        var c = _connection.LoadConfig();
        if (c == null) return "Not configured";
        return "SQL Server";
    }

    public string SuggestBackupFileName()
    {
        return $"erganimanager-{DateTime.Now:yyyyMMdd-HHmm}.bak";
    }

    public async Task<string> BackupAsync(string destinationPath)
    {
        _ = Config; // Ensure the SQL Server configuration is present.
        await using var db = new AppDbContext(_connection.GetDbOptions());
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();

        // SQL Server backup paths are interpreted on the SQL Server machine.
        // Do not use WITH INIT: that could overwrite a previously good backup.
        var dbName = conn.Database.Replace("]", "]]");
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandTimeout = 600;
            cmd.CommandText = $"BACKUP DATABASE [{dbName}] TO DISK = @path";
            var p = cmd.CreateParameter();
            p.ParameterName = "@path";
            p.Value = destinationPath;
            cmd.Parameters.Add(p);
            await cmd.ExecuteNonQueryAsync();
        }

        using (var verify = conn.CreateCommand())
        {
            verify.CommandTimeout = 600;
            verify.CommandText = "RESTORE VERIFYONLY FROM DISK = @path";
            var p = verify.CreateParameter();
            p.ParameterName = "@path";
            p.Value = destinationPath;
            verify.Parameters.Add(p);
            await verify.ExecuteNonQueryAsync();
        }

        return $"SQL Server backup verification succeeded. Backup is on the SQL Server machine: {destinationPath}";
    }

    public async Task DeleteDatabaseAsync()
    {
        _ = Config; // Ensure the SQL Server configuration is present.
        await using (var db = new AppDbContext(_connection.GetDbOptions()))
        {
            await db.Database.EnsureDeletedAsync();
        }


        // The cache was built from the deleted database
        LocalCacheDbContextFactory.DeleteLocalCache(backup: true);
    }

    public LocalCacheStatus GetLocalCacheStatus()
    {
        var (pending, failed) = LocalCacheDbContextFactory.GetUnsyncedCounts();
        return new LocalCacheStatus(pending, failed);
    }

    public string? DeleteLocalCache() => LocalCacheDbContextFactory.DeleteLocalCache(backup: true);
}
