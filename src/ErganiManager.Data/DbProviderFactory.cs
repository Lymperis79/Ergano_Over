using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Text.RegularExpressions;

namespace ErganiManager.Data;

/// <summary>
/// Configures and probes the SQL Server main database.
/// SQLite is used separately by ErganiManager.LocalCache and is not a main database provider.
/// </summary>
public static class DbProviderFactory
{
    public static void Configure(DbContextOptionsBuilder builder, DbConfig config)
    {
        EnsureSqlServerOnly(config);
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
            throw new InvalidOperationException(ErganiManager.Data.UiText.T("ConnectionString must be set for the SqlServer provider."));

        builder.UseSqlServer(config.ConnectionString);
    }

    /// <summary>
    /// Creates the configured SQL Server database when the server is reachable but
    /// the application database does not exist yet.
    /// </summary>
    public static async Task EnsureDatabaseExistsAsync(DbConfig config)
    {
        EnsureSqlServerOnly(config);

        var cs = config.ConnectionString
            ?? throw new InvalidOperationException(ErganiManager.Data.UiText.T("ConnectionString must be set for the SqlServer provider."));
        var builder = new SqlConnectionStringBuilder(cs);
        var database = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException(ErganiManager.Data.UiText.T("SQL Server database name is required."));
        ValidateDatabaseName(database);

        var serverBuilder = new SqlConnectionStringBuilder(cs)
        {
            InitialCatalog = "master"
        };
        await using var connection = new SqlConnection(serverBuilder.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"IF DB_ID(N'{database.Replace("'", "''")}') IS NULL CREATE DATABASE [{database.Replace("]", "]]")}]";
        await command.ExecuteNonQueryAsync();
    }

    private static void EnsureSqlServerOnly(DbConfig config)
    {
        if (config.DatabaseProvider != DatabaseProvider.SqlServer)
        {
            throw new NotSupportedException(
                "The main Ergani database supports SQL Server only. SQLite remains reserved for the local offline cache.");
        }
    }

    private static void ValidateDatabaseName(string name)
    {
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9_.$-]+$"))
            throw new InvalidOperationException(ErganiManager.Data.UiText.T("The database name contains unsupported characters."));
    }

    /// <summary>
    /// Tests whether the configured SQL Server database exists and accepts connections.
    /// Does not create or migrate the schema.
    /// </summary>
    public static async Task<(bool Success, string? ErrorMessage)> TestConnectionAsync(DbConfig config)
    {
        try
        {
            var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
            Configure(optionsBuilder, config);

            await using var context = new AppDbContext(optionsBuilder.Options);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            if (await context.Database.CanConnectAsync(cts.Token))
                return (true, null);

            return (false, "The database server is not reachable or the database does not exist.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// Tests whether the SQL Server instance is reachable without requiring the
    /// application database to exist yet (used by the setup wizard).
    /// </summary>
    public static async Task<(bool Success, string? ErrorMessage)> TestServerAsync(DbConfig config)
    {
        try
        {
            EnsureSqlServerOnly(config);
            var cs = new SqlConnectionStringBuilder(config.ConnectionString)
            {
                InitialCatalog = "master"
            };
            await using var connection = new SqlConnection(cs.ConnectionString);
            await connection.OpenAsync();
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
