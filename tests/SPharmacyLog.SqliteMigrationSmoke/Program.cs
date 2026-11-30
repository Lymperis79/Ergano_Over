using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SPharmacyLog.Data;
using SPharmacyLog.Data.Entities;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();

var options = new DbContextOptionsBuilder<PharmacyDbContext>()
    .UseSqlite(connection)
    .Options;

await using (var db = new PharmacyDbContext(options))
{
    var migrator = db.GetService<IMigrator>();
    await migrator.MigrateAsync("20261126180000_AddBorrowingBasketAndPrescriptionNumber");

    var financialCustomer = new Customer
    {
        CustomerNumber = "SMOKE-001",
        FullName = "SQLite Financial Test",
        Phone = "000"
    };
    var borrowingCustomer = new Customer
    {
        CustomerNumber = "SMOKE-002",
        FullName = "SQLite Borrowing Test",
        Phone = "000"
    };
    db.Customers.AddRange(financialCustomer, borrowingCustomer);
    await db.SaveChangesAsync();

    db.Payments.AddRange(
        new Payment
        {
            CustomerId = financialCustomer.Id,
            Amount = 10.25m,
            PaidAt = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Unspecified),
            RecordedBy = "smoke-test"
        },
        new Payment
        {
            CustomerId = financialCustomer.Id,
            Amount = 2.75m,
            PaidAt = new DateTime(2026, 7, 15, 12, 0, 0, DateTimeKind.Unspecified),
            RecordedBy = "smoke-test"
        });
    db.LedgerEntries.AddRange(
        new LedgerEntry
        {
            CustomerId = financialCustomer.Id,
            Type = LedgerEntryType.Charge,
            Amount = 20.10m,
            EntryDate = DateTime.Now,
            Description = "Smoke charge",
            RecordedBy = "smoke-test"
        },
        new LedgerEntry
        {
            CustomerId = financialCustomer.Id,
            Type = LedgerEntryType.Adjustment,
            Amount = 3.40m,
            EntryDate = DateTime.Now,
            Description = "Smoke adjustment",
            RecordedBy = "smoke-test"
        });
    db.Borrowings.Add(new BorrowingRecord
    {
        CustomerId = borrowingCustomer.Id,
        MedicineName = "Smoke medicine",
        InternalBarcode = "SMOKE-BORROW-001",
        Quantity = 1
    });
    await db.SaveChangesAsync();

    await migrator.MigrateAsync();

    var payments = await db.Payments.AsNoTracking().ToListAsync();
    var paymentTotals = payments.GroupBy(payment => payment.CustomerId)
        .ToDictionary(group => group.Key, group => group.Sum(payment => payment.Amount));
    var ledger = await db.LedgerEntries.AsNoTracking()
        .Select(entry => new { entry.CustomerId, entry.Type, entry.Amount })
        .ToListAsync();

    if (payments.Count != 2 || !paymentTotals.TryGetValue(financialCustomer.Id, out var paidTotal) || paidTotal != 13.00m)
        throw new Exception("SQLite migration or in-memory decimal payment aggregation returned an incorrect result.");

    var winterUtc = DateTime.SpecifyKind(payments.Single(payment => payment.Amount == 10.25m).PaidAt, DateTimeKind.Utc);
    var summerUtc = DateTime.SpecifyKind(payments.Single(payment => payment.Amount == 2.75m).PaidAt, DateTimeKind.Utc);
    if (winterUtc != new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc))
        throw new Exception("SQLite migration did not convert EET (UTC+2) correctly. Actual: " + winterUtc.ToString("O"));
    if (summerUtc != new DateTime(2026, 7, 15, 9, 0, 0, DateTimeKind.Utc))
        throw new Exception("SQLite migration did not convert EEST (UTC+3) correctly. Actual: " + summerUtc.ToString("O"));

    var totals = ledger.GroupBy(entry => entry.CustomerId)
        .ToDictionary(
            group => group.Key,
            group => group.Where(entry => entry.Type is LedgerEntryType.Charge or LedgerEntryType.Adjustment)
                .Sum(entry => entry.Amount));

    if (!totals.TryGetValue(financialCustomer.Id, out var chargeTotal) || chargeTotal != 23.50m)
        throw new Exception("SQLite decimal ledger aggregation returned an incorrect result.");

    var borrowing = await db.Borrowings.SingleAsync();
    if (borrowing.CustomerId != borrowingCustomer.Id)
        throw new Exception("Borrowing customer link was not preserved during migration.");

    await using var fkCommand = connection.CreateCommand();
    fkCommand.CommandText = "PRAGMA foreign_key_list('Borrowings');";
    await using var fkReader = await fkCommand.ExecuteReaderAsync();
    var customerFkUsesSetNull = false;
    while (await fkReader.ReadAsync())
    {
        if (fkReader.GetString(3) == "CustomerId"
            && fkReader.GetString(6).Equals("SET NULL", StringComparison.OrdinalIgnoreCase))
            customerFkUsesSetNull = true;
    }
    if (!customerFkUsesSetNull)
        throw new Exception("Borrowings.CustomerId foreign key is not ON DELETE SET NULL.");

    foreach (var table in new[] { "Payments", "LedgerEntries" })
    {
        await using var financialFkCommand = connection.CreateCommand();
        financialFkCommand.CommandText = $"PRAGMA foreign_key_list('{table}');";
        await using var financialFkReader = await financialFkCommand.ExecuteReaderAsync();
        var hasRestrict = false;
        while (await financialFkReader.ReadAsync())
        {
            if (financialFkReader.GetString(3) == "CustomerId"
                && financialFkReader.GetString(6).Equals("RESTRICT", StringComparison.OrdinalIgnoreCase))
                hasRestrict = true;
        }
        if (!hasRestrict)
            throw new Exception($"{table}.CustomerId foreign key is not ON DELETE RESTRICT.");
    }

    // Exercise the global hard-delete trigger on a customer with no dependent records.
    var emptyCustomer = new Customer
    {
        CustomerNumber = "SMOKE-003",
        FullName = "SQLite No Delete Test",
        Phone = "000"
    };
    db.Customers.Add(emptyCustomer);
    await db.SaveChangesAsync();

    db.Customers.Remove(emptyCustomer);
    try
    {
        await db.SaveChangesAsync();
        throw new Exception("EF Core allowed a customer hard-delete.");
    }
    catch (InvalidOperationException exception) when (exception.Message.Contains("Customers cannot be deleted", StringComparison.Ordinal))
    {
        db.Entry(emptyCustomer).State = EntityState.Unchanged;
    }

    await using var deleteCommand = connection.CreateCommand();
    deleteCommand.CommandText = $"DELETE FROM Customers WHERE Id = {emptyCustomer.Id};";
    try
    {
        await deleteCommand.ExecuteNonQueryAsync();
        throw new Exception("SQLite allowed deletion of a customer with financial records.");
    }
    catch (SqliteException)
    {
        // Expected: the database trigger prevents every customer hard-delete.
    }

    Console.WriteLine("PASS: SQLite migration preserved payment/ledger data.");
    Console.WriteLine("PASS: SQLite decimal payment aggregation returned 13.00.");
    Console.WriteLine("PASS: SQLite legacy Athens timestamps convert deterministically for EET and EEST.");
    Console.WriteLine("PASS: SQLite decimal aggregation returned 23.50.");
    Console.WriteLine("PASS: Borrowings.CustomerId uses ON DELETE SET NULL.");
    Console.WriteLine("PASS: Payments and LedgerEntries use ON DELETE RESTRICT.");
    Console.WriteLine("PASS: database trigger prevents every customer hard-delete.");
}


// Run stock concurrency against a temporary file-backed database. Each context
// creates its own SQLite connection, matching the independent-client shape.
var stockDatabasePath = Path.Combine(
    Path.GetTempPath(), $"pharmapoint-stock-concurrency-{Guid.NewGuid():N}.db");
try
{
    var stockConfig = new DbConfig
    {
        DatabaseProvider = DatabaseProvider.Sqlite,
        SqlitePath = stockDatabasePath
    };

    await PharmacyDb.ApplyMigrationsAsync(stockConfig);

    int stockMedicineId;
    await using (var seedDb = new PharmacyDbContext(PharmacyDb.CreateOptions(stockConfig)))
    {
        var medicine = new MedicineCatalogItem
        {
            Name = "SQLite concurrency smoke medicine",
            Barcode = $"SMOKE-{Guid.NewGuid():N}"
        };
        seedDb.Medicines.Add(medicine);
        await seedDb.SaveChangesAsync();

        seedDb.MedicineStockMovements.Add(new MedicineStockMovement
        {
            MedicineId = medicine.Id,
            Type = MedicineStockMovementType.Count,
            Quantity = 0,
            CountedQuantity = 10,
            PerformedBy = "stock-concurrency-smoke"
        });
        await seedDb.SaveChangesAsync();
        stockMedicineId = medicine.Id;
    }

    var startRemovals = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);

    async Task<MedicineStockOperationResult> RemoveSevenAsync(string operatorName)
    {
        await using var independentDb =
            new PharmacyDbContext(PharmacyDb.CreateOptions(stockConfig));
        await startRemovals.Task;
        return await new MedicineStockService(independentDb).SaveMovementAsync(
            stockMedicineId,
            MedicineStockMovementType.Remove,
            7,
            operatorName);
    }

    var firstRemoval = RemoveSevenAsync("stock-smoke-pc-1");
    var secondRemoval = RemoveSevenAsync("stock-smoke-pc-2");
    startRemovals.SetResult();

    var removalResults = await Task.WhenAll(firstRemoval, secondRemoval);
    if (removalResults.Count(result => result.Status == MedicineStockOperationStatus.Success) != 1
        || removalResults.Count(result => result.Status == MedicineStockOperationStatus.InsufficientStock) != 1)
    {
        throw new Exception(
            "SQLite concurrent stock removal did not produce exactly one success and one insufficient-stock result. " +
            "Results: " + string.Join(", ", removalResults.Select(result => result.Status)));
    }

    await using (var verifyDb = new PharmacyDbContext(PharmacyDb.CreateOptions(stockConfig)))
    {
        var movements = await verifyDb.MedicineStockMovements
            .AsNoTracking()
            .Where(movement => movement.MedicineId == stockMedicineId)
            .ToListAsync();
        var available = MedicineStockService.CalculateAvailable(movements);
        var removalCount = movements.Count(movement =>
            movement.Type == MedicineStockMovementType.Remove);

        if (available != 3 || removalCount != 1)
        {
            throw new Exception(
                $"SQLite concurrent stock removal produced an invalid ledger. Available={available}, removals={removalCount}.");
        }
    }

    Console.WriteLine("PASS: concurrent SQLite stock removals from independent contexts cannot oversell inventory.");
}
finally
{
    // Microsoft.Data.Sqlite pools closed connections by default. Release pooled
    // handles before deleting the temporary database on Windows.
    SqliteConnection.ClearAllPools();

    foreach (var suffix in new[] { "", "-shm", "-wal" })
    {
        var file = stockDatabasePath + suffix;
        if (File.Exists(file))
            File.Delete(file);
    }
}
