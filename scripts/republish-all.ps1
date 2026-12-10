<#
.SYNOPSIS
  Applies migrations and republishes the gateway and local Pets and Health Lenses.
.DESCRIPTION
  Run from an ELEVATED PowerShell prompt with BWS_ACCESS_TOKEN set (the gateway installer needs both, and asks for the postgres password, which this script now asks for first, before anything is stopped).
  A full run checks the gateway configuration and builds the solution before stopping anything.
  The migrator uses the same database secret id as the installer (Gateway User Secrets, then
  environment, then Pets User Secrets). Direct connection-string overrides are rejected.
  It then stops the gateway and local Lenses, applies core, pets, health and finance migrations,
  publishes the local Lenses, and runs install-gateway-service.ps1 to publish the gateway,
  refresh its database grants, and restart the service.
  A migration failure stops the release before publishing. Inspect and repair the database before
  restarting the old service: some schemas may already have migrated.
  Stopped Lenses are not restarted here: Claude Code starts them again when you reconnect with /mcp (or restart Claude).
  It ends by printing the product version of each published build.
  The Bills Lens has no publish script yet, so it is not covered.
.PARAMETER SkipGateway
  Republish only the Lenses. Partial runs do not apply migrations.
.PARAMETER SkipLenses
  Republish only the gateway. Partial runs do not apply migrations.
#>
[CmdletBinding()]
param(
    [switch]$SkipGateway, [switch]$SkipLenses,
    [string]$InstallDir = 'C:\Dev\guardianeye\gateway',
    [string]$ConfigDir = 'C:\ProgramData\GuardianEye',
    [string]$LogDir = 'C:\Dev\logs',
    [string]$DocumentRoot = 'C:\Dev\guardianeye-documents',
    [string]$PetsLensDir = 'C:\Dev\guardianeye\pets-lens',
    [string]$HealthLensDir = 'C:\Dev\guardianeye\health-lens'
)

$ErrorActionPreference = 'Stop'
if ($SkipGateway -and $SkipLenses) { throw 'Choose at least one component to republish.' }

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this from an elevated (Run as administrator) PowerShell prompt.' }

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

# Ask for the postgres admin password first (only when the gateway installer will run), so the rest runs unattended.
$adminPassword = $null
if (-not $SkipGateway) { $adminPassword = Read-Host "Password for the Postgres superuser 'postgres' (used only to create the gateway role; not stored)" -AsSecureString }

$fullRelease = -not $SkipGateway -and -not $SkipLenses
$gatewayInstaller = Join-Path $PSScriptRoot 'install-gateway-service.ps1'
# Forward only the folders the caller chose. The installer treats a passed -DocumentRoot as an override of the
# GuardianEye:Documents:Root User Secret, so passing the default here would silently replace that secret.
$gatewayPathArgs = @{}
foreach ($name in 'InstallDir', 'ConfigDir', 'LogDir', 'DocumentRoot') {
    if ($PSBoundParameters.ContainsKey($name)) { $gatewayPathArgs[$name] = $PSBoundParameters[$name] }
}

if ($fullRelease) {
    Write-Step 'Checking gateway prerequisites'
    & $gatewayInstaller -DryRun @gatewayPathArgs
    if ($LASTEXITCODE -ne 0) { throw 'Gateway prerequisite check failed. Nothing was stopped.' }
    $psql = Get-Command psql -ErrorAction SilentlyContinue
    if (-not $psql) { $psql = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if (-not $psql) { throw 'psql.exe was not found. Nothing was stopped.' }

    $repo = Split-Path -Parent $PSScriptRoot
    $gatewayProject = Join-Path $repo 'GuardianEye.Gateway'
    $gatewaySecretId = $null
    $gatewayDirectConnection = $false
    foreach ($line in (& dotnet user-secrets list --project $gatewayProject)) {
        if ($line -match '^GuardianEye:Database:ConnectionStringSecretId = (?<id>.*)$') { $gatewaySecretId = $Matches.id }
        if ($line -match '^GuardianEye:Database:ConnectionString = ') { $gatewayDirectConnection = $true }
    }
    if ($gatewayDirectConnection -or $env:GuardianEye__Database__ConnectionString) {
        throw 'A direct database connection string could point the migrator at a different database than the gateway installer. Remove that override before a full release. Nothing was stopped.'
    }
    $databaseSecretId = $gatewaySecretId
    if (-not $databaseSecretId) { $databaseSecretId = $env:GuardianEye__Database__ConnectionStringSecretId }
    if (-not $databaseSecretId) {
        foreach ($line in (& dotnet user-secrets list --project (Join-Path $repo 'GuardianEye.Lens.Pets'))) {
            if ($line -match '^GuardianEye:Database:ConnectionStringSecretId = (?<id>.*)$') { $databaseSecretId = $Matches.id; break }
        }
    }
    if (-not $databaseSecretId) { throw 'No database secret id was found for migrations. Nothing was stopped.' }

    Write-Step 'Building the release before stopping services'
    & dotnet build (Join-Path $repo 'GuardianEye.slnx') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed. Nothing was stopped.' }
}

$targets = @()
if (-not $SkipLenses) { $targets += 'GuardianEye.Lens.Pets', 'GuardianEye.Lens.Health' }

if ($targets.Count -gt 0) {
    Write-Step 'Stopping running Lens processes'
    foreach ($process in (Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine })) {
        foreach ($name in $targets) {
            if ($process.CommandLine -match [regex]::Escape($name)) {
                Write-Host "  stopping $($process.Name) ($($process.ProcessId)): $name"
                Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
                break
            }
        }
    }
}

if ($fullRelease) {
    Write-Step 'Stopping the gateway before migrations'
    if (Get-Service GuardianEyeGateway -ErrorAction SilentlyContinue) { Stop-Service GuardianEyeGateway }
    Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match 'GuardianEye\.Gateway' -and $_.ProcessId -ne $PID } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2

    Write-Step 'Applying core, pets, health and finance migrations'
    $previousSecretId = $env:GuardianEye__Database__ConnectionStringSecretId
    $previousLogPath = $env:GuardianEye__Logging__FilePath
    $previousDocumentRoot = $env:GuardianEye__Documents__Root
    try {
        $env:GuardianEye__Database__ConnectionStringSecretId = $databaseSecretId
        if ($PSBoundParameters.ContainsKey('LogDir')) { $env:GuardianEye__Logging__FilePath = Join-Path $LogDir 'guardianeye-gateway.log' }
        if ($PSBoundParameters.ContainsKey('DocumentRoot')) { $env:GuardianEye__Documents__Root = $DocumentRoot }
        & dotnet run --project $gatewayProject -c Release --no-build -- --migrate
        if ($LASTEXITCODE -ne 0) {
            throw 'Migration failed. Nothing was published or restarted. Inspect the database before restarting the gateway; some schemas may already have migrated.'
        }
    } finally {
        if ($previousSecretId) { $env:GuardianEye__Database__ConnectionStringSecretId = $previousSecretId }
        else { Remove-Item Env:GuardianEye__Database__ConnectionStringSecretId -ErrorAction SilentlyContinue }
        if ($previousLogPath) { $env:GuardianEye__Logging__FilePath = $previousLogPath }
        else { Remove-Item Env:GuardianEye__Logging__FilePath -ErrorAction SilentlyContinue }
        if ($previousDocumentRoot) { $env:GuardianEye__Documents__Root = $previousDocumentRoot }
        else { Remove-Item Env:GuardianEye__Documents__Root -ErrorAction SilentlyContinue }
    }
} elseif (-not $SkipLenses) {
    Start-Sleep -Seconds 2
}

if (-not $SkipLenses) {
    Write-Step 'Publishing the Pets Lens'
    & (Join-Path $PSScriptRoot 'publish-pets-lens.ps1') -Output $PetsLensDir
    Write-Step 'Publishing the Health Lens'
    & (Join-Path $PSScriptRoot 'publish-health-lens.ps1') -Output $HealthLensDir
}

if (-not $SkipGateway) {
    Write-Step 'Publishing and restarting the gateway'
    & $gatewayInstaller -PostgresAdminPassword $adminPassword @gatewayPathArgs
    if ($LASTEXITCODE -ne 0) { throw 'Gateway install or health check failed.' }
}

Write-Step 'Published builds'
foreach ($build in @(@('Pets Lens', 'pets-lens', 'GuardianEye.Lens.Pets.dll', $SkipLenses), @('Health Lens', 'health-lens', 'GuardianEye.Lens.Health.dll', $SkipLenses), @('Gateway', 'gateway', 'GuardianEye.Gateway.dll', $SkipGateway))) {
    if ($build[3]) { continue }
    $componentDir = switch ($build[1]) {
        'pets-lens' { $PetsLensDir }
        'health-lens' { $HealthLensDir }
        'gateway' { $InstallDir }
    }
    $dll = Join-Path $componentDir $build[2]
    if (Test-Path $dll) { Write-Host ("  {0}: {1}" -f $build[0], (Get-Item $dll).VersionInfo.ProductVersion) }
    else { Write-Warning "$($build[0]): $dll not found." }
}

Write-Host 'Done. Reconnect the Lenses in Claude Code with /mcp, then check the versions above match.' -ForegroundColor Green
