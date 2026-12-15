<#
.SYNOPSIS
  Proves the installed gateway's own Secrets Manager token can read the secrets the gateway needs and cannot reach anything outside the gateway
  project (Issue #146). DRAFT: review before running. Prints pass or fail per check, never a secret's value or a token.

.DESCRIPTION
  Run from an ELEVATED PowerShell prompt as the Windows user that installed the gateway. It runs the installed gateway with --verify-secrets-access
  against the installed settings file, so it tests the token and the secret ids the service really uses, and runs bws as that token (never the host's).
  With BWS_ACCESS_TOKEN set (the host's broad token), it also confirms the "outside" secret exists, so a refusal means something.
  Checks: the gateway token is not the host token; it sees exactly one project; it reads every secret the gateway is configured with, and each is in
  the gateway project; it is refused a secret in another project (by default the database connection secret).
  Exit code 0 means every check passed.

.PARAMETER InstallDir
  Where the gateway is published (default C:\Dev\guardianeye\gateway).
.PARAMETER ConfigDir
  Where gateway.settings.json lives (default C:\ProgramData\GuardianEye).
.PARAMETER OutsideSecretId
  The id of a secret in a DIFFERENT project that the gateway token must be refused. Default: the database connection secret
  (GuardianEye__Database__ConnectionStringSecretId), which belongs outside the gateway project.
.PARAMETER OutsideProjectId
  The id of a project the gateway must not be able to write to. Needed with -CheckWrite.
.PARAMETER CheckSecretId
  More secret ids the gateway must be able to read: the per-connection secrets the database refers to. -IncludeConnectionSecrets finds them for you.
.PARAMETER IncludeConnectionSecrets
  Reads the ids of the health refresh-token, health client-secret and Plaid access-token secrets from the database (ids only, never values) and checks each.
  Asks for the Postgres superuser password, which is used for this one query and not stored.
.PARAMETER CheckWrite
  Also creates one throwaway secret in the gateway project and deletes it, and (with -OutsideProjectId) confirms a write elsewhere is refused.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = 'C:\Dev\guardianeye\gateway',
    [string]$ConfigDir = 'C:\ProgramData\GuardianEye',
    [string]$OutsideSecretId,
    [string]$OutsideProjectId,
    [string[]]$CheckSecretId = @(),
    [switch]$IncludeConnectionSecrets,
    [string]$PostgresAdmin = 'postgres',
    [string]$PgHost = 'localhost',
    [int]$PgPort = 5432,
    [switch]$CheckWrite
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'host-bws-token.ps1')

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an elevated (Run as administrator) PowerShell prompt: the gateway settings file is readable only by SYSTEM, Administrators and the service.'
}
$exe = Join-Path $InstallDir 'GuardianEye.Gateway.exe'
if (-not (Test-Path $exe)) { throw "The gateway is not published at '$InstallDir' (no GuardianEye.Gateway.exe). Run scripts/install-gateway-service.ps1 first, or pass -InstallDir." }
$configFile = Join-Path $ConfigDir 'gateway.settings.json'
if (-not (Test-Path $configFile)) { throw "No gateway settings file at '$configFile'. Run scripts/install-gateway-service.ps1 first, or pass -ConfigDir." }
if (-not (Get-Command bws -ErrorAction SilentlyContinue)) { throw 'bws.exe is not on PATH. Install the Bitwarden Secrets Manager CLI and put it on the machine PATH, then run this again.' }

# The host token (if available) lets the check prove the outside secret exists. It is only compared with the gateway token, never written anywhere.
[void](Import-HostBwsToken)

$arguments = @('--verify-secrets-access')
if ($OutsideSecretId) { $arguments += '--outside-secret-id', $OutsideSecretId }
if ($OutsideProjectId) { $arguments += '--outside-project-id', $OutsideProjectId }
if ($CheckWrite) { $arguments += '--check-write' }

if ($IncludeConnectionSecrets) {
    $psqlCmd = Get-Command psql -ErrorAction SilentlyContinue
    $psql = if ($psqlCmd) { $psqlCmd.Source } else { Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName }
    if (-not $psql) { throw 'psql.exe was not found; add PostgreSQL''s bin folder to PATH, or leave out -IncludeConnectionSecrets and pass the ids with -CheckSecretId.' }
    $adminSecure = Read-Host "Password for the Postgres superuser '$PostgresAdmin' (used for one read-only query; not stored)" -AsSecureString
    $query = 'SELECT "RefreshTokenSecretId" FROM health.health_connection UNION SELECT "ClientSecretId" FROM health.health_connection WHERE "ClientSecretId" IS NOT NULL UNION SELECT "AccessTokenSecretId" FROM finance.plaid_item;'
    $env:PGPASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($adminSecure))
    try {
        $ids = @(& $psql -h $PgHost -p $PgPort -U $PostgresAdmin -d guardianeye -At -v ON_ERROR_STOP=1 -c $query)
        if ($LASTEXITCODE -ne 0) { throw "psql could not read the connection secret ids (exit code $LASTEXITCODE). Check the Postgres password, host and port, then run again." }
    } finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
    $CheckSecretId = @($CheckSecretId) + @($ids | Where-Object { $_ -and $_.Trim() } | ForEach-Object { $_.Trim() })
    Write-Host "Found $($ids.Count) connection secret id(s) in the database (ids only)."
}
foreach ($id in ($CheckSecretId | Where-Object { $_ } | Select-Object -Unique)) { $arguments += '--check-secret-id', $id }

$previous = $env:GUARDIANEYE_GATEWAY_CONFIG
try {
    $env:GUARDIANEYE_GATEWAY_CONFIG = $configFile
    & $exe @arguments
    $code = $LASTEXITCODE
} finally {
    if ($previous) { $env:GUARDIANEYE_GATEWAY_CONFIG = $previous } else { Remove-Item Env:GUARDIANEYE_GATEWAY_CONFIG -ErrorAction SilentlyContinue }
}
if ($code -eq 0) { Write-Host 'OK: the gateway token reads what the gateway needs and is refused everything checked outside its project.' -ForegroundColor Green }
else { Write-Warning "Verification did not pass (exit code $code). Each failed check above names the cause and the next step." }
exit $code
