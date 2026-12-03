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

## Mobile API deployment

The mobile API listens on HTTP port **5000** only for HTTPS redirection and HTTPS port **5001** for authenticated traffic. Configure the PFX outside the repository using protected deployment settings:

- `ErganiMobileApi__Https__CertificatePath`
- `ErganiMobileApi__Https__CertificatePassword`

If the API is behind a reverse proxy, configure the proxy's **actual source IP addresses** as trusted proxies. The API only honors `X-Forwarded-For` and `X-Forwarded-Proto` from these explicitly trusted addresses; do not trust arbitrary forwarded headers. For example, with a proxy at `10.0.0.10`, set:

```text
ErganiMobileApi__ForwardedHeaders__KnownProxies__0=10.0.0.10
```

For multiple proxies, add further indexed entries. Keep the proxy-to-API network restricted so untrusted clients cannot connect while impersonating a trusted proxy.

Mobile offline scans older than **48 hours** are retained with their original timestamps and held for administrator review instead of being submitted automatically. Session authorization is refreshed from the database every 30 seconds; if the database is briefly unavailable, the last successful validation may be used for up to 60 seconds. Login throttling is 10 failures per IP per minute and 5 failures per IP/username pair per 15 minutes.

## Licence

MIT
