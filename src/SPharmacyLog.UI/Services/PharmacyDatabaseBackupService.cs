using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using SPharmacyLog.Data;

namespace SPharmacyLog.UI.Services;

/// <summary>Provider-aware manual backup and in-process daily/weekly backup scheduler.
/// The scheduler checks on startup and while PharmaPoint is running.</summary>
public sealed class PharmacyDatabaseBackupService : IDisposable
{
    private sealed class Settings
    {
        public bool Enabled { get; set; }
        public string Folder { get; set; } = DefaultFolder;
        public string Frequency { get; set; } = "Daily";
        public DayOfWeek WeeklyDay { get; set; } = DayOfWeek.Sunday;
        public string Time { get; set; } = "03:00";
        public DateTime? LastRunScheduledDate { get; set; }
        public DateTime? LastSuccess { get; set; }
        public string LastStatus { get; set; } = "Automatic backups are disabled.";
    }

    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPharmacyLog");
    private static readonly string SettingsPath = Path.Combine(Root, "database-backup-settings.json");
    private static string DefaultFolder => Path.Combine(Root, "Backups");
    private readonly object sync = new();
    private readonly SemaphoreSlim backupGate = new(1, 1);
    private Settings settings;
    private Timer? timer;
    public event EventHandler? StatusChanged;

    public PharmacyDatabaseBackupService()
    {
        settings = Load();
        StartScheduler();
    }

    public string Folder { get { lock (sync) return settings.Folder; } }
    public bool Enabled { get { lock (sync) return settings.Enabled; } }
    public string Frequency { get { lock (sync) return settings.Frequency; } }
    public DayOfWeek WeeklyDay { get { lock (sync) return settings.WeeklyDay; } }
    public string ScheduledTime { get { lock (sync) return settings.Time; } }
    public DateTime? LastSuccess { get { lock (sync) return settings.LastSuccess; } }
    public string Status { get { lock (sync) return settings.LastStatus; } }

    public void SaveSettings(bool enabled, string folder, string frequency, DayOfWeek day, string time)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Select a backup destination folder.");
        if (!TimeOnly.TryParse(time, out _)) throw new ArgumentException("Enter a valid backup time (HH:mm).");
        if (frequency is not ("Daily" or "Weekly")) throw new ArgumentException("Choose Daily or Weekly.");
        lock (sync)
        {
            settings.Enabled = enabled;
            settings.Folder = Path.GetFullPath(folder.Trim());
            settings.Frequency = frequency;
            settings.WeeklyDay = day;
            settings.Time = time;
            settings.LastStatus = enabled ? "Automatic backup enabled. It runs while PharmaPoint is running and checks for a missed run on startup." : "Automatic backups are disabled.";
            SaveLocked();
        }
        StatusChanged?.Invoke(this, EventArgs.Empty);
        _ = CheckScheduleAsync();
    }

    public async Task<string> BackupNowAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Select a backup folder.");
        await backupGate.WaitAsync();
        try
        {
            Directory.CreateDirectory(folder);
            var cfg = PharmacyDb.LoadConfig() ?? throw new InvalidOperationException("Database is not configured.");
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var suffix = cfg.DatabaseProvider switch { DatabaseProvider.Sqlite => ".db", DatabaseProvider.SqlServer => ".bak", DatabaseProvider.MariaDb => ".sql", _ => ".backup" };
            var file = Path.Combine(folder, $"PharmaPoint-Backup-{stamp}{suffix}");
            await BackupProviderAsync(cfg, file);
            lock (sync) { settings.LastSuccess = DateTime.Now; settings.LastStatus = "Backup completed: " + file; SaveLocked(); }
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return file;
        }
        finally { backupGate.Release(); }
    }

    private static async Task BackupProviderAsync(DbConfig config, string destination)
    {
        switch (config.DatabaseProvider)
        {
            case DatabaseProvider.Sqlite:
                if (string.IsNullOrWhiteSpace(config.SqlitePath) || !File.Exists(config.SqlitePath))
                    throw new FileNotFoundException("SQLite database file was not found.");
                await using (var source = new SqliteConnection($"Data Source={config.SqlitePath}"))
                {
                    await source.OpenAsync();
                    await using var target = new SqliteConnection($"Data Source={destination}");
                    await target.OpenAsync();
                    source.BackupDatabase(target);
                }
                break;
            case DatabaseProvider.SqlServer:
                var cs = new SqlConnectionStringBuilder(config.ConnectionString);
                if (string.IsNullOrWhiteSpace(cs.InitialCatalog)) throw new InvalidOperationException("SQL Server database name is missing.");
                var serverPath = destination.Replace("'", "''");
                await using (var conn = new SqlConnection(config.ConnectionString))
                {
                    await conn.OpenAsync();
                    var command = conn.CreateCommand();
                    command.CommandText = $"BACKUP DATABASE [{cs.InitialCatalog.Replace("]", "]]")} ] TO DISK = N'{serverPath}' WITH COPY_ONLY, INIT, CHECKSUM;";
                    command.CommandText = command.CommandText.Replace("]] ]", "]]");
                    await command.ExecuteNonQueryAsync();
                }
                break;
            case DatabaseProvider.MariaDb:
                var my = new MySqlConnectionStringBuilder(config.ConnectionString);
                var executable = FindDumpExecutable();
                if (executable is null) throw new InvalidOperationException("MariaDB backup requires mysqldump.exe (or mariadb-dump.exe) installed and available in PATH.");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                start.ArgumentList.Add("--host"); start.ArgumentList.Add(my.Server);
                start.ArgumentList.Add("--port"); start.ArgumentList.Add(my.Port.ToString());
                start.ArgumentList.Add("--user"); start.ArgumentList.Add(my.UserID);
                start.ArgumentList.Add("--password=" + my.Password);
                start.ArgumentList.Add("--single-transaction"); start.ArgumentList.Add("--routines"); start.ArgumentList.Add("--events");
                start.ArgumentList.Add(my.Database);
                using (var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start mysqldump."))
                {
                    await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await process.StandardOutput.BaseStream.CopyToAsync(output);
                    var error = await process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync();
                    if (process.ExitCode != 0) throw new InvalidOperationException("MariaDB dump failed: " + error);
                }
                break;
            default: throw new NotSupportedException("Unsupported database provider.");
        }
        if (!File.Exists(destination) || new FileInfo(destination).Length == 0)
            throw new InvalidOperationException("The backup file was not created or is empty.");
    }

    private static string? FindDumpExecutable()
    {
        foreach (var name in new[] { "mysqldump.exe", "mariadb-dump.exe", "mysqldump", "mariadb-dump" })
        {
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            foreach (var dir in dirs)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private void StartScheduler()
    {
        timer = new Timer(_ => _ = CheckScheduleAsync(), null, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    private async Task CheckScheduleAsync()
    {
        Settings snapshot;
        lock (sync) snapshot = CopySettings(settings);
        if (!snapshot.Enabled || !TimeOnly.TryParse(snapshot.Time, out var time)) return;
        var now = DateTime.Now;
        var todayRun = now.Date.Add(time.ToTimeSpan());
        var scheduledDate = snapshot.Frequency == "Daily" ? now.Date : MostRecentWeeklyRunDate(now.Date, snapshot.WeeklyDay);
        var dueAt = scheduledDate.Add(time.ToTimeSpan());
        if (now < dueAt) return;
        if (snapshot.LastRunScheduledDate == scheduledDate) return;
        if (!await backupGate.WaitAsync(0)) return;
        try
        {
            // Record the occurrence before executing so repeated checks cannot duplicate a run.
            lock (sync) { settings.LastRunScheduledDate = scheduledDate; SaveLocked(); }
            var output = await BackupNowAsync(snapshot.Folder);
            lock (sync) { settings.LastStatus = "Automatic backup succeeded: " + output; SaveLocked(); }
        }
        catch (Exception ex)
        {
            lock (sync) { settings.LastStatus = "Automatic backup failed: " + ex.Message; SaveLocked(); }
        }
        finally { backupGate.Release(); StatusChanged?.Invoke(this, EventArgs.Empty); }
    }

    private static DateTime MostRecentWeeklyRunDate(DateTime date, DayOfWeek target)
    {
        var offset = (7 + (int)date.DayOfWeek - (int)target) % 7;
        return date.AddDays(-offset);
    }

    private static Settings CopySettings(Settings value) => new()
    {
        Enabled = value.Enabled, Folder = value.Folder, Frequency = value.Frequency, WeeklyDay = value.WeeklyDay,
        Time = value.Time, LastRunScheduledDate = value.LastRunScheduledDate, LastSuccess = value.LastSuccess, LastStatus = value.LastStatus
    };

    private static Settings Load()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new Settings() : new Settings(); }
        catch { return new Settings(); }
    }
    private void SaveLocked()
    {
        Directory.CreateDirectory(Root);
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, SettingsPath, true);
    }
    public void Dispose() { timer?.Dispose(); backupGate.Dispose(); }
}
