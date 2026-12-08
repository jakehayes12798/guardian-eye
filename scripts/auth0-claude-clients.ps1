<#
.SYNOPSIS
  Checks the Auth0 tenant for the Claude connector's client registrations and, only when told exactly which, deletes stale ones.

.DESCRIPTION
  Claude's "Register automatically" option creates a new Auth0 application (Dynamic Client Registration) each time a connector
  is added or retried. A free tenant allows 10 applications, so retries can fill it and sign-in then fails with a generic error.

  This script:
    1. Reads the tenant's public OAuth metadata and reports whether it advertises Client ID Metadata Document (CIMD) support
       and Dynamic Client Registration. This needs no credential and changes nothing.
    2. With a Management API credential, lists the tenant's applications, how many slots are used, and which look like Claude
       registrations (named "Claude" and not first-party). Nothing is changed.
    3. With -Prune <client ids>, deletes only those applications, and only if each is in the Claude list above. Each delete asks
       for confirmation (use -Confirm:$false to skip the prompt) and -WhatIf previews. Preserve any client still in use: Auth0 does not
       say which phone or app a registration belongs to, so a deleted one means that device removes and re-adds its connector.

  The Management API credential is never printed. Give it one of three ways:
    - $env:AUTH0_MANAGEMENT_TOKEN                      a short-lived Management API access token
    - -TokenSecretId <bws id>                          a Bitwarden Secrets Manager secret that holds such a token
    - -ClientIdSecretId and -ClientSecretSecretId      Bitwarden secrets holding a machine-to-machine application's id and secret
                                                       (authorized for the Management API with read:clients and delete:clients)
  Reading from Bitwarden needs BWS_ACCESS_TOKEN and the bws CLI, as for the other scripts.

.PARAMETER Domain  The tenant domain, such as your-tenant.us.auth0.com. Defaults to $env:GUARDIANEYE_AUTH0_DOMAIN.
.PARAMETER Prune   Client ids to delete. Each must appear in the Claude list.
.PARAMETER Limit   The tenant's application limit (10 on the free plan).
.PARAMETER ClientsJsonPath  Read the application list from a JSON file instead of the API (for testing the selection logic).
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [string]$Domain = $env:GUARDIANEYE_AUTH0_DOMAIN,
    [string]$TokenSecretId,
    [string]$ClientIdSecretId,
    [string]$ClientSecretSecretId,
    [string[]]$Prune = @(),
    [int]$Limit = 10,
    [string]$ClientsJsonPath
)
$ErrorActionPreference = 'Stop'

function Get-VaultValue([string]$id) {
    if (-not (Get-Command bws -ErrorAction SilentlyContinue)) { throw 'bws was not found on PATH.' }
    if (-not $env:BWS_ACCESS_TOKEN) { throw 'BWS_ACCESS_TOKEN is not set in this session.' }
    $out = & bws secret get $id 2>$null | Out-String
    if ($LASTEXITCODE -ne 0) { throw "Could not read Bitwarden secret '$id'." }
    $value = ($out | ConvertFrom-Json).value
    if (-not $value) { throw "Bitwarden secret '$id' has no value." }
    return [string]$value
}

# A stale Claude registration is a non-first-party application named "Claude". First-party applications are never selected.
function Select-ClaudeClients($clients) {
    @($clients | Where-Object { $_.name -eq 'Claude' -and $_.is_first_party -eq $false })
}

function Get-ManagementToken {
    if ($env:AUTH0_MANAGEMENT_TOKEN) { return $env:AUTH0_MANAGEMENT_TOKEN }
    if ($TokenSecretId) { return Get-VaultValue $TokenSecretId }
    if ($ClientIdSecretId -and $ClientSecretSecretId) {
        $body = @{ grant_type = 'client_credentials'; client_id = (Get-VaultValue $ClientIdSecretId); client_secret = (Get-VaultValue $ClientSecretSecretId); audience = "https://$Domain/api/v2/" }
        return (Invoke-RestMethod -Method Post -Uri "https://$Domain/oauth/token" -ContentType 'application/json' -Body ($body | ConvertTo-Json)).access_token
    }
    return $null
}

function Get-AllClients([string]$token) {
    $all = @(); $page = 0
    do {
        $uri = "https://$Domain/api/v2/clients?fields=client_id,name,is_first_party,app_type,callbacks&include_fields=true&per_page=100&page=$page"
        $batch = @(Invoke-RestMethod -Uri $uri -Headers @{ Authorization = "Bearer $token" } | ForEach-Object { $_ })
        $all += $batch; $page++
    } while ($batch.Count -eq 100)
    return $all
}

# --== 1. Public metadata (no credential) ==-- #
if ($Domain -or $ClientsJsonPath) {
    if ($Domain) {
        $meta = Invoke-RestMethod -Uri "https://$Domain/.well-known/openid-configuration"
        $cimd = $meta.PSObject.Properties['client_id_metadata_document_supported']
        Write-Host ("CIMD advertised:  " + $(if ($cimd -and $cimd.Value) { 'yes' } else { 'no (not enabled, or not advertised under this name)' }))
        Write-Host ("DCR endpoint:     " + $(if ($meta.registration_endpoint) { 'present' } else { 'absent' }))
    }
} else {
    throw 'Give -Domain (or set GUARDIANEYE_AUTH0_DOMAIN).'
}

# --== 2. Applications (needs a credential, or a file) ==-- #
if ($ClientsJsonPath) {
    # Windows PowerShell 5.1 returns a parsed JSON array as one nested object, so flatten it.
    $clients = @(Get-Content $ClientsJsonPath -Raw | ConvertFrom-Json | ForEach-Object { $_ })
} else {
    $token = Get-ManagementToken
    if (-not $token) {
        Write-Host 'No Management API credential given, so the application list was skipped. See Get-Help for the options.'
        return
    }
    $clients = Get-AllClients $token
}

$claude = Select-ClaudeClients $clients
Write-Host ("Applications:     {0} of {1} slots used ({2} free)" -f $clients.Count, $Limit, [Math]::Max(0, $Limit - $clients.Count))
Write-Host ("Claude clients:   {0}" -f $claude.Count)
foreach ($c in $claude) { Write-Host ("  {0}  {1}" -f $c.client_id, ($c.callbacks -join ', ')) }

# --== 3. Delete only the named, confirmed-Claude clients ==-- #
foreach ($id in $Prune) {
    $match = $claude | Where-Object { $_.client_id -eq $id }
    if (-not $match) { throw "Refusing to delete '$id': it is not in the Claude client list (name 'Claude', not first-party)." }
    if ($ClientsJsonPath) { Write-Host "Would delete $id (offline file, nothing is deleted)."; continue }
    if ($PSCmdlet.ShouldProcess($id, 'Delete Auth0 application')) {
        Invoke-RestMethod -Method Delete -Uri "https://$Domain/api/v2/clients/$id" -Headers @{ Authorization = "Bearer $token" } | Out-Null
        Write-Host "Deleted $id."
    }
}
