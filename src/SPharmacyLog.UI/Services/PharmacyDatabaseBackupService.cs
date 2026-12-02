using System.Diagnostics;
using System.Text.Json;
using System.Reflection;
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
        public int BackupsToKeep { get; set; } = 10;
        public DateTime? LastRunScheduledDate { get; set; }
        public DateTime? LastSuccess { get; set; }
        public string LastStatus { get; set; } = "Automatic backups are disabled.";
    }

    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPharmacyLog");
    private static readonly string SettingsPath = Path.Combine(Root, "database-backup-settings.json");
    private const string ScheduledTaskName = "PharmaPointDatabaseBackup";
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
    public int BackupsToKeep { get { lock (sync) return settings.BackupsToKeep; } }
    public DateTime? LastSuccess { get { lock (sync) return settings.LastSuccess; } }
    public string Status { get { lock (sync) return settings.LastStatus; } }

    public void SaveDestinationFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Select a backup destination folder.");
        lock (sync) { settings.Folder = Path.GetFullPath(folder.Trim()); SaveLocked(); }
    }

    public void SaveSettings(bool enabled, string folder, string frequency, DayOfWeek day, string time, int backupsToKeep)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Select a backup destination folder.");
        if (!TimeOnly.TryParse(time, out var parsedTime)) throw new ArgumentException("Enter a valid backup time (HH:mm).");
        if (frequency is not ("Daily" or "Weekly")) throw new ArgumentException("Choose Daily or Weekly.");
        if (backupsToKeep is < 1 or > 100) throw new ArgumentException("Choose a backup retention count between 1 and 100.");
        lock (sync)
        {
            settings.Enabled = enabled;
            settings.Folder = Path.GetFullPath(folder.Trim());
            settings.Frequency = frequency;
            settings.WeeklyDay = day;
            settings.Time = parsedTime.ToString("HH:mm");
            settings.BackupsToKeep = backupsToKeep;
            settings.LastStatus = enabled ? "Automatic backup enabled. It runs while PharmaPoint is running and checks for a missed run on startup." : "Automatic backups are disabled.";
            SaveLocked();
        }
        StatusChanged?.Invoke(this, EventArgs.Empty);
        ConfigureWindowsTask(enabled, frequency, day, parsedTime.ToString("HH:mm"));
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
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var suffix = cfg.DatabaseProvider switch { DatabaseProvider.Sqlite => ".db", DatabaseProvider.SqlServer => ".bak", DatabaseProvider.MariaDb => ".sql", _ => ".backup" };
            var file = Path.Combine(folder, $"PharmaPoint-Backup-{stamp}{suffix}");
            await BackupProviderAsync(cfg, file);
            int keepCount;
            lock (sync) keepCount = settings.BackupsToKeep;
            CleanupOldBackups(folder, keepCount);
            lock (sync) { settings.LastSuccess = DateTime.Now; settings.LastStatus = "Backup completed: " + file; SaveLocked(); }
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return file;
        }
        finally { backupGate.Release(); }
    }

    private static async Task BackupProviderAsync(DbConfig config, string destination)
    {
        var serverSideBackup = config.DatabaseProvider == DatabaseProvider.SqlServer;
        switch (config.DatabaseProvider)
        {
            case DatabaseProvider.Sqlite:
                if (string.IsNullOrWhiteSpace(config.SqlitePath) || !File.Exists(config.SqlitePath))
                    throw new FileNotFoundException("SQLite database file was not found.");
                await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = config.SqlitePath }.ToString()))
                {
                    await source.OpenAsync();
                    await using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination }.ToString());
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
                    command.CommandText = $"BACKUP DATABASE [{cs.InitialCatalog.Replace("]", "]]")}] TO DISK = N'{serverPath}' WITH COPY_ONLY, INIT, CHECKSUM; RESTORE VERIFYONLY FROM DISK = N'{serverPath}' WITH CHECKSUM;";
                    await command.ExecuteNonQueryAsync();
                }
                break;
            case DatabaseProvider.MariaDb:
                var my = new MySqlConnectionStringBuilder(config.ConnectionString ?? string.Empty);
                var executable = FindDumpExecutable();
                if (executable is null) throw new InvalidOperationException("MariaDB backup requires mysqldump.exe (or mariadb-dump.exe) installed and available in PATH.");
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                start.ArgumentList.Add("--host"); start.ArgumentList.Add(my.Server);
                start.ArgumentList.Add("--port"); start.ArgumentList.Add(my.Port.ToString());
                start.ArgumentList.Add("--user"); start.ArgumentList.Add(my.UserID);
                start.Environment["MYSQL_PWD"] = my.Password;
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
        if (!serverSideBackup && (!File.Exists(destination) || new FileInfo(destination).Length == 0))
            throw new InvalidOperationException("The backup file was not created or is empty.");
    }

    private static void CleanupOldBackups(string folder, int backupsToKeep)
    {
        if (backupsToKeep < 1) return;
        // Only manage files created by PharmaPoint; leave unrelated files untouched.
        var backups = new DirectoryInfo(folder)
            .EnumerateFiles("PharmaPoint-Backup-*", SearchOption.TopDirectoryOnly)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var oldBackup in backups.Skip(backupsToKeep))
        {
            try { oldBackup.Delete(); }
            catch (Exception ex)
            {
                throw new IOException($"The new backup was created, but the older backup '{oldBackup.Name}' could not be deleted: {ex.Message}", ex);
            }
        }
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

    private static void ConfigureWindowsTask(bool enabled, string frequency, DayOfWeek day, string time)
    {
        if (!OperatingSystem.IsWindows()) return;
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable)) throw new InvalidOperationException("Could not determine PharmaPoint executable path for Task Scheduler.");
        var entryAssembly = Assembly.GetEntryAssembly()?.Location;
        var isDotnetHost = Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        var taskCommand = isDotnetHost && !string.IsNullOrWhiteSpace(entryAssembly)
            ? $"\"{executable}\" \"{entryAssembly}\" --scheduled-db-backup"
            : $"\"{executable}\" --scheduled-db-backup";
        var startInfo = new ProcessStartInfo("schtasks.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (!enabled)
        {
            startInfo.ArgumentList.Add("/Delete");
            startInfo.ArgumentList.Add("/TN");
            startInfo.ArgumentList.Add(ScheduledTaskName);
            startInfo.ArgumentList.Add("/F");
        }
        else
        {
            startInfo.ArgumentList.Add("/Create");
            startInfo.ArgumentList.Add("/F");
            startInfo.ArgumentList.Add("/TN");
            startInfo.ArgumentList.Add(ScheduledTaskName);
            startInfo.ArgumentList.Add("/SC");
            startInfo.ArgumentList.Add(frequency == "Weekly" ? "WEEKLY" : "DAILY");
            if (frequency == "Weekly") { startInfo.ArgumentList.Add("/D"); startInfo.ArgumentList.Add(day.ToString().Substring(0, 3).ToUpperInvariant()); }
            startInfo.ArgumentList.Add("/ST");
            startInfo.ArgumentList.Add(time);
            startInfo.ArgumentList.Add("/RU");
            startInfo.ArgumentList.Add(Environment.UserDomainName + "\\" + Environment.UserName);
            startInfo.ArgumentList.Add("/IT");
            startInfo.ArgumentList.Add("/TR");
            startInfo.ArgumentList.Add($"\"{executable}\" --scheduled-db-backup");

        }
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start Windows Task Scheduler command.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 && enabled)
            throw new InvalidOperationException("Could not register the automatic backup task: " + (string.IsNullOrWhiteSpace(error) ? output : error));
    }

    public static async Task<int> RunScheduledBackupCommandAsync()
    {
        var config = PharmacyDb.LoadConfig();
        if (config is null) return 2;
        Settings loaded;
        try { loaded = Load(); }
        catch { return 3; }
        if (!loaded.Enabled || string.IsNullOrWhiteSpace(loaded.Folder)) return 0;
        try
        {
            Directory.CreateDirectory(loaded.Folder);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var suffix = config.DatabaseProvider switch { DatabaseProvider.Sqlite => ".db", DatabaseProvider.SqlServer => ".bak", DatabaseProvider.MariaDb => ".sql", _ => ".backup" };
            var destination = Path.Combine(loaded.Folder, $"PharmaPoint-Backup-{stamp}{suffix}");
            await BackupProviderAsync(config, destination);
            CleanupOldBackups(loaded.Folder, loaded.BackupsToKeep);
            loaded.LastSuccess = DateTime.Now;
            loaded.LastStatus = "Scheduled backup succeeded: " + destination;
            loaded.LastRunScheduledDate = DateTime.Now.Date;
            Directory.CreateDirectory(Root);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(loaded, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception ex)
        {
            loaded.LastStatus = "Scheduled backup failed: " + ex.Message;
            Directory.CreateDirectory(Root);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(loaded, new JsonSerializerOptions { WriteIndented = true }));
            return 1;
        }
    }

    private void StartScheduler()
    {
        timer = new Timer(_ => _ = CheckScheduleAsync(), null, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    private async Task CheckScheduleAsync()
    {
        // Refresh from disk to observe scheduled-task runs performed by another process.
        var persisted = Load();
        Settings snapshot;
        lock (sync)
        {
            settings = persisted;
            snapshot = CopySettings(settings);
        }
        if (!snapshot.Enabled || !TimeOnly.TryParse(snapshot.Time, out var time)) return;
        var now = DateTime.Now;
        var scheduledDate = snapshot.Frequency == "Daily" ? now.Date : MostRecentWeeklyRunDate(now.Date, snapshot.WeeklyDay);
        var dueAt = scheduledDate.Add(time.ToTimeSpan());
        if (now < dueAt) return;
        if (snapshot.LastRunScheduledDate == scheduledDate) return;
        // Record the occurrence before executing so repeated checks cannot duplicate a run.
        lock (sync)
        {
            if (settings.LastRunScheduledDate == scheduledDate) return;
            settings.LastRunScheduledDate = scheduledDate;
            SaveLocked();
        }
        try
        {
            var output = await BackupNowAsync(snapshot.Folder);
            lock (sync) { settings.LastStatus = "Automatic backup succeeded: " + output; SaveLocked(); }
        }
        catch (Exception ex)
        {
            lock (sync) { settings.LastStatus = "Automatic backup failed: " + ex.Message; SaveLocked(); }
        }
        finally { StatusChanged?.Invoke(this, EventArgs.Empty); }
    }

    private static DateTime MostRecentWeeklyRunDate(DateTime date, DayOfWeek target)
    {
        var offset = (7 + (int)date.DayOfWeek - (int)target) % 7;
        return date.AddDays(-offset);
    }

    private static Settings CopySettings(Settings value) => new()
    {
        Enabled = value.Enabled, Folder = value.Folder, Frequency = value.Frequency, WeeklyDay = value.WeeklyDay,
        Time = value.Time, BackupsToKeep = value.BackupsToKeep,
        LastRunScheduledDate = value.LastRunScheduledDate, LastSuccess = value.LastSuccess, LastStatus = value.LastStatus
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
