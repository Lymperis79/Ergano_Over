$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$dataProject = Join-Path $repoRoot "src\SPharmacyLog.Data\SPharmacyLog.Data.csproj"
$startupProject = $dataProject

Write-Host "Checking SPharmacyLog EF Core model for pending migrations..." -ForegroundColor Cyan
dotnet ef migrations has-pending-model-changes --project $dataProject --startup-project $startupProject --context PharmacyDbContext

if ($LASTEXITCODE -ne 0) {
    Write-Error "Pharmacy model changes are not represented by migrations. Create and review a migration before publishing."
    exit $LASTEXITCODE
}

Write-Host "No pending pharmacy model changes detected." -ForegroundColor Green
