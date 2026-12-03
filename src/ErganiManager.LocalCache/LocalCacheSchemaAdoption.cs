using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Reflection;

namespace ErganiManager.LocalCache;

/// <summary>
/// Safely adopts the known pre-migrations local-cache schema into EF Core migrations.
/// This class never alters application tables or their data during adoption.
/// </summary>
internal static class LocalCacheSchemaAdoption
{
    private const string HistoryTable = "__EFMigrationsHistory";
    private const string InitialMigrationId = "20261129100348_InitialLocalCache";
    private const int LegacySchemaVersion = 1;

    public static void EnsureMigrated(LocalCacheDbContext context, string dbPath)
    {
        var knownMigrations = context.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        if (!knownMigrations.Contains(InitialMigrationId))
        {
            throw new LocalCacheUpgradeException(
                $"The required initial local-cache migration '{InitialMigrationId}' is missing.");
        }

        try
        {
            lock (LocalCacheDbContextFactory.MigrationGate)
            {
                using (var connection = new SqliteConnection(
                    new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
                {
                    connection.Open();

                    var tables = ReadUserTables(connection);
                    var hasHistory = tables.Contains(HistoryTable, StringComparer.Ordinal);

                    if (hasHistory)
                    {
                        ValidateMigrationHistory(connection, knownMigrations);
                    }
                    else if (tables.Count == 0)
                    {
                        // A genuinely new/empty cache: EF creates it from migrations below.
                    }
                    else
                    {
                        AdoptLegacyDatabase(context, connection, tables);
                    }
                }

                // For a new cache this creates the schema. For an adopted or already
                // migrated cache it applies only migrations not recorded in history.
                context.Database.Migrate();

                // Verify the resulting database against the current EF model as well.
                // This catches a damaged/incomplete database whose history claims that
                // migrations were applied even though its tables or indexes are missing.
                using var verificationConnection = new SqliteConnection(
                    new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString());
                verificationConnection.Open();
                var verifiedTables = ReadUserTables(verificationConnection);
                verifiedTables.RemoveAll(name =>
                    string.Equals(name, HistoryTable, StringComparison.Ordinal));
                ValidateLegacySchema(context.Model, verificationConnection, verifiedTables);
            }
        }
        catch (LocalCacheUpgradeException)
        {
            throw;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            // Busy/locked is transient and must not trigger the cache-upgrade recovery flow.
            throw;
        }
        catch (Exception ex)
        {
            throw new LocalCacheUpgradeException(
                "The local offline cache could not be migrated safely. Its existing database file has been preserved.",
                ex);
        }
    }

    private static void AdoptLegacyDatabase(
        LocalCacheDbContext context,
        SqliteConnection connection,
        IReadOnlyCollection<string> tables)
    {
        var userVersion = ExecuteScalarInt(connection, "PRAGMA user_version");

        if (userVersion is not (0 or LegacySchemaVersion))
        {
            throw new LocalCacheUpgradeException(
                $"The existing local cache has no EF migration history and has an unsupported legacy schema version ({userVersion}). " +
                "Supported versions are 0 and 1. No changes were made.");
        }

        ValidateLegacySchema(context.Model, connection, tables, allowLegacyPendingEventIndex: true);

        // Only write migration history after the complete schema has passed validation.
        // SQLite DDL and the baseline row are committed atomically.
        using var transaction = connection.BeginTransaction();
        ExecuteNonQuery(connection, transaction, $"""
            CREATE TABLE "{HistoryTable}" (
                "MigrationId" TEXT NOT NULL CONSTRAINT "PK_{HistoryTable}" PRIMARY KEY,
                "ProductVersion" TEXT NOT NULL
            );
            """);

        var efAssembly = typeof(DbContext).Assembly;
        var efVersion = efAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?
            .Split('+', 2)[0]
            ?? efAssembly.GetName().Version?.ToString(3)
            ?? "10.0.13";
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                $"INSERT INTO \"{HistoryTable}\" (\"MigrationId\", \"ProductVersion\") VALUES ($id, $version);";
            command.Parameters.AddWithValue("$id", InitialMigrationId);
            command.Parameters.AddWithValue("$version", efVersion);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static void ValidateMigrationHistory(
        SqliteConnection connection,
        IReadOnlySet<string> knownMigrations)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT \"MigrationId\" FROM \"{HistoryTable}\" ORDER BY \"MigrationId\";";
        using var reader = command.ExecuteReader();

        var applied = new List<string>();
        while (reader.Read())
            applied.Add(reader.GetString(0));

        if (applied.Count == 0)
        {
            throw new LocalCacheUpgradeException(
                "The local cache contains an empty EF migration-history table. " +
                "Its schema cannot be safely identified, so no changes were made.");
        }

        var unknown = applied.Where(id => !knownMigrations.Contains(id)).ToArray();
        if (unknown.Length > 0)
        {
            throw new LocalCacheUpgradeException(
                "The local cache was migrated by a newer or different application version: " +
                string.Join(", ", unknown) + ". Update the application before opening this cache.");
        }

        if (!applied.Contains(InitialMigrationId, StringComparer.Ordinal))
        {
            throw new LocalCacheUpgradeException(
                "The local cache migration history does not contain the expected initial migration. " +
                "No changes were made.");
        }
    }

    private static void ValidateLegacySchema(
        IModel model,
        SqliteConnection connection,
        IReadOnlyCollection<string> actualTables,
        bool allowLegacyPendingEventIndex = false)
    {
        var expectedEntities = model.GetEntityTypes()
            .Where(entity => entity.GetTableName() is not null)
            .ToDictionary(entity => entity.GetTableName()!, StringComparer.Ordinal);

        var expectedTables = expectedEntities.Keys.ToHashSet(StringComparer.Ordinal);
        var actualSet = actualTables.ToHashSet(StringComparer.Ordinal);

        if (!expectedTables.SetEquals(actualSet))
        {
            var missing = expectedTables.Except(actualSet).OrderBy(x => x);
            var extra = actualSet.Except(expectedTables).OrderBy(x => x);
            throw new LocalCacheUpgradeException(
                "The existing local-cache tables do not match the known initial migration. " +
                $"Missing: [{string.Join(", ", missing)}]. Extra: [{string.Join(", ", extra)}]. " +
                "No changes were made.");
        }

        foreach (var (tableName, entity) in expectedEntities)
        {
            var store = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            ValidateColumns(entity, store, connection);
            ValidateIndexes(entity, store, connection, allowLegacyPendingEventIndex);
        }
    }

    private static void ValidateColumns(
        IEntityType entity,
        StoreObjectIdentifier store,
        SqliteConnection connection)
    {
        var tableName = store.Name;
        var actual = new Dictionary<string, (string Type, bool NotNull, int PrimaryKeyOrder)>(
            StringComparer.Ordinal);

        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"PRAGMA table_info({Quote(tableName)});";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(1);
                var type = reader.GetString(2).Trim().ToUpperInvariant();
                var notNull = Convert.ToInt32(reader.GetValue(3)) != 0;
                var pkOrder = Convert.ToInt32(reader.GetValue(5));
                actual[name] = (type, notNull, pkOrder);
            }
        }

        var expectedProperties = entity.GetProperties()
            .Select(property => new
            {
                Property = property,
                Column = property.GetColumnName(store),
                Type = (property.GetColumnType() ??
                        property.GetRelationalTypeMapping().StoreType).Trim().ToUpperInvariant()
            })
            .Where(x => x.Column is not null)
            .ToArray();

        if (actual.Count != expectedProperties.Length)
        {
            throw new LocalCacheUpgradeException(
                $"Table '{tableName}' has {actual.Count} columns; the initial EF migration expects " +
                $"{expectedProperties.Length}. No changes were made.");
        }

        var primaryKey = entity.FindPrimaryKey()?.Properties ?? Array.Empty<IProperty>();
        for (var i = 0; i < expectedProperties.Length; i++)
        {
            var expected = expectedProperties[i];
            var columnName = expected.Column!;
            if (!actual.TryGetValue(columnName, out var found))
            {
                throw new LocalCacheUpgradeException(
                    $"Table '{tableName}' is missing column '{columnName}'. No changes were made.");
            }

            var expectedPkOrder = Array.FindIndex(primaryKey.ToArray(),
                property => property.Name == expected.Property.Name) + 1;
            var expectedNotNull = !expected.Property.IsNullable;
            // SQLite reports notnull=0 for INTEGER PRIMARY KEY even though it cannot be null.
            var actualNotNull = found.NotNull || found.PrimaryKeyOrder > 0;

            if (!string.Equals(found.Type, expected.Type, StringComparison.Ordinal) ||
                actualNotNull != expectedNotNull ||
                found.PrimaryKeyOrder != expectedPkOrder)
            {
                throw new LocalCacheUpgradeException(
                    $"Column '{tableName}.{columnName}' does not match the initial EF migration " +
                    $"(type {found.Type}, not-null {actualNotNull}, PK order {found.PrimaryKeyOrder}; " +
                    $"expected {expected.Type}, not-null {expectedNotNull}, PK order {expectedPkOrder}). " +
                    "No changes were made.");
            }
        }
    }

    private static void ValidateIndexes(
        IEntityType entity,
        StoreObjectIdentifier store,
        SqliteConnection connection,
        bool allowLegacyPendingEventIndex)
    {
        var expected = entity.GetIndexes()
            .Select(index => new
            {
                Name = index.GetDatabaseName(),
                Unique = index.IsUnique,
                Columns = index.Properties.Select(property => property.GetColumnName(store)!).ToArray()
            })
            .Where(index => !string.IsNullOrWhiteSpace(index.Name))
            .ToDictionary(index => index.Name!, StringComparer.Ordinal);

        var actualNames = new HashSet<string>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"PRAGMA index_list({Quote(store.Name)});";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(1);
                var origin = reader.FieldCount > 3 ? reader.GetString(3) : string.Empty;
                if (name.StartsWith("sqlite_autoindex_", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(origin, "pk", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(origin, "u", StringComparison.OrdinalIgnoreCase))
                    continue;

                actualNames.Add(name);
            }
        }

        // Databases created before EF migrations may still have the original
        // globally-unique ClientEventId index. Accept that exact historical index
        // only during adoption; the migration below replaces it with the company-scoped index.
        var adoptingLegacyEventIndex =
            allowLegacyPendingEventIndex &&
            string.Equals(store.Name, "PendingSubmissions", StringComparison.Ordinal) &&
            expected.ContainsKey("IX_PendingSubmissions_CompanyId_ClientEventId") &&
            actualNames.Contains("IX_PendingSubmissions_ClientEventId");

        if (adoptingLegacyEventIndex)
        {
            expected.Remove("IX_PendingSubmissions_CompanyId_ClientEventId");
            expected.Add("IX_PendingSubmissions_ClientEventId", new
            {
                Name = (string?)"IX_PendingSubmissions_ClientEventId",
                Unique = true,
                Columns = new[] { "ClientEventId" }
            });
        }

        if (!expected.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(actualNames))
        {
            throw new LocalCacheUpgradeException(
                $"The indexes on table '{store.Name}' do not match the known local-cache schema. " +
                "No changes were made.");
        }

        foreach (var (indexName, expectedIndex) in expected)
        {
            using var listCommand = connection.CreateCommand();
            listCommand.CommandText = $"PRAGMA index_list({Quote(store.Name)});";
            bool? actualUnique = null;
            using (var reader = listCommand.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(1), indexName, StringComparison.Ordinal))
                    {
                        actualUnique = Convert.ToInt32(reader.GetValue(2)) != 0;
                        break;
                    }
                }
            }

            if (actualUnique is null || actualUnique.Value != expectedIndex.Unique)
            {
                throw new LocalCacheUpgradeException(
                    $"Index '{indexName}' has an unexpected uniqueness setting. No changes were made.");
            }

            var actualColumns = new List<string>();
            using (var infoCommand = connection.CreateCommand())
            {
                infoCommand.CommandText = $"PRAGMA index_info({Quote(indexName)});";
                using var reader = infoCommand.ExecuteReader();
                while (reader.Read())
                    actualColumns.Add(reader.GetString(2));
            }

            if (!actualColumns.SequenceEqual(expectedIndex.Columns, StringComparer.Ordinal))
            {
                throw new LocalCacheUpgradeException(
                    $"Index '{indexName}' has unexpected columns. No changes were made.");
            }
        }
    }

    private static List<string> ReadUserTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name
            FROM sqlite_master
            WHERE type = 'table'
              AND name NOT LIKE 'sqlite_%'
              AND name <> '__EFMigrationsLock'
            ORDER BY name;
            """;
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
            result.Add(reader.GetString(0));
        return result;
    }

    private static int ExecuteScalarInt(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void ExecuteNonQuery(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}