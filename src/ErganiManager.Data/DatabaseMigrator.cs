using Microsoft.EntityFrameworkCore;

namespace ErganiManager.Data;

/// <summary>Result of <see cref="DatabaseMigrator.ApplyAsync"/>.</summary>
public sealed record MigrationOutcome(IReadOnlyList<string> Applied)
{
    /// <summary>True when the schema changed during this call (new database or migrations applied).</summary>
    public bool SchemaChanged => Applied.Count > 0;
}

/// <summary>
/// Creates or upgrades the main SQL Server database exclusively through EF Core migrations.
/// </summary>
public static class DatabaseMigrator
{
    public static async Task<MigrationOutcome> ApplyAsync(DbConfig config)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DbProviderFactory.Configure(builder, config);
        await using var db = new AppDbContext(builder.Options);

        if (!db.Database.GetMigrations().Any())
        {
            throw new InvalidOperationException(
                "No EF Core migrations were found for the main database. " +
                "Database creation and upgrades must be performed through migrations.");
        }

        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
            await db.Database.MigrateAsync();

        return new MigrationOutcome(pending);
    }
}
