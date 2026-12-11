# Keep this manifest aligned with the BWS identifiers read by GuardianEye.Gateway
# and copied by install-gateway-service.ps1. Update it in the same change that
# adds, renames, or removes a Gateway BWS secret/project ID requirement.
$script:GatewayBwsIdentifierManifest = @{
    Database = 'GuardianEye:Database:ConnectionStringSecretId'
    Epic = @{
        ClientIdSecretId = 'GuardianEye:Epic:ClientIdSecretId'
        ClientSecretId = 'GuardianEye:Epic:ClientSecretId'
        TokenProjectId = 'GuardianEye:Epic:TokenProjectId'
        SystemClientIdSecretId = 'GuardianEye:Epic:Systems:<n>:ClientIdSecretId'
        SystemClientSecretId = 'GuardianEye:Epic:Systems:<n>:ClientSecretId'
    }
    Plaid = @{
        ClientIdSecretId = 'GuardianEye:Plaid:ClientIdSecretId'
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
        $script:GatewayBwsIdentifierManifest.Plaid.ClientIdSecretId,
        $script:GatewayBwsIdentifierManifest.Plaid.ClientSecretSecretId,
        $script:GatewayBwsIdentifierManifest.Plaid.TokenProjectId
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($Secrets[$_]) }
    if ($plaidConfigured) {
        # Keep already-configured legacy BWS client-ID references eligible for force-all updates.
        if (-not [string]::IsNullOrWhiteSpace($Secrets[$script:GatewayBwsIdentifierManifest.Plaid.ClientIdSecretId])) {
            & $add $script:GatewayBwsIdentifierManifest.Plaid.ClientIdSecretId 'Plaid client ID reference'
        }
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

        $defaultClientIdSecretIdKey = $script:GatewayBwsIdentifierManifest.Epic.ClientIdSecretId
        if (-not [string]::IsNullOrWhiteSpace($Secrets[$defaultClientIdSecretIdKey])) {
            & $add $defaultClientIdSecretIdKey 'Epic default client ID reference'
        }

        $defaultClientSecretIdKey = $script:GatewayBwsIdentifierManifest.Epic.ClientSecretId
        $defaultClientSecretConfigured = -not [string]::IsNullOrWhiteSpace($Secrets[$defaultClientSecretIdKey])
        foreach ($index in $systemIndexes) {
            $prefix = "GuardianEye:Epic:Systems:${index}:"
            $systemClientIdSecretIdKey = $script:GatewayBwsIdentifierManifest.Epic.SystemClientIdSecretId -replace '<n>', [string]$index
            if (-not [string]::IsNullOrWhiteSpace($Secrets[$systemClientIdSecretIdKey])) {
                & $add $systemClientIdSecretIdKey "Epic client ID reference for system $index"
            }

            $systemClientSecretIdKey = $script:GatewayBwsIdentifierManifest.Epic.SystemClientSecretId -replace '<n>', [string]$index
            $publicClient = [string]::Equals([string]$Secrets["${prefix}PublicClient"], 'true', [StringComparison]::OrdinalIgnoreCase)
            if (-not $publicClient) {
                if (-not [string]::IsNullOrWhiteSpace($Secrets[$systemClientSecretIdKey])) {
                    & $add $systemClientSecretIdKey "Epic client secret for system $index"
                } elseif ($defaultClientSecretConfigured) {
                    & $add $defaultClientSecretIdKey 'Epic default client secret'
                } else {
                    & $add $systemClientSecretIdKey "Epic client secret for system $index"
                }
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

function Save-GatewayUserSecret {
    param(
        [Parameter(Mandatory)][string]$Key,
        [Parameter(Mandatory)][string]$Value,
        [Parameter(Mandatory)][string]$ProjectPath
    )

    $saveOutput = @(& dotnet user-secrets set $Key $Value --project $ProjectPath 2>&1)
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        $diagnostic = [string]::Join(" ", [string[]]$saveOutput)
        if ([string]::IsNullOrWhiteSpace($diagnostic)) { $diagnostic = "dotnet returned no diagnostic output." }
        $diagnostic = $diagnostic.Replace($Value, "<redacted secret value>")
        throw "dotnet user-secrets set failed for '$Key' (exit code $exitCode): $diagnostic The secret value was not printed. Next: verify the Gateway project path and User Secrets configuration, then retry the command."
    }
}

function Save-GatewayBwsIdentifier {
    param(
        [Parameter(Mandatory)][string]$Key,
        [Parameter(Mandatory)][string]$Value,
        [Parameter(Mandatory)][string]$ProjectPath
    )

    Save-GatewayUserSecret -Key $Key -Value $Value -ProjectPath $ProjectPath
}

function Set-GatewayBwsIdentifiers {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Secrets,
        [Parameter(Mandatory)][string]$Project,
        [switch]$RepromptAll,
        [scriptblock]$PromptForId = { param($key, $purpose) Read-GatewayBwsIdentifier -Key $key -Purpose $purpose },
        [scriptblock]$SaveUserSecret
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

        $normalizedValue = ([string]$value).Trim()
        try {
            if ($SaveUserSecret) { & $SaveUserSecret $requirement.Key $normalizedValue $Project }
            else { Save-GatewayBwsIdentifier -Key $requirement.Key -Value $normalizedValue -ProjectPath $Project }
        }
        catch {
            $cause = $_.Exception.Message
            if ([string]::IsNullOrWhiteSpace($cause)) { $cause = 'dotnet user-secrets returned no diagnostic detail.' }
            $cause = $cause.Replace($normalizedValue, '<redacted BWS ID>')
            throw "Could not save '$($requirement.Key)' to Gateway User Secrets. Cause: $cause Next: verify the Gateway project path and User Secrets configuration, then rerun scripts/republish-all.ps1. The BWS ID was not printed."
        }
        $Secrets[$requirement.Key] = ([string]$value).Trim()
        Write-Host "  Set $($requirement.Key) in Gateway User Secrets."
    }
}

function Read-GatewayUserSecrets {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$ProjectPath)

    $secretLines = @(& dotnet user-secrets list --project $ProjectPath 2>&1)
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        $diagnosticLines = foreach ($line in $secretLines) {
            $text = [string]$line
            if ($text -match '^(?<key>[^=]+?) = ') { "$($Matches.key) = <redacted value>" }
            else { $text }
        }
        $diagnostic = [string]::Join(" ", [string[]]$diagnosticLines)
        if ([string]::IsNullOrWhiteSpace($diagnostic)) { $diagnostic = "dotnet returned no diagnostic output." }
        throw "Could not read Gateway User Secrets for project '$ProjectPath' (dotnet exit code $exitCode): $diagnostic Next: verify the .NET SDK, Gateway project path, and User Secrets configuration, then rerun scripts/republish-all.ps1."
    }

    $secrets = @{}
    foreach ($line in $secretLines) {
        if ([string]$line -match '^(?<key>.+?) = (?<value>.*)$') { $secrets[$Matches.key] = $Matches.value }
    }
    return ,$secrets
}
