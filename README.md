# Ergani Manager

Multi-tenant C# desktop application for managing Greek Ergani labour API submissions — work cards (clock-in/out), schedules, and overtime. Runs on **Windows** and **Linux**.

## Prerequisites

| Dependency | Version | Notes |
|---|---|---|
| .NET SDK | **10.0** | https://dotnet.microsoft.com/download/dotnet/10.0 |
| Microsoft SQL Server | SQL Server Express, Standard, or Enterprise | Required for the main Ergani database |

The **main Ergani database is SQL Server only**. SQLite is used separately for the local offline cache and stores pending scans and synchronization state.

## First Run

```bash
dotnet run --project src/ErganiManager.UI
```

On first launch the Database Setup wizard appears. Configure a SQL Server instance/database and choose Windows Authentication or SQL Server authentication. On a new installation, the app creates the database if the SQL Server account has permission, applies EF Core migrations, and then prompts you to create the first administrator.

## EF Core Migrations

EF Core 10 migrations are used for the main SQL Server database.

Check whether the model has pending changes:

```powershell
dotnet ef migrations has-pending-model-changes --project src/ErganiManager.Data --startup-project src/ErganiManager.Data --framework net10.0 --context AppDbContext
```

Generate a migration after changing the data model:

```powershell
dotnet ef migrations add MigrationName --project src/ErganiManager.Data --startup-project src/ErganiManager.Data --framework net10.0 --context AppDbContext --output-dir Migrations
```

The application checks for and applies pending migrations automatically at startup through EF Core. Existing deployed databases must already have the `InitialSqlServer` migration recorded in `__EFMigrationsHistory`; the application no longer contains a legacy schema-upgrade or migration-baselining path.

Before deploying a release that contains new migrations, take and verify a SQL Server backup of each production database. Then deploy the release and let the application apply the pending migrations. Use EF CLI to apply migrations only to development/test databases; do not run `dotnet ef database update` against production databases.

## Backups

Manual and automatic backups use SQL Server native `.bak` files. Backup destination paths are interpreted on the **SQL Server host**, not necessarily on the computer running Ergani Manager. Configure a folder that the SQL Server service account can write to, and verify backups after creation. Automatic backup scheduling runs only while Ergani Manager is open. Retention cleanup is currently not implemented; old backup files must be removed manually.

## Publishing

### Windows

```powershell
.\publish-win.bat
```

### Linux

Use the repository's Linux publish/install scripts.

## Ergani API Endpoints

All API paths live in one file — edit here if Ergani changes their API:

```
src/ErganiManager.ErganiApi/ErganiEndpoints.cs
```

## Project Structure

```
src/
  ErganiManager.Data/        # EF Core 10 + SQL Server main database
  ErganiManager.LocalCache/  # SQLite offline cache
  ErganiManager.Core/        # Business logic, services, interfaces (.NET 10)
  ErganiManager.ErganiApi/   # HTTP client, MailKit email, credential encryption
  ErganiManager.UI/          # Avalonia desktop UI (.NET 10)
```

## Configuration

- Windows: `%AppData%\\ErganiManager\\`
- Linux: `~/.config/ErganiManager/`

Files include `connection.json`, local cache database, settings, and logs.

## Licence

MIT
