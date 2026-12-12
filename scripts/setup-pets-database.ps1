<#
.SYNOPSIS
  Creates the GuardianEye database and an app role on a local PostgreSQL, stores the connection string in
  Bitwarden Secrets Manager and its ID in .NET User Secrets, and applies the Pets Lens migrations.

.DESCRIPTION
  Prerequisite: PostgreSQL installed (winget install PostgreSQL.PostgreSQL.17) and its 'postgres' superuser
  password known. The superuser password is prompted for and used only for this run. A random password is
  generated for the 'guardianeye' app role. The connection string is placed on the clipboard for entry into
  Bitwarden Secrets Manager; it is never printed or stored in User Secrets. Safe to re-run.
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
if (-not (Get-Command bws -ErrorAction SilentlyContinue)) { throw "bws not found on PATH. Install the Bitwarden Secrets Manager CLI first." }
if (-not $env:BWS_ACCESS_TOKEN) { throw "BWS_ACCESS_TOKEN is not set in this PowerShell session. Start a new terminal after configuring it." }

$secure = Read-Host "Password for the PostgreSQL 'postgres' superuser" -AsSecureString
$superPw = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))

function Invoke-Psql([string]$db, [string]$sql) {
  $env:PGPASSWORD = $superPw
  try { & $psql -h $PgHost -p $PgPort -U postgres -d $db -v ON_ERROR_STOP=1 -tA -c $sql }
  finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
  if ($LASTEXITCODE -ne 0) { throw "psql failed" }
}

# Reuse a configured secret ID or migrate a legacy connection string from User Secrets.
$userSecrets = dotnet user-secrets list --project $project 2>$null
$secretIdLine = $userSecrets | Where-Object { $_ -like 'GuardianEye:Database:ConnectionStringSecretId = *' } | Select-Object -First 1
$legacyLine = $userSecrets | Where-Object { $_ -like 'GuardianEye:Database:ConnectionString = *' } | Select-Object -First 1

if ($env:GuardianEye__Database__ConnectionStringSecretId) {
  Write-Host "Bitwarden database secret ID already configured (environment variable); leaving it unchanged."
  $connectionStringSecretId = $env:GuardianEye__Database__ConnectionStringSecretId
} elseif ($secretIdLine) {
  Write-Host "Bitwarden database secret ID already configured; leaving it unchanged."
  $connectionStringSecretId = ($secretIdLine -split ' = ', 2)[1]
} elseif ($legacyLine) {
  Write-Host "Migrating the existing User Secrets connection string to Bitwarden Secrets Manager."
  $cs = ($legacyLine -split ' = ', 2)[1]
} else {
  $bytes = New-Object byte[] 24
  [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
  $appPw = [Convert]::ToBase64String($bytes).Replace("+","A").Replace("/","B").Replace("=","")

  $roleExists = Invoke-Psql "postgres" "SELECT 1 FROM pg_roles WHERE rolname='guardianeye'"
  if ($roleExists) { Invoke-Psql "postgres" "ALTER ROLE guardianeye WITH LOGIN PASSWORD '$appPw' NOSUPERUSER NOBYPASSRLS" | Out-Null }
  else             { Invoke-Psql "postgres" "CREATE ROLE guardianeye WITH LOGIN PASSWORD '$appPw' NOSUPERUSER NOBYPASSRLS" | Out-Null }

  $cs = "Host=$PgHost;Port=$PgPort;Database=guardianeye;Username=guardianeye;Password=$appPw"
}

# RLS policies must apply to the application role, including when it owns the tables.
Invoke-Psql "postgres" "ALTER ROLE guardianeye NOSUPERUSER NOBYPASSRLS" | Out-Null

$dbExists = Invoke-Psql "postgres" "SELECT 1 FROM pg_database WHERE datname='guardianeye'"
if (-not $dbExists) { Invoke-Psql "postgres" "CREATE DATABASE guardianeye OWNER guardianeye" | Out-Null }

dotnet user-secrets set "GuardianEye:HouseholdName" $HouseholdName --project $project | Out-Null

function Get-VaultConnectionString([string]$id) {
  $out = & bws secret get $id 2>$null | Out-String
  if ($LASTEXITCODE -ne 0) { return $null }
  try { return [string](($out | ConvertFrom-Json).value) } catch { return $null }
}

if (-not $connectionStringSecretId) {
  Set-Clipboard -Value $cs
  try {
    Write-Host "The database connection string is on the clipboard. Create a secret named GuardianEye:Database:ConnectionString in the GuardianEye Bitwarden project and paste it as the value."
    Write-Host "Copy the new secret's ID, then enter it here."
    $connectionStringSecretId = Read-Host "Bitwarden secret ID"
    if ($connectionStringSecretId -notmatch '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$') { throw "Invalid Bitwarden secret ID." }
    # Read the secret back before saving the id, so a wrong id (for example the project id) can never replace a working connection string.
    $vaultValue = Get-VaultConnectionString $connectionStringSecretId
    if (-not $vaultValue) { throw "Could not read secret '$connectionStringSecretId' from Bitwarden Secrets Manager. Nothing was changed." }
    if ($vaultValue -ne $cs) { throw "The Bitwarden secret '$connectionStringSecretId' does not hold this database's connection string. Nothing was changed." }
    # The id is not a secret, so it lives in one user-level environment variable that every Lens and the gateway read.
    [Environment]::SetEnvironmentVariable('GuardianEye__Database__ConnectionStringSecretId', $connectionStringSecretId, 'User')
    $env:GuardianEye__Database__ConnectionStringSecretId = $connectionStringSecretId
  } finally {
    Set-Clipboard -Value ""
  }
}

# Remove the legacy plaintext copy only after the vault copy has been read back and found usable.
if ($legacyLine) {
  $check = Get-VaultConnectionString $connectionStringSecretId
  if (-not $check) { throw "Could not read the Bitwarden secret '$connectionStringSecretId'. The User Secrets connection string was kept." }
  dotnet user-secrets remove "GuardianEye:Database:ConnectionString" --project $project | Out-Null
}

Write-Host "Applying migrations..."
dotnet run --project $project -- --migrate
if ($LASTEXITCODE -ne 0) { throw "Migration failed" }
Write-Host "Done. The Pets Lens database is ready." -ForegroundColor Green
