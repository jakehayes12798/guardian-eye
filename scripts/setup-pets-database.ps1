<#
.SYNOPSIS
  Creates the GuardianEye database and an app role on a local PostgreSQL, stores the connection string in
  .NET User Secrets, and applies the Pets Lens migrations.

.DESCRIPTION
  Prerequisite: PostgreSQL installed (winget install PostgreSQL.PostgreSQL.17) and its 'postgres' superuser
  password known. The superuser password is prompted for and used only for this run. A random password is
  generated for the 'guardianeye' app role and written only to User Secrets for GuardianEye.Lens.Pets
  (never printed, never committed). Safe to re-run.
#>
param(
  [string]$HouseholdName = "Household",
  [string]$PgHost = "localhost",
  [int]$PgPort = 5432
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo "GuardianEye.Lens.Pets"

# Find psql
$psql = (Get-Command psql -ErrorAction SilentlyContinue).Source
if (-not $psql) {
  $psql = Get-ChildItem "C:\Program Files\PostgreSQL\*\bin\psql.exe" -ErrorAction SilentlyContinue |
          Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $psql) { throw "psql not found. Install PostgreSQL first: winget install PostgreSQL.PostgreSQL.17" }

$secure = Read-Host "Password for the PostgreSQL 'postgres' superuser" -AsSecureString
$superPw = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))

function Invoke-Psql([string]$db, [string]$sql) {
  $env:PGPASSWORD = $superPw
  try { & $psql -h $PgHost -p $PgPort -U postgres -d $db -v ON_ERROR_STOP=1 -tA -c $sql }
  finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
  if ($LASTEXITCODE -ne 0) { throw "psql failed" }
}

# App password: reuse the one already in user secrets if present, otherwise generate.
$existing = (dotnet user-secrets list --project $project 2>$null) -match "GuardianEye:Database:ConnectionString"
if ($existing) {
  Write-Host "Connection string already in User Secrets; leaving the app role's password alone."
} else {
  $bytes = New-Object byte[] 24
  [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
  $appPw = [Convert]::ToBase64String($bytes).Replace("+","A").Replace("/","B").Replace("=","")

  $roleExists = Invoke-Psql "postgres" "SELECT 1 FROM pg_roles WHERE rolname='guardianeye'"
  if ($roleExists) { Invoke-Psql "postgres" "ALTER ROLE guardianeye WITH LOGIN PASSWORD '$appPw' NOSUPERUSER NOBYPASSRLS" | Out-Null }
  else             { Invoke-Psql "postgres" "CREATE ROLE guardianeye WITH LOGIN PASSWORD '$appPw' NOSUPERUSER NOBYPASSRLS" | Out-Null }

  $cs = "Host=$PgHost;Port=$PgPort;Database=guardianeye;Username=guardianeye;Password=$appPw"
  dotnet user-secrets set "GuardianEye:Database:ConnectionString" $cs --project $project | Out-Null
}

$dbExists = Invoke-Psql "postgres" "SELECT 1 FROM pg_database WHERE datname='guardianeye'"
if (-not $dbExists) { Invoke-Psql "postgres" "CREATE DATABASE guardianeye OWNER guardianeye" | Out-Null }

dotnet user-secrets set "GuardianEye:HouseholdName" $HouseholdName --project $project | Out-Null

Write-Host "Applying migrations..."
dotnet run --project $project -- --migrate
if ($LASTEXITCODE -ne 0) { throw "Migration failed" }
Write-Host "Done. The Pets Lens database is ready." -ForegroundColor Green
