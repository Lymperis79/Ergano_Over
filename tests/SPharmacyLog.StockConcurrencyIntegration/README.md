# PharmaPoint server stock concurrency integration test

This test exercises the production `MedicineStockService` against SQL Server and/or MariaDB using two independent EF Core contexts and database connections.

## Safety

Use dedicated integration-test databases only. The test refuses to run unless the selected database name contains `test`. It applies the PharmaPoint migrations and creates then deletes one uniquely named test medicine and its stock movements.

Do not point these variables at production or a database containing valuable data.

## Configure

PowerShell examples:

```powershell
$env:PHARMAPOINT_SQLSERVER_TEST_CONNECTION = "Server=localhost;Database=PharmaPoint_Test;Trusted_Connection=True;TrustServerCertificate=True"
$env:PHARMAPOINT_MARIADB_TEST_CONNECTION = "Server=localhost;Database=PharmaPoint_Test;User=...;Password=..."
```

Set either variable or both. MariaDB also needs the timezone tables required by the application's migration preflight check. The application additionally verifies that both `Medicines` and `MedicineStockMovements` use InnoDB; non-transactional engines are rejected because they cannot guarantee the stock transaction's locking and rollback behavior.

## Run

```powershell
dotnet run --project .\tests\SPharmacyLog.StockConcurrencyIntegration\SPharmacyLog.StockConcurrencyIntegration.csproj -c Release
```

A configured provider passes only if two simultaneous 7-unit removals from an initial stock of 10 yield exactly one successful removal, one insufficient-stock result, one removal movement, and a final balance of 3.

Unconfigured providers are reported as skipped. If no provider is configured, no server test is run.
