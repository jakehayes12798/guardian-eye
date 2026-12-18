<#
.SYNOPSIS
Guides first-time GuardianEye host setup on Windows and hands off to Claude.
.DESCRIPTION
Run from an elevated PowerShell window as the Windows user who will own the installation.
Use the same folders on later runs. The wizard reuses the existing database, service,
and published Lens files when they pass their checks.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = 'C:\Dev\guardianeye\gateway',
    [string]$ConfigDir = 'C:\ProgramData\GuardianEye',
    [string]$LogDir = 'C:\Dev\logs',
    [string]$DocumentRoot = 'C:\Dev\guardianeye-documents',
    [string]$PetsLensDir = 'C:\Dev\guardianeye\pets-lens',
    [string]$HealthLensDir = 'C:\Dev\guardianeye\health-lens'
)

function Invoke-SetupStep {
    param([string]$Name, [scriptblock]$Check, [scriptblock]$Apply, [string]$Recovery)
    Write-Host "==> $Name"
    if (& $Check) {
        Write-Host 'Already ready.'
        return
    }
    & $Apply
    if (-not (& $Check)) { throw "$Name did not pass its verification after setup. $Recovery" }
}

function Get-SetupUserSettings([string]$Project) {
    $setting = @{}
    $lines = & dotnet user-secrets list --project $Project 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'Could not read .NET User Secrets. Verify the SDK and run as the Windows user who owns the installation.' }
    foreach ($line in $lines) {
        if ($line -match '^(?<key>.+?) = (?<value>.*)$') { $setting[$Matches.key] = $Matches.value }
    }
    return $setting
}

function Test-SetupHttpsOrigin([string]$Value) {
    $parsed = $null
    return [Uri]::TryCreate($Value, [UriKind]::Absolute, [ref]$parsed) -and
        $parsed.Scheme -eq 'https' -and $parsed.Host -and -not $parsed.IsLoopback -and
        -not $parsed.UserInfo -and -not $parsed.Query -and -not $parsed.Fragment -and
        ($Value -ieq $parsed.GetLeftPart([UriPartial]::Authority) -or $Value -ieq ($parsed.GetLeftPart([UriPartial]::Authority) + '/'))
}

function Set-SetupGatewaySettings([string]$Project) {
    $settings = Get-SetupUserSettings $Project
    $additions = [ordered]@{}
    $prompts = [ordered]@{
        'Gateway:Authority' = 'Auth0 HTTPS issuer including the trailing slash'
        'Gateway:PublicUrl' = 'Gateway HTTPS base URL from your household Tailscale node'
        'Gateway:Users:0:Subject' = 'First owner issuer-qualified Auth0 subject'
        'Gateway:Users:0:Name' = 'First owner display name'
        'Gateway:Users:0:Access' = 'First owner access (read or write)'
    }
    if (@($prompts.Keys | Where-Object { -not $settings[$_] }).Count) {
        Write-Host 'Prepare the household Auth0 tenant and API using docs/quickstart-host.md, sections 4–5.'
        Write-Host 'The next prompts take settings and identifiers. Enter credentials only in their provider dashboard.'
    }
    foreach ($key in $prompts.Keys) {
        if (-not $settings[$key]) {
            $answer = ([string](Read-Host $prompts[$key])).Trim()
            if (-not $answer) { throw "$key is required. Finish the Auth0 and public URL steps in docs/quickstart-host.md, then rerun setup." }
            $settings[$key] = $additions[$key] = $answer
        }
    }
    foreach ($key in 'Gateway:Authority', 'Gateway:PublicUrl') {
        if (-not (Test-SetupHttpsOrigin $settings[$key])) {
            throw "$key must be an HTTPS origin with no path, query, or credentials. Correct that setting in .NET User Secrets and rerun setup."
        }
    }
    $issuer = $settings['Gateway:Authority']
    $subjectPrefix = "$issuer|"
    if (-not $issuer.EndsWith('/') -or -not $settings['Gateway:Users:0:Subject'].StartsWith($subjectPrefix, [StringComparison]::Ordinal) -or
        $settings['Gateway:Users:0:Subject'].Length -le $subjectPrefix.Length) {
        throw 'Gateway:Users:0:Subject must be the exact Auth0 issuer, including the trailing slash, followed by | and the Auth0 user ID. Correct the first owner settings and rerun setup.'
    }
    if ($settings['Gateway:Users:0:Access'] -cnotin 'read', 'write') {
        throw 'Gateway:Users:0:Access must be read or write. Correct the first owner setting and rerun setup.'
    }
    $audience = $settings['Gateway:PublicUrl'].TrimEnd('/') + '/mcp'
    if (-not $settings['Gateway:Audience']) { $settings['Gateway:Audience'] = $additions['Gateway:Audience'] = $audience }
    if ($settings['Gateway:Audience'] -cne $audience) {
        throw 'Gateway:Audience differs from the public /mcp URL. Compare the Auth0 API Identifier and Gateway User Secrets, then rerun setup.'
    }
    if ($settings['Gateway:DevSigningKey']) {
        throw 'Gateway:DevSigningKey is configured. Use the Auth0 issuer on the host and remove the development signing setting before rerunning setup.'
    }
    foreach ($key in $additions.Keys) {
        & dotnet user-secrets set $key $additions[$key] --project $Project | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Could not save $key. Check .NET User Secrets access and rerun setup." }
    }
    return $settings
}

function Get-SetupReport([string]$Project, [string]$Documents) {
    $PSNativeCommandUseErrorActionPreference = $false
    $lines = @(& dotnet run --no-launch-profile --project $Project -- "--GuardianEye:Documents:Root=$Documents" --verify-setup)
    $start = [Array]::IndexOf($lines, '[')
    $end = [Array]::LastIndexOf($lines, ']')
    if ($start -lt 0 -or $end -le $start) {
        throw 'Gateway could not produce a setup report. Check the build output, Bitwarden connection secret and PostgreSQL availability, then rerun setup.'
    }
    return (($lines[$start..$end] -join [Environment]::NewLine) | ConvertFrom-Json)
}

function Invoke-SetupProject([string]$Project, [string[]]$Arguments, [string]$Recovery) {
    & dotnet run --no-launch-profile --project $Project -- @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "GuardianEye command failed with exit code $LASTEXITCODE. $Recovery" }
}

function Test-SetupHealth([string]$Base) {
    try {
        $result = Invoke-RestMethod -Uri ($Base.TrimEnd('/') + '/healthz') -MaximumRedirection 0 -TimeoutSec 5
        return $result.status -ceq 'ok'
    } catch { return $false }
}

function Test-SetupInstalledGatewaySettings([string]$ConfigFile, [hashtable]$Settings) {
    if (-not (Test-Path -LiteralPath $ConfigFile -PathType Leaf)) { return $false }
    try { $installed = Get-Content -LiteralPath $ConfigFile -Raw | ConvertFrom-Json }
    catch { return $false }
    if (-not $installed.Gateway) { return $false }
    foreach ($key in 'Authority', 'Audience', 'PublicUrl') {
        if ($installed.Gateway.$key -cne $Settings["Gateway:$key"]) { return $false }
    }
    $configuredUsers = @($Settings.Keys | Where-Object { $_ -match '^Gateway:Users:(\d+):Subject$' } | ForEach-Object {
        [int]([regex]::Match($_, '^Gateway:Users:(\d+):Subject$').Groups[1].Value)
    } | Sort-Object -Unique)
    $installedUsers = $installed.Gateway.Users
    $installedIndexes = @($installedUsers.PSObject.Properties | ForEach-Object { [int]$_.Name } | Sort-Object -Unique)
    if ($installedIndexes.Count -ne $configuredUsers.Count -or
        (Compare-Object -ReferenceObject $configuredUsers -DifferenceObject $installedIndexes)) { return $false }
    foreach ($index in $configuredUsers) {
        $user = $installedUsers.PSObject.Properties[[string]$index].Value
        foreach ($field in 'Subject', 'Name', 'Access') {
            $settingKey = 'Gateway:Users:{0}:{1}' -f $index, $field
            if ($user.$field -cne $Settings[$settingKey]) { return $false }
        }
    }
    return $true
}

function Initialize-SetupDocumentRoot([string]$Path) {
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
}

function Set-SetupLensDocumentRoot([string]$Project, [string]$DocumentRoot) {
    $settings = Get-SetupUserSettings $Project
    if ($settings['GuardianEye:Documents:Root'] -ceq $DocumentRoot) { return }
    & dotnet user-secrets set 'GuardianEye:Documents:Root' $DocumentRoot --project $Project | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not save GuardianEye:Documents:Root for $Project. Check the Lens project path and .NET User Secrets access, then rerun setup."
    }
}
function Invoke-GuardianEyeSetup {
    $ErrorActionPreference = 'Stop'
    $repo = Split-Path -Parent $PSScriptRoot
    $gateway = Join-Path $repo 'GuardianEye.Gateway'
    $pets = Join-Path $repo 'GuardianEye.Lens.Pets'
    $health = Join-Path $repo 'GuardianEye.Lens.Health'
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
        throw 'The GuardianEye host wizard requires Windows. Use a supported Windows host to install the service.'
    }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Installing GuardianEye requires local administrator access. Open PowerShell as administrator under the host owner account and rerun the wizard.'
    }
    Write-Host '==> Checking host programs and Bitwarden access'
    foreach ($tool in 'dotnet', 'bws', 'tailscale') {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is missing from PATH. Install it using docs/quickstart-host.md and open a new PowerShell window." }
    }
    if (-not (@(Get-Service 'postgresql*' -ErrorAction SilentlyContinue | Where-Object Status -eq Running).Count)) {
        throw 'No running PostgreSQL Windows service was found. Install PostgreSQL and start its service, then rerun setup.'
    }
    if (-not $env:BWS_ACCESS_TOKEN) {
        throw 'BWS_ACCESS_TOKEN is missing. Configure the host machine account using the Bitwarden step in docs/quickstart-host.md, then reopen PowerShell.'
    }
    Push-Location $repo
    try {
        $sdk = & dotnet --version
        if ($LASTEXITCODE -ne 0 -or $sdk -notlike '11.*') { throw 'The .NET 11 SDK required by global.json is unavailable. Install that SDK and rerun the wizard.' }

        Write-Host '==> Auth0 and gateway settings'
        $settings = Set-SetupGatewaySettings $gateway
        if (-not $env:GuardianEye__Database__ConnectionStringSecretId) {
            $configured = $settings['GuardianEye:Database:ConnectionStringSecretId']
            if (-not $configured) { $configured = (Get-SetupUserSettings $pets)['GuardianEye:Database:ConnectionStringSecretId'] }
            if ($configured) { $env:GuardianEye__Database__ConnectionStringSecretId = $configured }
        }
        Invoke-SetupStep 'Bitwarden database secret and local database' {
            -not [string]::IsNullOrWhiteSpace($env:GuardianEye__Database__ConnectionStringSecretId)
        } {
            if (Get-Service 'GuardianEyeGateway' -ErrorAction SilentlyContinue) {
                throw 'A Gateway service already exists but the database secret ID is missing. Restore the original Bitwarden secret ID before rerunning the wizard.'
            }
            if ((Read-Host 'Type CREATE only if this host needs a new GuardianEye database') -cne 'CREATE') {
                throw 'Database setup stopped before creating anything. Set the existing database secret ID or confirm CREATE on a fresh host.'
            }
            & (Join-Path $PSScriptRoot 'setup-pets-database.ps1')
        } 'Check the database secret in Bitwarden Secrets Manager and rerun the wizard.'
        . (Join-Path $PSScriptRoot 'guardianeye-database-secret.ps1')
        try { $null = Get-GuardianEyeDatabaseConnectionString @($gateway, $pets) }
        catch { throw 'Could not read the configured database secret. Check the host Bitwarden machine account, project permission, and secret ID, then rerun the wizard.' }

        Write-Host '==> Database migrations and first owner'
        $report = @(Get-SetupReport $gateway $DocumentRoot)
        $migrationFailures = @($report | Where-Object { $_.check -like '* migrations' -and -not $_.passed })
        if ($migrationFailures.Count) {
            $unreachable = @($migrationFailures | Where-Object message -NotLike 'Pending migrations*')
            if ($unreachable.Count) { throw ($unreachable[0].message) }
            Invoke-SetupProject $gateway @('--migrate') 'Check PostgreSQL access and the migration diagnostics, then rerun setup.'
            $report = @(Get-SetupReport $gateway $DocumentRoot)
            $pending = @($report | Where-Object { $_.check -like '* migrations' -and -not $_.passed })
            if ($pending.Count) { throw ($pending[0].message) }
        }
        if ($report | Where-Object { $_.check -eq 'Person login links' -and -not $_.passed }) {
            if ($settings.Keys | Where-Object { $_ -match '^Gateway:Users:[1-9][0-9]*:Subject$' }) {
                throw 'At least one configured Gateway account has no household link. Run the household-member setup for the missing accounts, then rerun the wizard.'
            }
            $owner = $settings['Gateway:Users:0:Name']
            $login = $settings['Gateway:Users:0:Subject']
            Invoke-SetupProject $health @('--add-person', $owner) 'Check the first owner display name and the Health Lens configuration.'
            Invoke-SetupProject $health @('--link-account', $login, '--person', $owner) 'Check that the Auth0 account belongs to the intended first owner and rerun setup.'
            $report = @(Get-SetupReport $gateway $DocumentRoot)
            if ($report | Where-Object { $_.check -eq 'Person login links' -and -not $_.passed }) {
                throw 'Gateway verification still cannot find the first owner login link. Check that the Gateway and Health Lens use the same household database, then rerun setup.'
            }
        }

        Invoke-SetupStep 'Windows Gateway service' {
            $service = Get-Service 'GuardianEyeGateway' -ErrorAction SilentlyContinue
            $service -and $service.Status -eq 'Running' -and
                (Test-SetupInstalledGatewaySettings (Join-Path $ConfigDir 'gateway.settings.json') $settings) -and
                (Test-Path -LiteralPath $DocumentRoot -PathType Container) -and
                (Test-SetupHealth 'http://127.0.0.1:5180')
        } {
            $documentRootExists = Test-Path -LiteralPath $DocumentRoot -PathType Container
            Initialize-SetupDocumentRoot $DocumentRoot
            $service = Get-Service 'GuardianEyeGateway' -ErrorAction SilentlyContinue
            if ($service -and $documentRootExists -and (Test-SetupInstalledGatewaySettings (Join-Path $ConfigDir 'gateway.settings.json') $settings)) {
                if ($service.Status -eq 'Stopped') { Start-Service -InputObject $service }
            } else {
                & (Join-Path $PSScriptRoot 'install-gateway-service.ps1') -InstallDir $InstallDir -ConfigDir $ConfigDir -LogDir $LogDir -DocumentRoot $DocumentRoot
            }
        } 'Check the selected settings folder, the service state and gateway log. Use the operations guide to repair or update an existing install.'

        foreach ($lens in @(
            @{ Name = 'Pets'; Directory = $PetsLensDir; Script = 'publish-pets-lens.ps1' },
            @{ Name = 'Health'; Directory = $HealthLensDir; Script = 'publish-health-lens.ps1' }
        )) {
            $lensProject = Join-Path $repo "GuardianEye.Lens.$($lens.Name)"
            Set-SetupLensDocumentRoot $lensProject $DocumentRoot
            $entry = Join-Path $lens.Directory "GuardianEye.Lens.$($lens.Name).dll"
            Invoke-SetupStep "Publish the $($lens.Name) Lens" {
                Test-Path -LiteralPath $entry -PathType Leaf
            } {
                & (Join-Path $PSScriptRoot $lens.Script) -Output $lens.Directory
            } 'Check the publish folder and close any running Lens clients, then rerun setup.'
        }

        $final = @(Get-SetupReport $gateway $DocumentRoot)
        $failed = @($final | Where-Object { -not $_.passed })
        if ($failed.Count) { throw "Host verification failed for $($failed[0].check). $($failed[0].message)" }

        Write-Host '==> Public gateway connection'
        $public = $settings['Gateway:PublicUrl'].TrimEnd('/')
        if (-not (Test-SetupHealth $public)) {
            if ((Read-Host 'Type PUBLISH to enable this authenticated Gateway through Tailscale Funnel') -cne 'PUBLISH') {
                throw 'The public Gateway is not reachable. Follow the Funnel step in docs/quickstart-host.md or type PUBLISH when you rerun setup.'
            }
            & tailscale funnel --bg 5180
            if ($LASTEXITCODE -ne 0 -or -not (Test-SetupHealth $public)) {
                throw 'Tailscale Funnel could not reach the Gateway at Gateway:PublicUrl. Check the node name and permissions with tailscale funnel status, then rerun setup.'
            }
        }
        $publicStatus = 0
        try { $publicStatus = (Invoke-WebRequest -Uri "$public/mcp" -UseBasicParsing -TimeoutSec 8 -MaximumRedirection 0).StatusCode }
        catch { if ($_.Exception.Response) { $publicStatus = [int]$_.Exception.Response.StatusCode } }
        if ($publicStatus -ne 401) {
            throw "The public /mcp authentication check expected HTTP 401 and received $publicStatus. Check the Funnel target and Auth0 settings before connecting Claude."
        }

        Write-Host 'Host setup passed. Open Claude as your normal Windows user.'
        Write-Host 'Ask Claude: Read docs/setup-lenses.md in this GuardianEye checkout and guide me through Lens setup.'
        Write-Host "Gateway connector URL: $public/mcp"
        Write-Host "Local Lens folders: $PetsLensDir and $HealthLensDir"
    } finally { Pop-Location }
}

if ($MyInvocation.InvocationName -ne '.') { Invoke-GuardianEyeSetup }
