using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace SPharmacyLog.Data;

/// <summary>Central database configuration used by every application DbContext.</summary>
public static class PharmacyDb
{
    private const string UtcMigrationId = "20261129193000_ProtectCustomerFinancialRecords";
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

        // Timezone tables are required only by the one-time UTC timestamp migration.
        // Checking them on every startup prevents existing MariaDB installations without
        // timezone tables from opening the application even when no migration is pending.
        var pendingMigrations = knownMigrations
            .Except(appliedMigrations, StringComparer.Ordinal)
            .ToList();

        if (config.DatabaseProvider == DatabaseProvider.MariaDb &&
            pendingMigrations.Contains(UtcMigrationId, StringComparer.Ordinal))
        {
            await EnsureMariaDbTimezoneSupportAsync(config.ConnectionString);
        }

        await db.Database.MigrateAsync();

        if (config.DatabaseProvider == DatabaseProvider.MariaDb)
            await EnsureMariaDbStockTablesAreTransactionalAsync(config.ConnectionString);
    }

    private static async Task EnsureMariaDbStockTablesAreTransactionalAsync(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("A MariaDB connection string is required.");

        // MedicineStockService serializes stock changes by updating the medicine row
        // inside a transaction. Both the lock row and movement ledger must therefore
        // use a transactional engine. Do not silently run multi-PC stock operations
        // against MyISAM or another non-transactional engine.
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TABLE_NAME, ENGINE
            FROM information_schema.TABLES
            WHERE TABLE_SCHEMA = DATABASE()
              AND TABLE_NAME IN ('Medicines', 'MedicineStockMovements');
            """;

        var engines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var tableName = reader.GetString(0);
                var engine = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                engines[tableName] = engine;
            }
        }

        var requiredTables = new[] { "Medicines", "MedicineStockMovements" };
        var invalidTables = requiredTables
            .Where(table => !engines.TryGetValue(table, out var engine)
                || !engine.Equals("InnoDB", StringComparison.OrdinalIgnoreCase))
            .Select(table => $"{table} ({(engines.TryGetValue(table, out var engine) ? engine : "missing")})")
            .ToList();

        if (invalidTables.Count > 0)
        {
            throw new InvalidOperationException(
                "PharmaPoint multi-PC stock safety requires the MariaDB InnoDB storage engine for " +
                "both Medicines and MedicineStockMovements. Current table status: " +
                string.Join(", ", invalidTables) +
                ". Ask the database administrator to convert these tables to InnoDB, then restart PharmaPoint. " +
                "The application has stopped startup to avoid unsafe stock transactions.");
        }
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
