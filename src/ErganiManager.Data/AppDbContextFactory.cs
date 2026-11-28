using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ErganiManager.Data;

/// <summary>
/// Used by EF Core tooling to scaffold the SQL Server migration set.
/// This factory never connects to the database while scaffolding.
/// Run: dotnet ef migrations add InitialSqlServer --project src/ErganiManager.Data --startup-project src/ErganiManager.UI
/// </summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var config = new DbConfig
        {
            DatabaseProvider = DatabaseProvider.SqlServer,
            ConnectionString = "Server=localhost\\SQLEXPRESS;Database=ErganiManager;Trusted_Connection=True;TrustServerCertificate=True;"
        };

        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        DbProviderFactory.Configure(optionsBuilder, config);
        return new AppDbContext(optionsBuilder.Options);
    }
}
