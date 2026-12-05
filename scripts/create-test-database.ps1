<#
.SYNOPSIS
  Creates the scratch database 'guardianeye_test' (owned by the app role) that GuardianEye.Tests runs against,
  and optionally runs the tests.

.DESCRIPTION
  The tests create people, grants and audit rows, and the audit tables are append-only, so they must never run
  against the real database. This script is safe to re-run; it only creates the scratch database if it is missing.
  It asks for the PostgreSQL superuser password once and does not store it. Works in Windows PowerShell 5.1 and 7.
#>
[CmdletBinding()]
param(
    [string]$PostgresAdmin = 'postgres',
    [string]$PgBin = 'C:\Program Files\PostgreSQL\17\bin',
    [string]$TestDb = 'guardianeye_test',
    [switch]$Run
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSCommandPath)

$line = & dotnet user-secrets list --project (Join-Path $repo 'GuardianEye.Lens.Pets') 2>$null | Where-Object { $_ -like 'GuardianEye:Database:ConnectionString*' }
if (-not $line) { throw 'No GuardianEye:Database:ConnectionString in the Pets Lens User Secrets.' }
$cs = ($line -split ' = ', 2)[1]
$parts = @{}
foreach ($kv in $cs -split ';') { if ($kv -match '^\s*([^=]+)=(.*)$') { $parts[$matches[1].Trim()] = $matches[2] } }
$appUser = $parts['Username']

$secure = Read-Host "Password for PostgreSQL user '$PostgresAdmin' (used once, not stored)" -AsSecureString
$ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try { $env:PGPASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
try {
    $exists = & "$PgBin\psql.exe" -h localhost -U $PostgresAdmin -d postgres -tAc "select 1 from pg_database where datname = '$TestDb'"
    if ($LASTEXITCODE -ne 0) { throw 'Could not connect as the superuser.' }
    if (-not $exists) {
        & "$PgBin\psql.exe" -h localhost -U $PostgresAdmin -d postgres -v ON_ERROR_STOP=1 -c "create database $TestDb owner $appUser" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not create the scratch database.' }
        Write-Host "Created scratch database '$TestDb'."
    } else { Write-Host "Scratch database '$TestDb' already exists." }
} finally { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue }

if ($Run) {
    $parts['Database'] = $TestDb
    $env:GUARDIANEYE_TEST_DB = ($parts.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ';'
    try { & dotnet test (Join-Path $repo 'GuardianEye.Tests') } finally { Remove-Item Env:\GUARDIANEYE_TEST_DB -ErrorAction SilentlyContinue }
} else {
    Write-Host "Run the tests with: .\scripts\create-test-database.ps1 -Run   (or set GUARDIANEYE_TEST_DB to a connection string for '$TestDb')"
}
