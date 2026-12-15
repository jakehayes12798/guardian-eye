<#
.SYNOPSIS
  Applies migrations and republishes the gateway and local Lenses.
.DESCRIPTION
  Run from an ELEVATED PowerShell prompt with BWS_ACCESS_TOKEN set (the host's token: it reads the database secret) and the gateway's own
  Secrets Manager token available (-GatewayBwsAccessToken, or GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN). The gateway installer needs both.
  A full run checks the gateway configuration and builds the solution before stopping anything.
  The migrator uses the same database secret id as the installer (Gateway User Secrets, then
  environment, then Pets User Secrets). Direct connection-string overrides are rejected.
  Before asking for the postgres password or stopping anything, the script prompts for missing
  BWS secret/project IDs used by the configured Gateway integrations and saves them to Gateway
  User Secrets. Use -RepromptAllSecrets to replace every applicable ID interactively.
  It then stops the gateway and local Lenses, applies core, pets, health and finance migrations,
  publishes and restarts the gateway with refreshed database grants, then replaces the local Lens builds.
  A Lens publish failure after migrations leaves the gateway available.
  A migration failure stops the release before publishing. Inspect and repair the database before
  restarting the old service: some schemas may already have migrated.
  Stopped Lenses are not restarted here: Claude Code starts them again when you reconnect with /mcp (or restart Claude).
  It prints product versions when output folders are specified; otherwise the component publishers
  use their configured defaults and report their publish locations.
  The Bills Lens has no publish script yet, so it is not covered.
.PARAMETER SkipGateway
  Republish only the Lenses. Partial runs do not apply migrations.
.PARAMETER SkipLenses
  Republish only the gateway. Partial runs do not apply migrations.
.PARAMETER RepromptAllSecrets
  Prompt for every applicable Gateway BWS secret/project ID, including IDs already set.
.PARAMETER GatewayBwsAccessToken
  Passed to install-gateway-service.ps1: the access token (a SecureString) of the gateway's own Secrets Manager machine account.
.PARAMETER UseHostBwsToken
  Passed to install-gateway-service.ps1: transitional escape hatch that runs the gateway on the host's broad token. Warns on every run.
#>
[CmdletBinding()]
param(
    [switch]$SkipGateway, [switch]$SkipLenses, [switch]$RepromptAllSecrets,
    [securestring]$GatewayBwsAccessToken,
    [switch]$UseHostBwsToken,
    [string]$InstallDir,
    [string]$ConfigDir,
    [string]$LogDir,
    [string]$DocumentRoot,
    [string]$PetsLensDir,
    [string]$HealthLensDir
)

$ErrorActionPreference = 'Stop'
if ($SkipGateway -and $SkipLenses) { throw 'Choose at least one component to republish.' }
if ($SkipGateway -and $RepromptAllSecrets) { throw '-RepromptAllSecrets requires a Gateway republish; remove -SkipGateway to update Gateway User Secrets.' }

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this from an elevated (Run as administrator) PowerShell prompt.' }

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }
# The migrator and the installer read the database secret with the host token. Load a token saved with Save-HostBwsToken when the variable is not set.
. (Join-Path $PSScriptRoot 'host-bws-token.ps1')
[void](Import-HostBwsToken)

$fullRelease = -not $SkipGateway -and -not $SkipLenses
$gatewayInstaller = Join-Path $PSScriptRoot 'install-gateway-service.ps1'
# Forward only the folders the caller chose. The installer treats a passed -DocumentRoot as an override of the
# GuardianEye:Documents:Root User Secret, so passing the default here would silently replace that secret.
$gatewayPathArgs = @{}
foreach ($name in 'InstallDir', 'ConfigDir', 'LogDir', 'DocumentRoot') {
    if ($PSBoundParameters.ContainsKey($name)) { $gatewayPathArgs[$name] = $PSBoundParameters[$name] }
}

# Forward the gateway's Secrets Manager credential choice. Nothing is forwarded unless the caller chose it, so the installer's own rules apply.
if ($PSBoundParameters.ContainsKey('GatewayBwsAccessToken')) { $gatewayPathArgs['GatewayBwsAccessToken'] = $GatewayBwsAccessToken }
if ($UseHostBwsToken) { $gatewayPathArgs['UseHostBwsToken'] = $true }

$repo = Split-Path -Parent $PSScriptRoot
$gatewayProject = Join-Path $repo 'GuardianEye.Gateway'
$gatewaySecrets = @{}
$databaseSecretId = $null
if (-not $SkipGateway) {
    # Load and prompt before requesting the postgres password, running migrations, or stopping processes.
    . (Join-Path $PSScriptRoot 'gateway-secret-prompts.ps1')
    $gatewaySecrets = Read-GatewayUserSecrets -ProjectPath $gatewayProject
    if ($fullRelease -and ($gatewaySecrets.ContainsKey('GuardianEye:Database:ConnectionString') -or $env:GuardianEye__Database__ConnectionString)) {
        throw 'A direct database connection string could point the migrator at a different database than the gateway installer. Remove that override before a full release. Nothing was stopped.'
    }

    if ($gatewaySecrets.Keys -like 'GuardianEye:Epic:*') {
        throw 'Gateway User Secrets still contain positional portal settings. Run scripts/convert-health-system-secrets.ps1 before republishing.'
    }

    Write-Step 'Checking Gateway BWS secret and project IDs'
    Set-GatewayBwsIdentifiers -Secrets $gatewaySecrets -Project $gatewayProject -RepromptAll:$RepromptAllSecrets
    $databaseSecretId = $gatewaySecrets['GuardianEye:Database:ConnectionStringSecretId']

    # Preserve the existing migration fallback in case a future requirement does not add a Gateway setting.
    if (-not $databaseSecretId) { $databaseSecretId = $env:GuardianEye__Database__ConnectionStringSecretId }
    if (-not $databaseSecretId) {
        foreach ($line in (& dotnet user-secrets list --project (Join-Path $repo 'GuardianEye.Lens.Pets') 2>$null)) {
            if ($line -match '^GuardianEye:Database:ConnectionStringSecretId = (?<id>.*)$') { $databaseSecretId = $Matches.id; break }
        }
    }
}

# Ask for the postgres admin password only after configuration prompts have completed.
$adminPassword = $null
if (-not $SkipGateway) { $adminPassword = Read-Host "Password for the Postgres superuser 'postgres' (used only to create the gateway role; not stored)" -AsSecureString }

if ($fullRelease) {
    Write-Step 'Checking gateway prerequisites'
    & $gatewayInstaller -DryRun @gatewayPathArgs
    if ($LASTEXITCODE -ne 0) { throw 'Gateway prerequisite check failed. Nothing was stopped.' }
    $psql = Get-Command psql -ErrorAction SilentlyContinue
    if (-not $psql) { $psql = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if (-not $psql) { throw 'psql.exe was not found. Nothing was stopped.' }

    if (-not $databaseSecretId) { throw 'No database secret ID was found for migrations. Set GuardianEye:Database:ConnectionStringSecretId in Gateway User Secrets, or configure the supported environment/Pets fallback. Nothing was stopped.' }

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

if (-not $SkipGateway) {
    Write-Step 'Publishing and restarting the gateway'
    & $gatewayInstaller -PostgresAdminPassword $adminPassword @gatewayPathArgs
    if ($LASTEXITCODE -ne 0) { throw 'Gateway install or health check failed.' }
}

if (-not $SkipLenses) {
    Write-Step 'Publishing the Pets Lens'
    $petsLensArgs = @{}
    if ($PSBoundParameters.ContainsKey('PetsLensDir')) { $petsLensArgs['Output'] = $PetsLensDir }
    & (Join-Path $PSScriptRoot 'publish-pets-lens.ps1') @petsLensArgs
    Write-Step 'Publishing the Health Lens'
    $healthLensArgs = @{}
    if ($PSBoundParameters.ContainsKey('HealthLensDir')) { $healthLensArgs['Output'] = $HealthLensDir }
    & (Join-Path $PSScriptRoot 'publish-health-lens.ps1') @healthLensArgs
}

Write-Step 'Published builds'
foreach ($build in @(@('Pets Lens', 'pets-lens', 'GuardianEye.Lens.Pets.dll', $SkipLenses), @('Health Lens', 'health-lens', 'GuardianEye.Lens.Health.dll', $SkipLenses), @('Gateway', 'gateway', 'GuardianEye.Gateway.dll', $SkipGateway))) {
    if ($build[3]) { continue }
    $componentDir = switch ($build[1]) {
        'pets-lens' { if ($PSBoundParameters.ContainsKey('PetsLensDir')) { $PetsLensDir } }
        'health-lens' { if ($PSBoundParameters.ContainsKey('HealthLensDir')) { $HealthLensDir } }
        'gateway' { if ($PSBoundParameters.ContainsKey('InstallDir')) { $InstallDir } }
    }
    if (-not $componentDir) {
        Write-Host "  $($build[0]): output path was not overridden; see the publisher output above."
        continue
    }
    $dll = Join-Path $componentDir $build[2]
    if (Test-Path $dll) { Write-Host ("  {0}: {1}" -f $build[0], (Get-Item $dll).VersionInfo.ProductVersion) }
    else { Write-Warning "$($build[0]): $dll not found." }
}

Write-Host 'Done. Reconnect the Lenses in Claude Code with /mcp, then check the versions above match.' -ForegroundColor Green
