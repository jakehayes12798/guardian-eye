#Requires -Version 7.0
<#
.SYNOPSIS
Converts the local Gateway and Health Lens User Secrets to the named health systems schema.
.DESCRIPTION
Prompts for a provider name when needed and confirms each slug. Replaces each private settings
file only after preparing both conversions. Does not change the running service or database.
#>
[CmdletBinding()]
param()

function Convert-HealthSystemSecrets {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Settings,
        [scriptblock]$ReadName = { param($index) Read-Host "Provider display name for legacy system $index" },
        [scriptblock]$ReadSlug = { param($name, $suggestion) Read-Host "Slug for $name [Enter for $suggestion]" }
    )

    $oldPrefix = 'GuardianEye:Epic:'
    $newPrefix = 'GuardianEye:HealthSystems:'
    $result = @{}
    $groups = @{}
    foreach ($key in $Settings.Keys) {
        if ($key -match '^GuardianEye:Epic:Systems:(?<index>[0-9]+):(?<field>[^:]+)$') {
            if (-not $groups.ContainsKey($Matches.index)) { $groups[$Matches.index] = @{} }
            $groups[$Matches.index][$Matches.field] = $Settings[$key]
        } elseif ($key -like "$oldPrefix*") {
            $field = $key.Substring($oldPrefix.Length)
            if ($field -like 'Systems:*') { throw 'Invalid legacy system key. Fix the positional settings in User Secrets, then rerun conversion.' }
        } else {
            $result[$key] = $Settings[$key]
        }
    }

    foreach ($key in $Settings.Keys | Where-Object { $_ -like "$oldPrefix*" -and $_ -notlike "${oldPrefix}Systems:*" }) {
        $field = $key.Substring($oldPrefix.Length)
        $target = "$newPrefix$field"
        $value = $Settings[$key]
        if ($field -eq 'RedirectUri') {
            $value = ([string]$value) -replace '/epic/callback/?$', '/health-systems/callback'
        }
        if ($result.ContainsKey($target) -and $result[$target] -cne $value) {
            throw "Conflicting settings at '$target'. Reconcile the values privately, then rerun conversion."
        }
        $result[$target] = $value
    }

    foreach ($index in $groups.Keys | Sort-Object) {
        $system = $groups[$index]
        $address = $null
        if (-not [Uri]::TryCreate([string]$system.FhirBase, [UriKind]::Absolute, [ref]$address) -or $address.Scheme -ne 'https') {
            throw "Legacy system $index needs a valid HTTPS FhirBase. Correct it in User Secrets, then rerun conversion."
        }
        $name = ([string]$system.Name).Trim()
        if (-not $name) { $name = ([string](& $ReadName $index)).Trim() }
        if (-not $name) { throw "Legacy system $index needs a display name. Rerun conversion and enter its provider name." }
        $suggestion = ($name.ToLowerInvariant() -replace '[^a-z0-9]+', '-').Trim('-')
        $slug = ([string](& $ReadSlug $name $suggestion)).Trim()
        if (-not $slug) { $slug = $suggestion }
        if ($slug -cnotmatch '^[a-z0-9]+(?:-[a-z0-9]+)*$') {
            throw "Invalid slug for legacy system $index. Rerun conversion and enter lowercase letters and digits separated by single hyphens."
        }
        $prefix = "${newPrefix}Systems:${slug}:"
        if ($result.Keys -like "$prefix*") {
            throw "Slug '$slug' is already in use. Rerun conversion and choose a distinct provider slug."
        }
        if ($result.Keys | Where-Object {
            $_ -like "${newPrefix}Systems:*:FhirBase" -and
            ([string]$result[$_]).Trim().TrimEnd('/') -eq $address.OriginalString.Trim().TrimEnd('/')
        }) {
            throw "Legacy system $index duplicates an existing FHIR endpoint. Keep one definition for the endpoint, then rerun conversion."
        }
        $system.Name = $name
        foreach ($field in $system.Keys) { $result["$prefix$field"] = $system[$field] }
    }
    return $result
}

function Add-FlattenedUserSecrets {
    param($Value, [string]$Prefix, [hashtable]$Settings)
    if ($Value -is [System.Collections.IDictionary]) {
        foreach ($key in $Value.Keys) {
            $child = if ($Prefix) { "${Prefix}:$key" } else { $key }
            Add-FlattenedUserSecrets $Value[$key] $child $Settings
        }
    } elseif ($Value -is [array]) {
        for ($i = 0; $i -lt $Value.Count; $i++) {
            Add-FlattenedUserSecrets $Value[$i] "${Prefix}:$i" $Settings
        }
    } else {
        $Settings[$Prefix] = $Value
    }
}

function Write-ConvertedHealthSystemSecrets {
    param([string]$Path, [System.Collections.IDictionary]$Settings)
    $temp = "$Path.$([Guid]::NewGuid().ToString('N')).tmp"
    $backup = "$temp.backup"
    try {
        [IO.File]::WriteAllText($temp, (ConvertTo-Json -InputObject $Settings -Depth 100))
        [IO.File]::Replace($temp, $Path, $backup)
        [IO.File]::Delete($backup)
    } finally {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$secretsRoot = if ($IsWindows) { Join-Path $env:APPDATA 'Microsoft/UserSecrets' } else { Join-Path $HOME '.microsoft/usersecrets' }
$updates = foreach ($project in 'GuardianEye.Gateway', 'GuardianEye.Lens.Health') {
    [xml]$projectFile = Get-Content -Raw -LiteralPath (Join-Path $root "$project/$project.csproj")
    $id = $projectFile.SelectSingleNode('/Project/PropertyGroup/UserSecretsId').InnerText
    $path = Join-Path $secretsRoot "$id/secrets.json"
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $original = [IO.File]::ReadAllText($path)
    try { $parsed = ConvertFrom-Json -InputObject $original -AsHashtable -Depth 100 }
    catch { throw "Could not parse private User Secrets for $project. Fix the JSON locally and rerun conversion." }
    $settings = @{}
    Add-FlattenedUserSecrets $parsed '' $settings
    if (-not ($settings.Keys -like 'GuardianEye:Epic:*')) { continue }
    Write-Host "Converting $project User Secrets."
    $converted = Convert-HealthSystemSecrets $settings
    [pscustomobject]@{ Project = $project; Path = $path; Original = $original; Converted = $converted }
}

foreach ($update in $updates) {
    if ([IO.File]::ReadAllText($update.Path) -cne $update.Original) {
        throw "User Secrets for $($update.Project) changed during conversion. Close other settings editors, then rerun."
    }
}
foreach ($update in $updates) {
    Write-ConvertedHealthSystemSecrets $update.Path $update.Converted
    Write-Host "Converted $($update.Project) User Secrets."
}
if (-not $updates) { Write-Host 'No old health system settings found.' }
