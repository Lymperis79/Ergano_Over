# ErganiManager Mobile API

This ASP.NET Core host exposes a small HTTPS API for the Android client while
reusing the existing `ErganiManager.Core` authentication and business services.
It does not define duplicate database entities or reimplement attendance,
employee, schedule, or overtime rules.

## Current endpoints

- `GET /api/mobile/health` — liveness check.
- `POST /api/mobile/login` — authenticates through the existing `IAuthService`.
- `POST /api/mobile/logout` — ends the authenticated session.
- `GET /api/mobile/me` — current authenticated session.
- `GET /api/mobile/companies` — companies visible to the signed-in user.
- `GET /api/mobile/employees` — active employees in the selected company.
- `GET /api/mobile/today?date=YYYY-MM-DD&graceMinutes=10` — daily status from the existing `ITodayStatusService`.

The API intentionally rejects offline-cache logins: remote mobile access requires
the authoritative database to be available.

## Security and deployment

- Deploy behind a trusted HTTPS reverse proxy or configure ASP.NET Core HTTPS
  certificates directly. The authentication cookie is Secure, HttpOnly and
  SameSite=Strict.
- Do not expose this service over plain HTTP or forward database credentials to
  Android.
- Run the service under the same OS account/profile and on the same host as the
  existing Ergani II installation so the existing `AppPaths` connection
  configuration is available. The service uses the same configured database.
- Restrict inbound network access to trusted networks and use firewall rules.
- The API uses a request-scoped `ICompanyContext`; it does not share the
  desktop application's process-wide company session between mobile users.

## HTTPS certificate configuration

The API listens on HTTPS port **5001** and retains HTTP port **5000** only
for HTTPS redirection. Configure the PFX path and password outside source
control before starting the API:

- `ErganiMobileApi__Https__CertificatePath` — full path to the PFX file.
- `ErganiMobileApi__Https__CertificatePassword` — PFX password.

For a one-session PowerShell launch:

```powershell
$env:ErganiMobileApi__Https__CertificatePath = "C:\\Secure\\ErganiMobileApi.pfx"
$env:ErganiMobileApi__Https__CertificatePassword = "<your-pfx-password>"
dotnet run --project src/ErganiManager.MobileApi/ErganiManager.MobileApi.csproj
```

The previous PFX password was embedded in source code and must be treated as
compromised. Re-export the certificate with a new strong password (or install a
new certificate) before deploying this change. Do not reuse the exposed password.

### Distributed login security alerts

Cross-IP login detections are written to the API log each time the alert threshold
is reached. Email delivery is handled by a bounded background queue with a
45-minute cooldown per normalized username. The active username-to-company map
is cached for five minutes. Unknown usernames are logged but do not trigger
system-recipient email; active accounts without a company (including super-admins)
use the system-level SMTP fallback.

Configure the fallback with protected environment variables when you want
security emails for super-admin accounts:

- `ErganiMobileApi__SecurityAlerts__SmtpHost`
- `ErganiMobileApi__SecurityAlerts__SmtpPort` (defaults to 587)
- `ErganiMobileApi__SecurityAlerts__SmtpUsername` (optional)
- `ErganiMobileApi__SecurityAlerts__SmtpPassword` (optional)
- `ErganiMobileApi__SecurityAlerts__SmtpUseTls` (defaults to true)
- `ErganiMobileApi__SecurityAlerts__Recipients` (comma-separated recipients)

These settings are separate from each company's SMTP configuration. Keep the
password in the service's protected environment/configuration, never in source
control. If the bounded queue is full, the API logs the dropped email alert;
login processing is never blocked waiting for email delivery.

For a Windows service or production deployment, set these variables in the
service's protected environment/configuration and restrict access to the PFX
file to the service account and administrators. Do not put the password in
appsettings files committed to the repository, scripts, or command-line
arguments. Restart the service after changing the configuration.

Startup fails with a clear configuration error if either setting is missing,
or if the certificate file does not exist. The password itself is never logged.
The existing Android HTTPS URL and port remain unchanged.

## Build

```powershell
dotnet restore src/ErganiManager.MobileApi/ErganiManager.MobileApi.csproj
dotnet build src/ErganiManager.MobileApi/ErganiManager.MobileApi.csproj -c Release
dotnet run --project src/ErganiManager.MobileApi/ErganiManager.MobileApi.csproj
```

The API is an initial integration layer. More operations should be exposed by
calling existing Core interfaces, not by copying their implementation.
