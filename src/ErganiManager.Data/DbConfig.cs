namespace ErganiManager.Data;

/// <summary>
/// Main Ergani database configuration. The main database is SQL Server only.
/// The numeric value remains 1 to preserve existing SQL Server connection.json files.
/// Legacy provider values (0 and 2) are intentionally no longer defined or supported.
/// </summary>
public enum DatabaseProvider
{
    SqlServer = 1
}

/// <summary>
/// Main database connection configuration, stored locally because the database
/// may not exist yet during installation.
/// </summary>
public class DbConfig
{
    public DatabaseProvider DatabaseProvider { get; set; } = DatabaseProvider.SqlServer;

    /// <summary>Full ADO.NET connection string for the SQL Server main database.</summary>
    public string? ConnectionString { get; set; }

    public DateTime? LastTestedSuccessfully { get; set; }
}
