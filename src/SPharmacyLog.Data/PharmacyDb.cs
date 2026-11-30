using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace SPharmacyLog.Data;

/// <summary>Central database configuration used by every application DbContext.</summary>
public static class PharmacyDb
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object OptionsLock = new();
    private static volatile DbContextOptions<PharmacyDbContext>? _options;
    private static readonly string AppFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPharmacyLog");

    public static string ConfigurationPath => Path.Combine(AppFolder, "connection.json");
    public static string DefaultSqlitePath => Path.Combine(AppFolder, "pharmacy.db");

    public static DbConfig? LoadConfig()
    {
        if (!File.Exists(ConfigurationPath)) return null;
        try { return JsonSerializer.Deserialize<DbConfig>(File.ReadAllText(ConfigurationPath), JsonOptions); }
        catch { return null; }
    }

    public static void SaveConfig(DbConfig config)
    {
        Directory.CreateDirectory(AppFolder);
        var temp = ConfigurationPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, JsonOptions));
        File.Move(temp, ConfigurationPath, overwrite: true);
        lock (OptionsLock) _options = null;
    }

    public static DbContextOptions<PharmacyDbContext> Options()
    {
        if (_options is not null) return _options;
        lock (OptionsLock)
        {
            return _options ??= CreateOptions(LoadConfig() ?? throw new InvalidOperationException(
                "The database has not been configured. Complete database setup first."));
        }
    }

    public static DbContextOptions<PharmacyDbContext> CreateOptions(DbConfig config)
    {
        var builder = new DbContextOptionsBuilder<PharmacyDbContext>();
        DbProviderFactory.Configure(builder, config);
        return builder.Options;
    }

    public static async Task ApplyMigrationsAsync(DbConfig config)
    {
        if (config.DatabaseProvider == DatabaseProvider.MariaDb)
            await EnsureMariaDbTimezoneSupportAsync(config.ConnectionString);

        await using var db = new PharmacyDbContext(CreateOptions(config));

        var knownMigrations = db.Database.GetMigrations()
            .ToHashSet(StringComparer.Ordinal);

        if (knownMigrations.Count == 0)
            throw new InvalidOperationException(
                "No PharmaPoint database migrations were found. Database upgrades cannot continue.");

        var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var unknownMigrations = appliedMigrations
            .Where(migration => !knownMigrations.Contains(migration))
            .ToList();

        if (unknownMigrations.Count > 0)
        {
            throw new InvalidOperationException(
                "This database contains migrations that are not included in this version of PharmaPoint. " +
                "To protect your data, no database upgrade was performed. " +
                "Please update PharmaPoint to a version compatible with this database. " +
                "Unrecognized migration(s): " + string.Join(", ", unknownMigrations));
        }

        await db.Database.MigrateAsync();
    }

    private static async Task EnsureMariaDbTimezoneSupportAsync(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("A MariaDB connection string is required.");

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                CONVERT_TZ('2026-01-15 12:00:00', 'Europe/Athens', '+00:00') IS NOT NULL
                AND
                CONVERT_TZ('2026-07-15 12:00:00', 'Europe/Athens', '+00:00') IS NOT NULL;
            """;

        var result = await command.ExecuteScalarAsync();

        if (result is null || result is DBNull || Convert.ToInt32(result) != 1)
        {
            throw new InvalidOperationException(
                "MariaDB timezone data is missing or incomplete. " +
                "The Europe/Athens timezone must be available on the database server. " +
                "Ask the database administrator to load the MySQL/MariaDB timezone tables, " +
                "then restart PharmaPoint. No database migration was performed.");
        }
    }

    public static async Task<bool> HasUsersAsync(DbConfig config)
    {
        await using var db = new PharmacyDbContext(CreateOptions(config));
        return await db.Users.AnyAsync();
    }
}
