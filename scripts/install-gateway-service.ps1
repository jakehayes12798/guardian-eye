<#
.SYNOPSIS
  Installs (or updates) the GuardianEye gateway as a Windows service that starts at boot, restarts itself after a
  crash, and runs as a limited virtual account instead of as you. DRAFT: review before running.

.DESCRIPTION
  Run from an ELEVATED PowerShell prompt (Windows PowerShell 5.1 or PowerShell 7), as the same Windows user whose User Secrets hold the gateway settings.
  What it does:
    1. Stops any hand-started gateway and the service, then publishes the gateway to -InstallDir (default C:\Dev\guardianeye\gateway).
    2. Reads the gateway's User Secrets and the shared database connection string from Bitwarden Secrets Manager (with the HOST's token, BWS_ACCESS_TOKEN, only to read that
       one secret), then writes the Gateway:* settings (never the dev signing key) to gateway.settings.json in -ConfigDir (default C:\ProgramData\GuardianEye), readable only
       by SYSTEM, Administrators and the service. When document encryption, Plaid or a health portal is configured, the file also carries the GATEWAY'S OWN Secrets Manager
       token (a separate machine account limited to the gateway project): -GatewayBwsAccessToken or GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN. The host's broad token is never
       written there, and the installer refuses to run without a gateway token instead of falling back to it (see -UseHostBwsToken).
    3. Creates a least-privilege Postgres role (guardianeye_gateway): it can read, insert and update, but cannot
       delete (except pet aliases), cannot change the schema, and can only append to the change log. A new random
       password goes into the settings file and nowhere else. The Pets Lens you run locally keeps its own connection.
    4. Creates the service 'GuardianEyeGateway' (delayed auto-start, depends on PostgreSQL, restarts on failure)
       running as NT SERVICE\GuardianEyeGateway, and grants that account only the folder access it needs.
    5. Starts it and checks /healthz.
  Folder options: -InstallDir, -ConfigDir, -LogDir (default C:\Dev\logs) and -DocumentRoot (default C:\Dev\guardianeye-documents; a
  passed value overrides the GuardianEye:Documents:Root User Secret). Re-run it after changing gateway code or User Secrets (for example to add a user); use -SkipPublish if only the
  settings changed. Nothing in it opens the gateway to the network: it stays on 127.0.0.1, reached through Funnel.

.PARAMETER PostgresAdmin
  A Postgres superuser (default 'postgres') used only to create the gateway role. The script asks for its password
  once, first thing, so the rest runs unattended, and does not store it. The application's own login cannot create roles, by design.
.PARAMETER PostgresAdminPassword
  Optional. Supplied by republish-all.ps1 so it can ask once at the start of a release; when omitted the script asks.
.PARAMETER GatewayBwsAccessToken
  The access token of the gateway's own Secrets Manager machine account, as a SecureString (for example: Read-Host 'Gateway token' -AsSecureString).
  Alternative: set GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN in the elevated session. Needed whenever document encryption, Plaid or a health portal is configured.
  It must not be the same as BWS_ACCESS_TOKEN. To rotate it, run again with -SkipPublish and the new token.
.PARAMETER UseHostBwsToken
  Transitional escape hatch: copy the host's broad BWS_ACCESS_TOKEN into the gateway settings instead of a gateway token. Warns on every run. Not recommended: a
  compromised gateway could then read every secret in the Secrets Manager project the host token reaches.
.PARAMETER DryRun
  Reads the secrets and shows which settings it would write (values hidden), changing nothing. Needs no elevation.
.PARAMETER SkipPublish
  Reuse the already-published files.
.PARAMETER Uninstall
  Stops and removes the service. Leaves the settings file, the Postgres role and the published files in place.
#>
[CmdletBinding()]
param(
    [switch]$DryRun, [switch]$SkipPublish, [switch]$Uninstall,
    [string]$PostgresAdmin = 'postgres',
    [securestring]$PostgresAdminPassword,
    [securestring]$GatewayBwsAccessToken,
    [switch]$UseHostBwsToken,
    [string]$InstallDir = 'C:\Dev\guardianeye\gateway',
    [string]$ConfigDir = 'C:\ProgramData\GuardianEye',
    [string]$LogDir = 'C:\Dev\logs',
    [string]$DocumentRoot = 'C:\Dev\guardianeye-documents'
)

$ErrorActionPreference = 'Stop'

$ServiceName   = 'GuardianEyeGateway'
$ServiceAcct   = "NT SERVICE\$ServiceName"
$InteractiveAcct = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$ConfigFile    = Join-Path $ConfigDir 'gateway.settings.json'
$DbRole        = 'guardianeye_gateway'
$RepoRoot      = Split-Path -Parent $PSScriptRoot
$Project       = Join-Path $RepoRoot 'GuardianEye.Gateway'
$HealthUrl     = 'http://127.0.0.1:5180/healthz'
. (Join-Path $PSScriptRoot 'set-private-folder-acl.ps1')
. (Join-Path $PSScriptRoot 'gateway-bws-token.ps1')
. (Join-Path $PSScriptRoot 'host-bws-token.ps1')

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not $DryRun -and -not (Test-Admin)) { throw 'Run this from an elevated (Run as administrator) PowerShell prompt, or use -DryRun.' }

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd) { $dotnet = $dotnetCmd.Source } else { $dotnet = $null }
if (-not $dotnet -and (Test-Path 'C:\Program Files\dotnet\dotnet.exe')) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
if (-not $dotnet) { throw 'dotnet was not found on PATH.' }

# --== Uninstall ==-- #
if ($Uninstall) {
    if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
        Stop-Service $ServiceName -ErrorAction SilentlyContinue
        sc.exe delete $ServiceName | Out-Null
        Write-Host "Service removed. Left in place: $ConfigFile, the '$DbRole' Postgres role, and $InstallDir."
    } else { Write-Host 'Service is not installed.' }
    return
}

# --== Ask for the Postgres admin password up front, so the rest runs unattended ==-- #
if (-not $DryRun) {
    $adminSecure = $PostgresAdminPassword
    if (-not $adminSecure) { $adminSecure = Read-Host "Password for the Postgres superuser '$PostgresAdmin' (used only to create the role; not stored)" -AsSecureString }
}

# --== Read the gateway's User Secrets ==-- #
Write-Step 'Reading the gateway settings from User Secrets'
$secrets = @{}
foreach ($line in (& $dotnet user-secrets list --project $Project)) {
    if ($line -match '^(?<k>.+?) = (?<v>.*)$') { $secrets[$Matches.k] = $Matches.v }
}
if ($secrets.Count -eq 0) { throw 'No User Secrets found. Run this as the same Windows user that set them (elevated), not a different admin account.' }

if ($secrets.Keys | Where-Object { $_ -like 'GuardianEye:Epic:*' }) {
    throw 'Gateway User Secrets still contain positional portal settings. Run scripts/convert-health-system-secrets.ps1 before installing.'
}

$connectionStringSecretId = $secrets['GuardianEye:Database:ConnectionStringSecretId']
if (-not $connectionStringSecretId) { $connectionStringSecretId = $env:GuardianEye__Database__ConnectionStringSecretId }
if (-not $connectionStringSecretId) {
    $petsProject = Join-Path $RepoRoot 'GuardianEye.Lens.Pets'
    foreach ($line in (& $dotnet user-secrets list --project $petsProject)) {
        if ($line -match '^GuardianEye:Database:ConnectionStringSecretId = (?<v>.*)$') { $connectionStringSecretId = $Matches.v; break }
    }
}
if (-not $connectionStringSecretId) { throw "No database secret id: set the GuardianEye__Database__ConnectionStringSecretId environment variable (or GuardianEye:Database:ConnectionStringSecretId in the Gateway or Pets Lens User Secrets)." }
if (-not (Get-Command bws -ErrorAction SilentlyContinue)) { throw 'bws.exe is not on PATH.' }
# The host's own token (not the gateway's) reads the database connection secret, which is deliberately kept OUTSIDE the gateway project: the running gateway never reads it.
if (-not $env:BWS_ACCESS_TOKEN) { [void](Import-HostBwsToken) }
if (-not $env:BWS_ACCESS_TOKEN) { throw 'The host token is needed to read the database connection secret, and BWS_ACCESS_TOKEN is not set in this elevated session (nor saved with Save-HostBwsToken). Set it from your password manager, then run the installer again. It is used only to read that one secret and is not written to the gateway settings.' }
$bwsOutput = & bws secret get $connectionStringSecretId 2>$null | Out-String
if ($LASTEXITCODE -ne 0) { throw "Could not retrieve database secret '$connectionStringSecretId' from Bitwarden Secrets Manager." }
try { $adminConn = ($bwsOutput | ConvertFrom-Json).value } catch { throw 'Bitwarden returned an unreadable database secret response.' }
if (-not $adminConn) { throw "Bitwarden secret '$connectionStringSecretId' has no value." }
$conn = @{}
foreach ($part in ($adminConn -split ';')) { if ($part -match '^\s*(?<k>[^=]+?)\s*=\s*(?<v>.*)$') { $conn[$Matches.k.ToLower()] = $Matches.v } }
$dbHost = if ($conn['host']) { $conn['host'] } else { 'localhost' }; $dbPort = if ($conn['port']) { $conn['port'] } else { '5432' }; $dbName = $conn['database']; $dbUser = $conn['username']; $dbPass = $conn['password']
if (-not $dbName -or -not $dbUser -or -not $dbPass) { throw 'The connection string needs Database, Username and Password.' }

foreach ($required in 'Gateway:Authority', 'Gateway:Audience', 'Gateway:PublicUrl', 'Gateway:Users:0:Subject') {
    if (-not $secrets.ContainsKey($required)) { throw "Missing required secret '$required'." }
}
if ($secrets.ContainsKey('Gateway:DevSigningKey')) { Write-Warning 'Gateway:DevSigningKey is set in User Secrets; it is NOT copied to the service.' }
if ($secrets['Gateway:PublicUrl'] -notmatch '^https://') { throw 'Gateway:PublicUrl must be an https:// URL.' }

# Build the nested settings object (a:b:c keys become nested JSON objects; list indexes become "0", "1", ...).
function Set-Nested($root, [string]$path, $value) {
    $parts = $path -split ':'
    $node = $root
    for ($i = 0; $i -lt $parts.Count - 1; $i++) {
        if (-not $node.Contains($parts[$i])) { $node[$parts[$i]] = [ordered]@{} }
        $node = $node[$parts[$i]]
    }
    $node[$parts[-1]] = $value
}
# Which User Secrets the service receives. The health system keys let the gateway finish a sign-in started from chat (ADR-0019): ids and addresses only, never a secret's value.
$HealthSystemKeys = 'GuardianEye:HealthSystems:ClientId', 'GuardianEye:HealthSystems:ClientIdSecretId', 'GuardianEye:HealthSystems:ClientSecretId', 'GuardianEye:HealthSystems:RedirectUri', 'GuardianEye:HealthSystems:TokenProjectId'
function Test-Copied([string]$key) {
    $key -like 'Gateway:*' -or $key -like 'GuardianEye:Media:Immich:*' -or $key -in 'GuardianEye:Documents:Root', 'GuardianEye:Documents:EncryptionKeySecretId', 'GuardianEye:HouseholdName', 'GuardianEye:Logging:MinimumLevel', 'GuardianEye:Logging:FilePath' -or
        $key -in $HealthSystemKeys -or $key -like 'GuardianEye:HealthSystems:Systems:*' -or
        $key -like 'GuardianEye:Plaid:*' -or $key -like 'GuardianEye:Oracle:*'
}
$pwBytes = New-Object byte[] 32
$rng = [Security.Cryptography.RandomNumberGenerator]::Create(); $rng.GetBytes($pwBytes); $rng.Dispose()
$newPassword = -join ($pwBytes | ForEach-Object { '{0:x2}' -f $_ })
$settings = [ordered]@{}
foreach ($key in ($secrets.Keys | Sort-Object)) {
    if ($key -eq 'Gateway:DevSigningKey') { continue }
    # The Secrets Manager token comes only from the resolver below, never from User Secrets: a token copied here could be the host's broad one.
    if ($key -like '*:BwsAccessToken' -or $key -like 'GuardianEye:Secrets:*') {
        Write-Warning "User Secrets key '$key' holds a Secrets Manager token. It is NOT copied to the service; the gateway's token comes from -GatewayBwsAccessToken. Remove it with: dotnet user-secrets remove '$key' --project GuardianEye.Gateway"
        continue
    }
    if ((Test-Copied $key)) { Set-Nested $settings $key $secrets[$key] }
}
$documentsOn = -not [string]::IsNullOrWhiteSpace($secrets['GuardianEye:Documents:EncryptionKeySecretId'])
$hasHealthDefaultClient = $secrets.ContainsKey('GuardianEye:HealthSystems:ClientId') -or $secrets.ContainsKey('GuardianEye:HealthSystems:ClientIdSecretId')
. (Join-Path $PSScriptRoot 'gateway-secret-prompts.ps1')
$hasSystemClient = @(Get-ConfiguredHealthSystemSlugs -Secrets $secrets | Where-Object {
    $secrets["GuardianEye:HealthSystems:Systems:$($_):ClientId"] -or
        $secrets["GuardianEye:HealthSystems:Systems:$($_):ClientIdSecretId"]
}).Count -gt 0
$healthSystemsOn = (Test-GatewayHealthSystemsConfigured -Secrets $secrets) -and
    ($hasHealthDefaultClient -or $hasSystemClient) -and $secrets.ContainsKey('GuardianEye:HealthSystems:TokenProjectId')
$hasPlaidClient = $secrets.ContainsKey('GuardianEye:Plaid:ClientId') -or $secrets.ContainsKey('GuardianEye:Plaid:ClientIdSecretId')
$plaidOn = $hasPlaidClient -and $secrets.ContainsKey('GuardianEye:Plaid:ClientSecretSecretId') -and $secrets.ContainsKey('GuardianEye:Plaid:TokenProjectId')
# The gateway reads Secrets Manager through the bws CLI, which needs a machine-account token. A service has no user profile, so the token goes into the
# same locked-down settings file (SYSTEM, Administrators and the service account only) and the gateway hands it to bws. It is the GATEWAY'S OWN token for a
# machine account limited to the gateway project (docs/adr/0025-gateway-secrets-access.md); the resolver refuses to fall back to the host's broad token.
$gatewayToken = Resolve-GatewayBwsAccessToken -ParameterToken $GatewayBwsAccessToken -EnvironmentToken $env:GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN `
    -HostToken $env:BWS_ACCESS_TOKEN -UseHostToken:$UseHostBwsToken -Required ($documentsOn -or $plaidOn -or $healthSystemsOn)
if ($gatewayToken.Token) { Set-Nested $settings $script:GatewayBwsTokenSettingsKey $gatewayToken.Token }
if ($gatewayToken.Source -eq 'host') {
    Write-Warning 'The gateway will run on the HOST''s broad Secrets Manager token (-UseHostBwsToken). A compromise of the gateway process could read every secret that token reaches. Create the gateway machine account and re-run with -GatewayBwsAccessToken (docs/operations.md, ''Gateway secrets access'').'
}
Assert-NoHostTokenInSettings -Settings $settings -HostToken $env:BWS_ACCESS_TOKEN -AllowHostToken:($gatewayToken.Source -eq 'host')
if (($healthSystemsOn -or $plaidOn) -and -not (Get-Command bws -ErrorAction SilentlyContinue)) { Write-Warning 'bws.exe is not on PATH. The service needs it on the machine PATH (not only your user PATH).' }
Set-Nested $settings 'GuardianEye:Database:ConnectionString' "Host=$dbHost;Port=$dbPort;Database=$dbName;Username=$DbRole;Password=$newPassword"
$docRoot = if ($PSBoundParameters.ContainsKey('DocumentRoot')) { $DocumentRoot } elseif ($secrets['GuardianEye:Documents:Root']) { $secrets['GuardianEye:Documents:Root'] } else { $DocumentRoot }
Set-Nested $settings 'GuardianEye:Documents:Root' $docRoot
Set-Nested $settings 'GuardianEye:Logging:FilePath' (Join-Path $LogDir 'guardianeye-gateway.log')

if ($DryRun) {
    Write-Step 'DRY RUN: settings that would be written (values hidden unless harmless)'
    $show = @('Gateway:Authority', 'Gateway:Audience', 'Gateway:PublicUrl', 'Gateway:ListenUrl')
    foreach ($key in ($secrets.Keys | Sort-Object)) {
        if ($key -eq 'Gateway:DevSigningKey') { Write-Host "  (skipped) $key"; continue }
        if ((Test-Copied $key)) {
            $v = if ($key -in $show -or $key -like 'Gateway:Users:*:Name' -or $key -like 'Gateway:Users:*:Access') { $secrets[$key] } else { '(set)' }
            Write-Host "  $key = $v"
        }
    }
    Write-Host ("  $($script:GatewayBwsTokenSettingsKey) = " + $(if ($gatewayToken.Token) { "(gateway token from $($gatewayToken.Source); not the host token unless 'host')" } else { '(not needed: no document encryption, Plaid or health portal configured)' }))
    Write-Host "  GuardianEye:Database:ConnectionString = Host=$dbHost;Port=$dbPort;Database=$dbName;Username=$DbRole;Password=(new random)"
    $json = $settings | ConvertTo-Json -Depth 10
    Write-Host "JSON shape OK ($($json.Length) characters). Nothing was changed."
    return
}

# --== Stop anything holding the files or the port ==-- #
Write-Step 'Stopping the gateway (service and any hand-started copy)'
if (Get-Service $ServiceName -ErrorAction SilentlyContinue) { Stop-Service $ServiceName -ErrorAction SilentlyContinue }
Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match 'GuardianEye\.Gateway' -and $_.ProcessId -ne $PID } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Seconds 2

# --== Publish ==-- #
if (-not $SkipPublish) {
    Write-Step "Publishing the gateway to $InstallDir"
    # dotnet publish only overwrites a file when the new one is newer, so clear the old publish first or a stale dependency (such as an older database provider) survives.
    if (Test-Path (Join-Path $InstallDir 'GuardianEye.Gateway.exe')) { Get-ChildItem $InstallDir -Force | Remove-Item -Recurse -Force }
    & $dotnet publish $Project -c Release -o $InstallDir --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
}
if (-not (Test-Path (Join-Path $InstallDir 'GuardianEye.Gateway.exe'))) { throw "Nothing published at $InstallDir (run without -SkipPublish)." }

# --== Least-privilege Postgres role ==-- #
Write-Step "Creating or refreshing the '$DbRole' Postgres role"
$psqlCmd = Get-Command psql -ErrorAction SilentlyContinue
if ($psqlCmd) { $psql = $psqlCmd.Source } else { $psql = $null }
if (-not $psql) { $psql = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName }
if (-not $psql) { throw 'psql.exe was not found; add PostgreSQL''s bin folder to PATH.' }

$sql = @'
DO $$ BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '__ROLE__') THEN
    CREATE ROLE __ROLE__ LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
  END IF;
END $$;
ALTER ROLE __ROLE__ LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '__PASSWORD__';
GRANT CONNECT ON DATABASE "__DB__" TO __ROLE__;
GRANT USAGE ON SCHEMA core, pets, health, finance TO __ROLE__;
DO $$ DECLARE t record; BEGIN
  FOR t IN SELECT schemaname, tablename FROM pg_tables WHERE schemaname IN ('core', 'pets', 'health', 'finance') LOOP
    EXECUTE format('REVOKE ALL ON %I.%I FROM __ROLE__', t.schemaname, t.tablename);
    IF t.tablename LIKE '\_\_ef\_migrations%' THEN
      EXECUTE format('GRANT SELECT ON %I.%I TO __ROLE__', t.schemaname, t.tablename);
      CONTINUE;
    END IF;
    IF t.tablename IN ('change_log', 'grant_event', 'access_log', 'monitor_event', 'call_recording_audit') THEN
      EXECUTE format('GRANT SELECT, INSERT ON %I.%I TO __ROLE__', t.schemaname, t.tablename);
    ELSE
      EXECUTE format('GRANT SELECT, INSERT, UPDATE ON %I.%I TO __ROLE__', t.schemaname, t.tablename);
    END IF;
  END LOOP;
END $$;
GRANT DELETE ON pets.pet_alias TO __ROLE__;
GRANT DELETE ON finance.credit_report TO __ROLE__;
GRANT DELETE ON finance.liability TO __ROLE__;
GRANT DELETE ON core.call_recording TO __ROLE__;
'@
$sql = $sql.Replace('__ROLE__', $DbRole).Replace('__PASSWORD__', $newPassword).Replace('__DB__', $dbName)
$adminPlain = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($adminSecure))
$env:PGPASSWORD = $adminPlain
try {
    $sql | & $psql -h $dbHost -p $dbPort -U $PostgresAdmin -d $dbName -v ON_ERROR_STOP=1 -q -f - | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'psql failed to create or update the gateway role.' }
} finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue; $adminPlain = $null }

# --== Settings file (written before the ACLs are tightened; contains the new DB password) ==-- #
Write-Step "Writing $ConfigFile"
New-Item -ItemType Directory -Force $ConfigDir | Out-Null
# The service does not exist yet on a first install, so its account cannot be named here; it is granted after the service is created. The unelevated account gets no access: the file holds the gateway's secrets.
Set-GuardianEyePrivateFolderAcl -Path $ConfigDir
$settings | ConvertTo-Json -Depth 10 | Set-Content -Path $ConfigFile -Encoding utf8

# --== The service ==-- #
Write-Step "Creating or updating the '$ServiceName' service"
$pgService = Get-Service 'postgresql*' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Name
$binPath = "`"$InstallDir\GuardianEye.Gateway.exe`""
if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
    sc.exe config $ServiceName binPath= $binPath start= delayed-auto obj= $ServiceAcct | Out-Null
} else {
    sc.exe create $ServiceName binPath= $binPath start= delayed-auto obj= $ServiceAcct DisplayName= 'GuardianEye Gateway' | Out-Null
}
if ($LASTEXITCODE -ne 0) { throw 'Could not create or configure the service.' }
if ($pgService) { sc.exe config $ServiceName depend= $pgService | Out-Null }
sc.exe description $ServiceName 'GuardianEye MCP gateway (loopback only; exposed through Tailscale Funnel).' | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/60000 | Out-Null
New-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -PropertyType MultiString -Force `
    -Value @("GUARDIANEYE_GATEWAY_CONFIG=$ConfigFile", 'DOTNET_ENVIRONMENT=Production', 'ASPNETCORE_ENVIRONMENT=Production') | Out-Null

# --== Folder permissions for the service account only ==-- #
Write-Step 'Granting the service account its folder access'
New-Item -ItemType Directory -Force $LogDir | Out-Null
Set-GuardianEyePrivateFolderAcl -Path $ConfigDir -ServiceAccount $ServiceAcct -ServiceAccess R
Set-GuardianEyePrivateFolderAcl -Path $InstallDir -InteractiveAccount $InteractiveAcct -InteractiveAccess R -ServiceAccount $ServiceAcct -ServiceAccess RX
Set-GuardianEyePrivateFolderAcl -Path $LogDir -InteractiveAccount $InteractiveAcct -InteractiveAccess M -ServiceAccount $ServiceAcct -ServiceAccess M
if ($healthSystemsOn -and (Test-Path $docRoot)) {
    # A portal sign-in finished by the gateway imports the record: it writes the file to Pending, stores the original under health, and moves it to Processed.
    foreach ($sub in 'Pending', 'Processed', 'health') {
        $dir = Join-Path $docRoot $sub
        New-Item -ItemType Directory -Force $dir | Out-Null
    }
}
if (Test-Path $docRoot) {
    Set-GuardianEyePrivateFolderAcl -Path $docRoot -InteractiveAccount $InteractiveAcct -InteractiveAccess M -ServiceAccount $ServiceAcct -ServiceAccess R
    if ($healthSystemsOn) {
        foreach ($sub in 'Pending', 'Processed', 'health') {
            $dir = Join-Path $docRoot $sub
            Set-GuardianEyePrivateFolderAcl -Path $dir -InteractiveAccount $InteractiveAcct -InteractiveAccess M -ServiceAccount $ServiceAcct -ServiceAccess M
        }
    }
    # Call recordings: the local Lens imports them into this folder and the gateway deletes them when asked from the phone, so both accounts modify it.
    $recordings = Join-Path $docRoot 'recordings'
    New-Item -ItemType Directory -Force $recordings | Out-Null
    Set-GuardianEyePrivateFolderAcl -Path $recordings -InteractiveAccount $InteractiveAcct -InteractiveAccess M -ServiceAccount $ServiceAcct -ServiceAccess M
}

# --== Start and check ==-- #
Write-Step 'Starting the service'
Start-Service $ServiceName
$healthy = $false
for ($i = 0; $i -lt 30 -and -not $healthy; $i++) {
    Start-Sleep -Seconds 1
    try { $healthy = (Invoke-WebRequest $HealthUrl -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch { }
}
$status = (Get-Service $ServiceName).Status
if ($healthy) {
    Write-Host "OK: '$ServiceName' is $status and $HealthUrl answers 200. It will start at boot and restart itself after a crash." -ForegroundColor Green
    Write-Host "Logs: $LogDir\guardianeye-gateway.log. After changing User Secrets (for example adding a user), re-run: .\scripts\install-gateway-service.ps1 -SkipPublish"
} else {
    Write-Warning "The service is $status but /healthz did not answer. Check $LogDir\guardianeye-gateway.log and Windows Event Viewer (Application) for 'GuardianEyeGateway'."
    exit 1
}


