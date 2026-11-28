namespace ErganiManager.Data;

public enum DatabaseProvider
{
    // Keep numeric values stable: existing connection.json files may store the enum as a number.
    Sqlite = 0,
    SqlServer = 1,
    MariaDb = 2
}

/// <summary>
/// Connection configuration. This is loaded from a local JSON file
/// (NOT stored in the database itself, since the database may not exist yet).
/// </summary>
public class DbConfig
{
    public DatabaseProvider DatabaseProvider { get; set; } = DatabaseProvider.SqlServer;

    /// <summary>
    /// Legacy SQLite path field. Current installations use SQL Server via ConnectionString.
    /// </summary>
    public string? SqlitePath { get; set; }

    /// <summary>
    /// Full ADO.NET connection string for SQL Server.
    /// </summary>
    public string? ConnectionString { get; set; }

    public DateTime? LastTestedSuccessfully { get; set; }

    public static DbConfig DefaultSqlite(string appDataFolder)
    {
        return new DbConfig
        {
            DatabaseProvider = DatabaseProvider.Sqlite,
            SqlitePath = Path.Combine(appDataFolder, "erganimanager.db")
        };
    }
}
