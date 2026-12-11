<#
.SYNOPSIS
  Adds a household member to Auth0, Gateway and the Health Lens with one command.

.DESCRIPTION
  Run from an elevated PowerShell session as the Windows user whose Gateway User Secrets are configured.
  The new member must have signed in once so Auth0 has created their account. Supply their issuer-qualified
  login (the exact Gateway:Users:N:Subject value), display name and Gateway access level.

  The script creates/reuses the Health Lens person and account link first, then updates Gateway User Secrets,
  rebuilds the Auth0 Action's ALLOWED_USERS secret from the Gateway subject list, deploys that Action, and
  runs install-gateway-service.ps1 -SkipPublish. Re-running with the same subject and name is safe.

  AUTH0_MANAGEMENT_TOKEN must contain a short-lived Auth0 Management API token with read:actions,
  update:actions and deploy:actions. The token is read from the environment and is never printed.
  If the Gateway service uses custom folders, pass the same -InstallDir, -ConfigDir, -LogDir and
  -DocumentRoot values used for its existing installation.
#>
[CmdletBinding()]
param(
    [string]$Name,
    [string]$Subject,
    [ValidateSet('read', 'write')]
    [string]$Access = 'read',
    [string]$Auth0ActionName = 'GuardianEye allow-list',
    [string]$InstallDir,
    [string]$ConfigDir,
    [string]$LogDir,
    [string]$DocumentRoot,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Get-GatewaySettings([string]$ProjectPath) {
    $readerPath = Join-Path $PSScriptRoot 'gateway-secret-prompts.ps1'
    if (-not (Test-Path -LiteralPath $readerPath)) { throw "Shared Gateway User Secrets reader was not found at '$readerPath'. Restore scripts/gateway-secret-prompts.ps1 before onboarding a member." }
    . $readerPath
    $settings = Read-GatewayUserSecrets -ProjectPath $ProjectPath
    if (-not $settings.ContainsKey('Gateway:Authority')) {
        throw "Gateway:Authority is missing from Gateway User Secrets. Set the Gateway OIDC issuer before onboarding a member."
    }
    if (-not $settings.ContainsKey('Gateway:Users:0:Subject')) {
        throw "Gateway:Users:0:Subject is missing from Gateway User Secrets. Configure the existing gateway owner before onboarding another member."
    }
    return $settings
}

function Get-GatewayUserPlan([hashtable]$Settings, [string]$Authority, [string]$NewSubject, [string]$NewName, [string]$NewAccess) {
    $prefix = $Authority.TrimEnd('/') + '/|'
    if (-not $NewSubject.StartsWith($prefix, [StringComparison]::Ordinal)) {
        throw "The supplied Subject does not begin with the configured Gateway:Authority '$Authority'. Copy the issuer-qualified login exactly from the Auth0 user ID and retry."
    }
    $newUserId = $NewSubject.Substring($prefix.Length)
    if ([string]::IsNullOrWhiteSpace($newUserId) -or $newUserId -match '[,\r\n]') {
        throw 'The supplied Subject must contain one non-empty Auth0 user ID without commas or line breaks. Copy the issuer-qualified login exactly from Auth0 and retry.'
    }
    $auth0Ids = [System.Collections.Generic.List[string]]::new()
    $seenSubjects = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $usedIndexes = [System.Collections.Generic.HashSet[int]]::new()
    $existingIndex = $null
    foreach ($key in $Settings.Keys) {
        if ($key -match '^Gateway:Users:(?<index>\d+):(?<field>[^:]+)$') {
            $index = [int]$Matches.index
            [void]$usedIndexes.Add($index)
            if ($Matches.field -eq 'Subject') {
                $currentSubject = [string]$Settings[$key]
                if ([string]::IsNullOrWhiteSpace($currentSubject)) {
                    throw "Gateway:Users:${index}:Subject is blank. Set a valid issuer-qualified subject or remove the incomplete user slot before onboarding another member."
                }
                if (-not $currentSubject.StartsWith($prefix, [StringComparison]::Ordinal)) {
                    throw "Gateway:Users:${index}:Subject uses a different issuer. Resolve the existing gateway user setting before onboarding another member."
                }
                $currentUserId = $currentSubject.Substring($prefix.Length)
                if ([string]::IsNullOrWhiteSpace($currentUserId) -or $currentUserId -match '[,\r\n]') {
                    throw "Gateway:Users:${index}:Subject must contain one non-empty Auth0 user ID without commas or line breaks. Correct or remove that user slot before onboarding another member."
                }
                if (-not $seenSubjects.Add($currentSubject)) {
                    throw "Gateway:Users contains the same Subject more than once. Remove the duplicate user slot before onboarding another member."
                }
                $auth0Ids.Add($currentSubject.Substring($prefix.Length))
                if ([string]::Equals($currentSubject, $NewSubject, [StringComparison]::Ordinal)) { $existingIndex = $index }
            }
        }
    }
    if ($null -eq $existingIndex) {
        $index = 0
        while ($usedIndexes.Contains($index)) { $index++ }
        $existingIndex = $index
    } elseif ($Settings.ContainsKey("Gateway:Users:${existingIndex}:Name") -and
        -not [string]::Equals([string]$Settings["Gateway:Users:${existingIndex}:Name"], $NewName, [StringComparison]::Ordinal)) {
        throw "Gateway user slot $existingIndex already maps this Subject to a different Name. Use the existing name for onboarding; rename the Health Lens person separately before changing the Gateway name."
    }
    if (-not $auth0Ids.Contains($newUserId)) { $auth0Ids.Add($newUserId) }
    return [pscustomobject]@{
        Index = $existingIndex
        SubjectKey = "Gateway:Users:${existingIndex}:Subject"
        NameKey = "Gateway:Users:${existingIndex}:Name"
        AccessKey = "Gateway:Users:${existingIndex}:Access"
        Auth0UserIds = @($auth0Ids | Select-Object -Unique)
    }
}

function Invoke-CheckedDotnet([string]$ProjectPath, [string[]]$Arguments, [string]$Step) {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $output = @(& $dotnet @Arguments 2>&1)
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        $cause = [string]::Join(' ', [string[]]$output)
        if (-not $cause) { $cause = 'dotnet returned no diagnostic output.' }
        if ($Subject) { $cause = $cause.Replace($Subject, '<redacted subject>') }
        if ($Name) { $cause = $cause.Replace($Name, '<redacted name>') }
        throw "$Step failed (exit code $exitCode): $cause Next: correct the reported Health Lens issue and rerun scripts/add-household-member.ps1; person creation and account linking are idempotent."
    }
}

function Set-GatewayUserSecret([string]$ProjectPath, [string]$Key, [string]$Value) {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $output = @(& $dotnet user-secrets set $Key $Value --project $ProjectPath 2>&1)
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        $cause = [string]::Join(' ', [string[]]$output)
        if (-not $cause) { $cause = 'dotnet returned no diagnostic output.' }
        $cause = $cause.Replace($Value, '<redacted value>')
        throw "Could not save Gateway User Secret '$Key' (exit code $exitCode): $cause Next: verify the Gateway project path and User Secrets configuration, then rerun this command."
    }
}

function Invoke-Auth0ManagementApi([string]$Method, [string]$Uri, [string]$Token, $Body = $null) {
    $parameters = @{
        Method = $Method
        Uri = $Uri
        Headers = @{ Authorization = "Bearer $Token" }
        ErrorAction = 'Stop'
    }
    if ($null -ne $Body) {
        $parameters.ContentType = 'application/json'
        $parameters.Body = ConvertTo-Json -InputObject $Body -Depth 10 -Compress
    }
    try { return Invoke-RestMethod @parameters }
    catch {
        $status = if ($_.Exception.Response -and $_.Exception.Response.StatusCode) { [int]$_.Exception.Response.StatusCode } else { 'unknown' }
        $detail = $_.ErrorDetails.Message
        if ([string]::IsNullOrWhiteSpace($detail)) { $detail = $_.Exception.Message }
        if ($env:AUTH0_MANAGEMENT_TOKEN) { $detail = $detail.Replace($env:AUTH0_MANAGEMENT_TOKEN, '<redacted token>') }
        if ($Subject) { $detail = $detail.Replace($Subject, '<redacted subject>') }
        if ($Name) { $detail = $detail.Replace($Name, '<redacted name>') }
        throw "Auth0 Management API $Method failed (HTTP $status): $detail Check token scope and tenant domain, then rerun scripts/add-household-member.ps1."
    }
}

function New-Auth0SecretUpdatePlan([object[]]$ExistingSecrets, [string[]]$UserIds) {
    $secrets = [System.Collections.Generic.List[object]]::new()
    $hasAllowList = $false
    foreach ($secret in @($ExistingSecrets)) {
        if ($secret.name -eq 'ALLOWED_USERS') {
            $secrets.Add(@{ name = 'ALLOWED_USERS'; value = ($UserIds -join ',') })
            $hasAllowList = $true
        } else {
            # Auth0 does not return secret values. Sending only their names preserves the existing values.
            $secrets.Add(@{ name = [string]$secret.name })
        }
    }
    if (-not $hasAllowList) { $secrets.Add(@{ name = 'ALLOWED_USERS'; value = ($UserIds -join ',') }) }
    return $secrets.ToArray()
}

function Get-Auth0AllowListAction([string]$Domain, [string]$ActionName, [string]$Token) {
    $base = "https://$Domain/api/v2"
    $actions = [System.Collections.Generic.List[object]]::new()
    for ($page = 0; ; $page++) {
        $response = Invoke-Auth0ManagementApi GET "$base/actions/actions?per_page=100&page=$page" $Token
        $batch = @($response.actions)
        foreach ($action in $batch) { $actions.Add($action) }
        if ($batch.Count -lt 100) { break }
    }
    $matches = @($actions | Where-Object { $_.name -ceq $ActionName })
    if ($matches.Count -ne 1) {
        throw "Expected exactly one Auth0 Action named '$ActionName', found $($matches.Count). Confirm the Action name in Auth0 and rerun."
    }
    $actionId = [string]$matches[0].id
    return Invoke-Auth0ManagementApi GET "$base/actions/actions/$actionId" $Token
}

function Update-Auth0AllowList([string]$Domain, $Action, [string[]]$UserIds, [string]$Token) {
    $base = "https://$Domain/api/v2"
    $secretPlan = New-Auth0SecretUpdatePlan @($Action.secrets) $UserIds
    Invoke-Auth0ManagementApi PATCH "$base/actions/actions/$($Action.id)" $Token @{ secrets = @($secretPlan) } | Out-Null
    Invoke-Auth0ManagementApi POST "$base/actions/actions/$($Action.id)/deploy" $Token @{} | Out-Null
}

function Test-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Invoke-GatewayInstaller([hashtable]$Arguments) {
    $installer = Join-Path $PSScriptRoot 'install-gateway-service.ps1'
    & $installer @Arguments
}

function Invoke-HouseholdMemberOnboarding {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $gatewayProject = Join-Path $repoRoot 'GuardianEye.Gateway'
    $healthProject = Join-Path $repoRoot 'GuardianEye.Lens.Health'
    if ([string]::IsNullOrWhiteSpace($Name)) { throw 'Supply -Name "Display name". Next: rerun scripts/add-household-member.ps1 with the member name.' }
    if ($Name -match '[\r\n]') { throw 'The display name cannot contain line breaks. Supply one line of text and rerun scripts/add-household-member.ps1.' }
    $Name = $Name.Trim()
    if ([string]::IsNullOrWhiteSpace($Subject)) { throw 'Supply -Subject "issuer|Auth0 user ID". The member must sign in once first so Auth0 creates their account.' }
    if (-not (Test-Path -LiteralPath $gatewayProject)) { throw "Gateway project was not found at '$gatewayProject'. Run this script from its repository checkout." }
    if (-not (Test-Path -LiteralPath $healthProject)) { throw "Health Lens project was not found at '$healthProject'. Run this script from its repository checkout." }

    $settings = Get-GatewaySettings $gatewayProject
    $authority = ([string]$settings['Gateway:Authority']).TrimEnd('/')
    try { $authorityUri = [Uri]$authority } catch { throw "Gateway:Authority '$authority' is not a valid URI. Correct that User Secret before onboarding a member." }
    if ($authorityUri.Scheme -ne 'https' -or -not $authorityUri.Host) { throw "Gateway:Authority '$authority' must be an HTTPS issuer URL. Correct that User Secret before onboarding a member." }
    $plan = Get-GatewayUserPlan $settings $authority $Subject $Name $Access
    $token = $env:AUTH0_MANAGEMENT_TOKEN
    if (-not $DryRun -and [string]::IsNullOrWhiteSpace($token)) {
        throw 'AUTH0_MANAGEMENT_TOKEN is not set. Set a short-lived token with read:actions, update:actions and deploy:actions, then rerun this command.'
    }
    if (-not $DryRun -and -not (Test-Admin)) {
        throw 'This command updates and restarts the Windows Gateway service. Run it from an elevated PowerShell session as the same Windows user whose Gateway User Secrets are configured.'
    }
    if (-not $DryRun -and -not $env:BWS_ACCESS_TOKEN) { throw 'BWS_ACCESS_TOKEN is not set. Set it in this elevated session so the Gateway installer can retrieve its database secret, then rerun this command.' }
    if (-not $DryRun -and -not (Get-Command bws -ErrorAction SilentlyContinue)) { throw 'bws.exe is not on PATH. Add it to PATH in this elevated session and rerun this command.' }
    if (-not $DryRun -and -not (Test-Path (Join-Path $PSScriptRoot 'install-gateway-service.ps1'))) {
        throw 'scripts/install-gateway-service.ps1 was not found. Restore the installer before onboarding a member.'
    }

    $action = $null
    if (-not $DryRun) {
        try { $action = Get-Auth0AllowListAction $authorityUri.Host $Auth0ActionName $token }
        catch { throw "Could not validate the Auth0 allow-list Action before onboarding. $($_.Exception.Message) No database, User Secrets or service changes were made. Next: correct the Auth0 issue and rerun scripts/add-household-member.ps1." }
    }
    $postgresPassword = $null
    if (-not $DryRun) {
        $postgresPassword = Read-Host "Password for the Postgres superuser 'postgres' (used only by the Gateway installer; not stored)" -AsSecureString
        if ($null -eq $postgresPassword -or $postgresPassword.Length -eq 0) {
            if ($postgresPassword) { $postgresPassword.Dispose() }
            throw 'No Postgres administrator password was provided. No database, User Secrets, Auth0 or service changes were made. Rerun the onboarding command and provide the password when prompted.'
        }
    }

    if ($DryRun) {
        Write-Host "Would create/reuse the Health Lens person and link, update Gateway user slot $($plan.Index), update and deploy the Auth0 allow-list Action, then reinstall the Gateway service. Values are hidden."
        return
    }

    # Create/link first. If later configuration fails, the person can reach neither the Gateway nor its tools.
    try {
        Invoke-CheckedDotnet $healthProject @('run', '--project', $healthProject, '--', '--add-person', $Name) 'Health Lens person creation'
        Invoke-CheckedDotnet $healthProject @('run', '--project', $healthProject, '--', '--link-account', $Subject, '--person', $Name) 'Health Lens account linking'

    try {
        Set-GatewayUserSecret $gatewayProject $plan.SubjectKey $Subject
        Set-GatewayUserSecret $gatewayProject $plan.NameKey $Name
        Set-GatewayUserSecret $gatewayProject $plan.AccessKey $Access
    }
    catch {
        throw "The Health Lens person and login link were created or confirmed, but Gateway User Secrets were not fully updated. The running service was not reinstalled, so this member has not gained Gateway access. $($_.Exception.Message) Next: rerun scripts/add-household-member.ps1 with the same name and Subject."
    }
    try { Update-Auth0AllowList $authorityUri.Host $action $plan.Auth0UserIds $token }
    catch {
        $detail = $_.Exception.Message
        foreach ($userId in $plan.Auth0UserIds) { if ($userId) { $detail = $detail.Replace($userId, '<redacted user id>') } }
        throw "The Health Lens person and login link and Gateway User Secrets were updated, but the Auth0 allow-list was not confirmed: $detail The service was not reinstalled. Next: correct the Auth0 issue, then rerun scripts/add-household-member.ps1 with the same name and Subject."
    }

    $installer = Join-Path $PSScriptRoot 'install-gateway-service.ps1'
    $installerArguments = @{ SkipPublish = $true; PostgresAdminPassword = $postgresPassword }
    foreach ($pathName in 'InstallDir', 'ConfigDir', 'LogDir', 'DocumentRoot') {
        $pathValue = Get-Variable -Name $pathName -ValueOnly -Scope 1 -ErrorAction SilentlyContinue
        if (-not [string]::IsNullOrWhiteSpace([string]$pathValue)) { $installerArguments[$pathName] = $pathValue }
    }
    try { Invoke-GatewayInstaller $installerArguments }
    catch {
        throw "The person, account link, Gateway User Secrets and Auth0 allow-list were updated, but Gateway service installation failed: $($_.Exception.Message) Next: resolve the installer error and run scripts/install-gateway-service.ps1 -SkipPublish from an elevated PowerShell session."
    }
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
        throw "The person, account link, Gateway User Secrets and Auth0 allow-list were updated, but the Gateway installer returned exit code $LASTEXITCODE. Next: inspect the installer output and rerun scripts/install-gateway-service.ps1 -SkipPublish from an elevated PowerShell session."
    }
    Write-Host "Household member onboarded. Gateway user slot $($plan.Index) was created or reused; Auth0 IDs and secret values were not printed."
    }
    finally { if ($postgresPassword) { $postgresPassword.Dispose() } }
}

if ($MyInvocation.InvocationName -ne '.') { Invoke-HouseholdMemberOnboarding }
