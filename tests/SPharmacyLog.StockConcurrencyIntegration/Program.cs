using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using SPharmacyLog.Data;
using SPharmacyLog.Data.Entities;

var targets = new[]
{
    (
        Name: "SQL Server",
        Provider: DatabaseProvider.SqlServer,
        ConnectionString: Environment.GetEnvironmentVariable("PHARMAPOINT_SQLSERVER_TEST_CONNECTION")
    ),
    (
        Name: "MariaDB",
        Provider: DatabaseProvider.MariaDb,
        ConnectionString: Environment.GetEnvironmentVariable("PHARMAPOINT_MARIADB_TEST_CONNECTION")
    )
};

var ran = 0;

foreach (var target in targets)
{
    if (string.IsNullOrWhiteSpace(target.ConnectionString))
    {
        Console.WriteLine($"SKIP: {target.Name}; its test connection environment variable is not configured.");
        continue;
    }

    await VerifyConcurrentRemovalAsync(
        target.Name,
        new DbConfig
        {
            DatabaseProvider = target.Provider,
            ConnectionString = target.ConnectionString
        });

    ran++;
}

if (ran == 0)
{
    Console.WriteLine("No server-provider tests ran. Configure at least one dedicated test database connection.");
}

static async Task VerifyConcurrentRemovalAsync(string providerName, DbConfig config)
{
    var databaseName = config.DatabaseProvider switch
    {
        DatabaseProvider.SqlServer =>
            new SqlConnectionStringBuilder(config.ConnectionString).InitialCatalog,
        DatabaseProvider.MariaDb =>
            new MySqlConnectionStringBuilder(config.ConnectionString).Database,
        _ => throw new NotSupportedException($"Unsupported integration-test provider: {config.DatabaseProvider}")
    };

    if (string.IsNullOrWhiteSpace(databaseName)
        || !databaseName.Contains("test", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            $"{providerName} integration tests require a dedicated database whose name contains 'test'. " +
            "This safety check prevents running destructive test cleanup against a production database.");
    }

    await PharmacyDb.ApplyMigrationsAsync(config);

    var options1 = PharmacyDb.CreateOptions(config);
    var options2 = PharmacyDb.CreateOptions(config);
    var medicineId = 0;

    try
    {
        await using (var seedDb = new PharmacyDbContext(PharmacyDb.CreateOptions(config)))
        {
            var medicine = new MedicineCatalogItem
            {
                Name = $"Concurrency integration test {Guid.NewGuid():N}"
            };

            seedDb.Medicines.Add(medicine);
            await seedDb.SaveChangesAsync();
            medicineId = medicine.Id;

            seedDb.MedicineStockMovements.Add(new MedicineStockMovement
            {
                MedicineId = medicineId,
                Type = MedicineStockMovementType.Count,
                Quantity = 0,
                CountedQuantity = 10,
                PerformedBy = "stock-concurrency-integration-test",
                MovementDate = DateTime.UtcNow
            });

            await seedDb.SaveChangesAsync();
        }

        await using (var db1 = new PharmacyDbContext(options1))
        await using (var db2 = new PharmacyDbContext(options2))
        {
            var service1 = new MedicineStockService(db1);
            var service2 = new MedicineStockService(db2);
            var start = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            var removal1 = Task.Run(async () =>
            {
                await start.Task;
                return await service1.SaveMovementAsync(
                    medicineId,
                    MedicineStockMovementType.Remove,
                    7,
                    "integration-test-pc-1");
            });

            var removal2 = Task.Run(async () =>
            {
                await start.Task;
                return await service2.SaveMovementAsync(
                    medicineId,
                    MedicineStockMovementType.Remove,
                    7,
                    "integration-test-pc-2");
            });

            start.SetResult(true);

            var results = await Task.WhenAll(removal1, removal2);
            var succeeded = results.Count(
                result => result.Status == MedicineStockOperationStatus.Success);
            var rejected = results.Count(
                result => result.Status == MedicineStockOperationStatus.InsufficientStock);

            if (succeeded != 1 || rejected != 1)
            {
                throw new InvalidOperationException(
                    $"{providerName}: expected one successful removal and one insufficient-stock result; " +
                    $"received {succeeded} success and {rejected} insufficient-stock results.");
            }
        }

        await using (var verifyDb = new PharmacyDbContext(PharmacyDb.CreateOptions(config)))
        {
            var movements = await verifyDb.MedicineStockMovements
                .AsNoTracking()
                .Where(movement => movement.MedicineId == medicineId)
                .OrderBy(movement => movement.Id)
                .ToListAsync();

            var available = MedicineStockService.CalculateAvailable(movements);
            var removalCount = movements.Count(
                movement => movement.Type == MedicineStockMovementType.Remove);

            if (available != 3m || removalCount != 1)
            {
                throw new InvalidOperationException(
                    $"{providerName}: expected exactly one removal and 3 units remaining; " +
                    $"found {removalCount} removal record(s) and {available} units.");
            }
        }

        Console.WriteLine(
            $"PASS: {providerName} concurrent removals from independent connections cannot oversell stock.");
    }
    finally
    {
        if (medicineId > 0)
        {
            await using var cleanupDb = new PharmacyDbContext(PharmacyDb.CreateOptions(config));
            await cleanupDb.MedicineStockMovements
                .Where(movement => movement.MedicineId == medicineId)
                .ExecuteDeleteAsync();
            await cleanupDb.Medicines
                .Where(medicine => medicine.Id == medicineId)
                .ExecuteDeleteAsync();
        }
    }
}
