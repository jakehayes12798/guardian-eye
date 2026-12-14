# Keep this manifest aligned with the BWS identifiers read by GuardianEye.Gateway
# and copied by install-gateway-service.ps1. Update it in the same change that
# adds, renames, or removes a Gateway BWS secret/project ID requirement.
$script:GatewayBwsIdentifierManifest = @{
    Database = 'GuardianEye:Database:ConnectionStringSecretId'
    Documents = 'GuardianEye:Documents:EncryptionKeySecretId'
    HealthSystems = @{
        ClientIdSecretId = 'GuardianEye:HealthSystems:ClientIdSecretId'
        ClientSecretId = 'GuardianEye:HealthSystems:ClientSecretId'
        TokenProjectId = 'GuardianEye:HealthSystems:TokenProjectId'
        SystemClientIdSecretId = 'GuardianEye:HealthSystems:Systems:<slug>:ClientIdSecretId'
        SystemClientSecretId = 'GuardianEye:HealthSystems:Systems:<slug>:ClientSecretId'
    }
    Plaid = @{
        ClientIdSecretId = 'GuardianEye:Plaid:ClientIdSecretId'
        ClientSecretSecretId = 'GuardianEye:Plaid:ClientSecretSecretId'
        TokenProjectId = 'GuardianEye:Plaid:TokenProjectId'
    }
}

function Get-ConfiguredHealthSystemSlugs {
    # Slugs <slug> of every GuardianEye:HealthSystems:Systems:<slug>:FhirBase that has a value.
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Secrets)

    return @(
        $Secrets.Keys | ForEach-Object {
            if ($_ -match '^GuardianEye:HealthSystems:Systems:(?<slug>[a-z0-9]+(?:-[a-z0-9]+)*):FhirBase$' -and -not [string]::IsNullOrWhiteSpace($Secrets[$_])) {
                $Matches.slug
            }
        } | Sort-Object -Unique
    )
}

function Get-HealthSystemLabel {
    # Show the configured display name and FHIR host in secret prompts.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][hashtable]$Secrets,
        [Parameter(Mandatory)][string]$Slug
    )

    $name = [string]$Secrets["GuardianEye:HealthSystems:Systems:${Slug}:Name"]
    $fhirBase = [string]$Secrets["GuardianEye:HealthSystems:Systems:${Slug}:FhirBase"]
    $uri = $null
    $hostName = ''
    if ([Uri]::TryCreate($fhirBase, [UriKind]::Absolute, [ref]$uri)) { $hostName = $uri.Host }

    if (-not $name.Trim()) { throw "Missing display name for health system '$Slug'. Set its Name in Gateway User Secrets before publishing." }
    if ($hostName) { return "$($name.Trim()) ($hostName)" }
    return $name.Trim()
}

function Test-GatewayHealthSystemsConfigured {
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Secrets)

    $systemSlugs = @(Get-ConfiguredHealthSystemSlugs -Secrets $Secrets)
    return $systemSlugs.Count -gt 0 -and
        $Secrets.ContainsKey('GuardianEye:HealthSystems:RedirectUri') -and
        $Secrets['GuardianEye:HealthSystems:RedirectUri'] -match '^https://'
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

    # Document encryption is enabled by its key reference and can be reprompted when configured.
    if (-not [string]::IsNullOrWhiteSpace($Secrets[$script:GatewayBwsIdentifierManifest.Documents])) {
        & $add $script:GatewayBwsIdentifierManifest.Documents 'document encryption key reference'
    }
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
    $systemSlugs = @(Get-ConfiguredHealthSystemSlugs -Secrets $Secrets)
    $healthSystemsConfigured = Test-GatewayHealthSystemsConfigured -Secrets $Secrets
    if ($healthSystemsConfigured) {
        & $add $script:GatewayBwsIdentifierManifest.HealthSystems.TokenProjectId 'Health portal refresh-token project'

        $defaultClientIdSecretIdKey = $script:GatewayBwsIdentifierManifest.HealthSystems.ClientIdSecretId
        if (-not [string]::IsNullOrWhiteSpace($Secrets[$defaultClientIdSecretIdKey])) {
            & $add $defaultClientIdSecretIdKey 'Health portal default client ID reference'
        }

        $defaultClientSecretIdKey = $script:GatewayBwsIdentifierManifest.HealthSystems.ClientSecretId
        $defaultClientSecretConfigured = -not [string]::IsNullOrWhiteSpace($Secrets[$defaultClientSecretIdKey])
        foreach ($slug in $systemSlugs) {
            $prefix = "GuardianEye:HealthSystems:Systems:${slug}:"
            $systemLabel = Get-HealthSystemLabel -Secrets $Secrets -Slug $slug
            $systemClientIdSecretIdKey = $script:GatewayBwsIdentifierManifest.HealthSystems.SystemClientIdSecretId -replace '<slug>', [string]$slug
            if (-not [string]::IsNullOrWhiteSpace($Secrets[$systemClientIdSecretIdKey])) {
                & $add $systemClientIdSecretIdKey "Health portal client ID reference for $systemLabel"
            }

            $systemClientSecretIdKey = $script:GatewayBwsIdentifierManifest.HealthSystems.SystemClientSecretId -replace '<slug>', [string]$slug
            $publicClient = [string]::Equals([string]$Secrets["${prefix}PublicClient"], 'true', [StringComparison]::OrdinalIgnoreCase)
            if (-not $publicClient) {
                if (-not [string]::IsNullOrWhiteSpace($Secrets[$systemClientSecretIdKey])) {
                    & $add $systemClientSecretIdKey "Health portal client secret for $systemLabel"
                } elseif ($defaultClientSecretConfigured) {
                    & $add $defaultClientSecretIdKey 'Health portal default client secret'
                } else {
                    & $add $systemClientSecretIdKey "Health portal client secret for $systemLabel"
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
