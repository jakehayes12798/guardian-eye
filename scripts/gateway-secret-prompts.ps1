# Keep this manifest aligned with the BWS identifiers read by GuardianEye.Gateway
# and copied by install-gateway-service.ps1. Update it in the same change that
# adds, renames, or removes a Gateway BWS secret/project ID requirement.
$script:GatewayBwsIdentifierManifest = @{
    Database = 'GuardianEye:Database:ConnectionStringSecretId'
    Epic = @{
        TokenProjectId = 'GuardianEye:Epic:TokenProjectId'
        SystemClientSecretId = 'GuardianEye:Epic:Systems:<n>:ClientSecretId'
    }
    Plaid = @{
        ClientSecretSecretId = 'GuardianEye:Plaid:ClientSecretSecretId'
        TokenProjectId = 'GuardianEye:Plaid:TokenProjectId'
    }
}

function Get-GatewayBwsIdentifierRequirements {
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Secrets)

    $requirements = [System.Collections.Generic.List[object]]::new()
    $add = {
        param([string]$Key, [string]$Purpose)
        if (-not ($requirements.Key -contains $Key)) {
            $requirements.Add([pscustomobject]@{ Key = $Key; Purpose = $Purpose })
        }
    }

    & $add $script:GatewayBwsIdentifierManifest.Database 'database connection secret'

    # Plaid is configured when any of its direct client ID or required BWS references is present.
    # Prompt for the complete set so a partial setup cannot reach the installer.
    $plaidConfigured = @(
        'GuardianEye:Plaid:ClientId',
        $script:GatewayBwsIdentifierManifest.Plaid.ClientSecretSecretId,
        $script:GatewayBwsIdentifierManifest.Plaid.TokenProjectId
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($Secrets[$_]) }
    if ($plaidConfigured) {
        & $add $script:GatewayBwsIdentifierManifest.Plaid.ClientSecretSecretId 'Plaid client secret'
        & $add $script:GatewayBwsIdentifierManifest.Plaid.TokenProjectId 'Plaid token project'
    }

    # A configured chat connection has a callback and at least one FHIR system.
    # Public clients may use a direct client ID and do not need a client secret.
    $systemIndexes = @(
        $Secrets.Keys | ForEach-Object {
            if ($_ -match '^GuardianEye:Epic:Systems:(?<index>\d+):FhirBase$' -and -not [string]::IsNullOrWhiteSpace($Secrets[$_])) {
                [int]$Matches.index
            }
        } | Sort-Object -Unique
    )
    $epicConfigured = $systemIndexes.Count -gt 0 -and $Secrets.ContainsKey('GuardianEye:Epic:RedirectUri') -and $Secrets['GuardianEye:Epic:RedirectUri'] -match '^https://'
    if ($epicConfigured) {
        & $add $script:GatewayBwsIdentifierManifest.Epic.TokenProjectId 'Epic refresh-token project'

        $needsDefaultSecret = $false
        foreach ($index in $systemIndexes) {
            $prefix = "GuardianEye:Epic:Systems:${index}:"
            $systemClientSecretIdKey = $script:GatewayBwsIdentifierManifest.Epic.SystemClientSecretId -replace '<n>', [string]$index
            $publicClient = $Secrets["${prefix}PublicClient"] -match '^(?i:true)$'
            if (-not $publicClient) {
                & $add $systemClientSecretIdKey "Epic OAuth client secret for system $index"
            }
        }
    }

    return $requirements.ToArray()
}

function Read-GatewayBwsIdentifier {
    param([string]$Key, [string]$Purpose)
    $secureValue = Read-Host "BWS Secret or Project ID for $Purpose [$Key] (input hidden; blank cancels)" -AsSecureString
    if ($null -eq $secureValue) { return '' }
    if ($secureValue.Length -eq 0) { $secureValue.Dispose(); return '' }

    $pointer = [IntPtr]::Zero
    try {
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secureValue)
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    } finally {
        if ($pointer -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
        $secureValue.Dispose()
    }
}

function Set-GatewayBwsIdentifiers {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Secrets,
        [Parameter(Mandatory)][string]$Project,
        [switch]$RepromptAll,
        [scriptblock]$PromptForId = { param($key, $purpose) Read-GatewayBwsIdentifier -Key $key -Purpose $purpose },
        [scriptblock]$SaveUserSecret = {
            param($key, $value, $projectPath)
            & dotnet user-secrets set $key $value --project $projectPath *> $null
            if ($LASTEXITCODE -ne 0) { throw "dotnet user-secrets set failed for '$key'. Check the project path and rerun the command." }
        }
    )

    foreach ($requirement in (Get-GatewayBwsIdentifierRequirements -Secrets $Secrets)) {
        $isSet = -not [string]::IsNullOrWhiteSpace($Secrets[$requirement.Key])
        if ($isSet -and -not $RepromptAll) { continue }

        try { $value = & $PromptForId $requirement.Key $requirement.Purpose }
        catch {
            throw "Prompt cancelled for '$($requirement.Key)'. No services were stopped and no migrations were run. Rerun scripts/republish-all.ps1 and provide the BWS ID when prompted."
        }
        if ([string]::IsNullOrWhiteSpace([string]$value)) {
            throw "No BWS ID was provided for '$($requirement.Key)'. No services were stopped and no migrations were run. Rerun scripts/republish-all.ps1 and provide that secret or project ID."
        }

        try { & $SaveUserSecret $requirement.Key ([string]$value).Trim() $Project }
        catch {
            throw "Could not save '$($requirement.Key)' to Gateway User Secrets. Check dotnet User Secrets for GuardianEye.Gateway, then rerun scripts/republish-all.ps1. The ID value was not printed."
        }
        $Secrets[$requirement.Key] = ([string]$value).Trim()
        Write-Host "  Set $($requirement.Key) in Gateway User Secrets."
    }
}
