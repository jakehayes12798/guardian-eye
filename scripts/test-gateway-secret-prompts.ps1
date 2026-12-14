$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'gateway-secret-prompts.ps1')

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Assertion failed: $Message" }
}

function New-TestSecrets {
    return @{
        'GuardianEye:Database:ConnectionStringSecretId' = 'synthetic-database-id'
        'GuardianEye:Plaid:ClientId' = 'synthetic-plaid-client-id'
    }
}

$project = Join-Path ([System.IO.Path]::GetTempPath()) 'GuardianEye.Gateway.Tests'
$saved = [System.Collections.Generic.List[string]]::new()
$prompted = [System.Collections.Generic.List[string]]::new()
$prompt = {
    param($key, $purpose)
    $prompted.Add($key)
    return "synthetic-value-for-$key"
}
$save = {
    param($key, $value, $projectPath)
    Assert-True ($projectPath -eq $project) 'the configured Gateway project is passed to the save action'
    $saved.Add($key)
}

# Missing-only prompts only for missing Plaid IDs, and persists each answer.
$secrets = New-TestSecrets
$requirements = Get-GatewayBwsIdentifierRequirements -Secrets $secrets
$expected = @(
    'GuardianEye:Database:ConnectionStringSecretId',
    'GuardianEye:Plaid:ClientIdSecretId',
    'GuardianEye:Plaid:ClientSecretSecretId',
    'GuardianEye:Plaid:TokenProjectId'
)
$directClientIdRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $secrets
Assert-True (($directClientIdRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:Plaid:ClientSecretSecretId|GuardianEye:Plaid:TokenProjectId') 'a direct Plaid client ID is not treated as a BWS reference'
$secrets['GuardianEye:Plaid:ClientIdSecretId'] = 'synthetic-plaid-client-id-ref'
$requirements = Get-GatewayBwsIdentifierRequirements -Secrets $secrets
Assert-True (($requirements.Key -join '|') -eq ($expected -join '|')) 'an existing legacy Plaid client-ID BWS reference remains in the manifest for reprompt-all'
$databaseOnly = Get-GatewayBwsIdentifierRequirements -Secrets @{ 'GuardianEye:Database:ConnectionStringSecretId' = 'synthetic-database-id' }
Assert-True (($databaseOnly.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId') 'unset optional integrations do not add prompts'
$epic = @{
    'GuardianEye:Database:ConnectionStringSecretId' = 'synthetic-database-id'
    'GuardianEye:HealthSystems:RedirectUri' = 'https://synthetic.example/callback'
    'GuardianEye:HealthSystems:Systems:first-clinic:FhirBase' = 'https://fhir.synthetic.example/r4'
    'GuardianEye:HealthSystems:Systems:first-clinic:Name' = 'Synthetic Clinic'
    'GuardianEye:HealthSystems:Systems:first-clinic:ClientId' = 'synthetic-public-client-id'
    'GuardianEye:HealthSystems:Systems:first-clinic:PublicClient' = 'true'
}
Assert-True (Test-GatewayHealthSystemsConfigured -Secrets $epic) 'configured Epic systems satisfy the shared configuration predicate'
Assert-True (-not (Test-GatewayHealthSystemsConfigured -Secrets @{ 'GuardianEye:HealthSystems:RedirectUri' = 'https://synthetic.example/callback' })) 'Epic configuration requires at least one FHIR system'
Assert-True (-not (Test-GatewayHealthSystemsConfigured -Secrets @{ 'GuardianEye:HealthSystems:Systems:first-clinic:FhirBase' = 'https://fhir.synthetic.example/r4' })) 'Epic configuration requires an HTTPS callback'
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:HealthSystems:TokenProjectId') 'configured public Epic clients need the token project but no client ID or secret BWS reference'
$epic['GuardianEye:HealthSystems:Systems:first-clinic:PublicClient'] = 'false'
$epic['GuardianEye:HealthSystems:ClientSecretId'] = 'synthetic-epic-default-secret-id'
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:HealthSystems:TokenProjectId|GuardianEye:HealthSystems:ClientSecretId') 'a configured legacy Epic default secret satisfies confidential systems that do not override it'
$epic.Remove('GuardianEye:HealthSystems:ClientSecretId')
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:HealthSystems:TokenProjectId|GuardianEye:HealthSystems:Systems:first-clinic:ClientSecretId') 'confidential Epic systems without a default secret require their per-system secret ID'
$epic['GuardianEye:HealthSystems:ClientIdSecretId'] = 'synthetic-epic-default-client-id-ref'
$epic['GuardianEye:HealthSystems:Systems:first-clinic:ClientIdSecretId'] = 'synthetic-epic-system-client-id-ref'
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:HealthSystems:TokenProjectId|GuardianEye:HealthSystems:ClientIdSecretId|GuardianEye:HealthSystems:Systems:first-clinic:ClientIdSecretId|GuardianEye:HealthSystems:Systems:first-clinic:ClientSecretId') 'configured Epic client-ID BWS references remain in the manifest for reprompt-all'

# Epic prompts name each system by its configured Name and FHIR host, not just its index.
$labelled = @{
    'GuardianEye:Database:ConnectionStringSecretId' = 'synthetic-database-id'
    'GuardianEye:HealthSystems:RedirectUri' = 'https://synthetic.example/callback'
    'GuardianEye:HealthSystems:Systems:first-clinic:FhirBase' = 'https://fhir.first.synthetic.example/r4'
    'GuardianEye:HealthSystems:Systems:first-clinic:Name' = 'First Synthetic Health'
    'GuardianEye:HealthSystems:Systems:second-clinic:Name' = 'Second Synthetic Health'
    'GuardianEye:HealthSystems:Systems:second-clinic:FhirBase' = 'https://fhir.second.synthetic.example/r4'
}
$labelRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $labelled
$firstPurpose = ($labelRequirements | Where-Object Key -eq 'GuardianEye:HealthSystems:Systems:first-clinic:ClientSecretId').Purpose
$secondPurpose = ($labelRequirements | Where-Object Key -eq 'GuardianEye:HealthSystems:Systems:second-clinic:ClientSecretId').Purpose
Assert-True ($firstPurpose -eq 'Health portal client secret for First Synthetic Health (fhir.first.synthetic.example)') 'a named Epic system is identified by name and FHIR host in its prompt'
Assert-True ($secondPurpose -eq 'Health portal client secret for Second Synthetic Health (fhir.second.synthetic.example)') 'a second system gets its own name and FHIR host in the prompt'

# The release entry point must gather IDs before the password prompt, service stop and migration.
$releaseScript = Get-Content (Join-Path $PSScriptRoot 'republish-all.ps1') -Raw
$promptPosition = $releaseScript.IndexOf('Set-GatewayBwsIdentifiers', [StringComparison]::Ordinal)
$passwordPosition = $releaseScript.IndexOf('Password for the Postgres superuser', [StringComparison]::Ordinal)
$stopPosition = $releaseScript.IndexOf("Write-Step 'Stopping running Lens processes'", [StringComparison]::Ordinal)
$migrationPosition = $releaseScript.IndexOf("Write-Step 'Applying core, pets, health and finance migrations'", [StringComparison]::Ordinal)
Assert-True ($promptPosition -ge 0 -and $passwordPosition -gt $promptPosition -and $stopPosition -gt $passwordPosition -and $migrationPosition -gt $stopPosition) 'all prompts happen before password entry, service stops and migrations'

$prompted.Clear(); $saved.Clear()
$output = @(Set-GatewayBwsIdentifiers -Secrets $secrets -Project $project -PromptForId $prompt -SaveUserSecret $save 6>&1 | Out-String)
Assert-True (($prompted -join '|') -eq 'GuardianEye:Plaid:ClientSecretSecretId|GuardianEye:Plaid:TokenProjectId') 'missing-only prompts for just the unset applicable IDs'
Assert-True (($saved -join '|') -eq ($prompted -join '|')) 'missing IDs are saved to Gateway User Secrets'
Assert-True ($secrets['GuardianEye:Plaid:TokenProjectId'] -eq 'synthetic-value-for-GuardianEye:Plaid:TokenProjectId') 'saved IDs update the in-memory settings used by the release'
Assert-True (-not ($output -match 'synthetic-value-for-')) 'entered IDs are not printed'

# Force-all prompts for every applicable ID, including the ones already set.
$secrets = New-TestSecrets
$secrets['GuardianEye:Plaid:ClientIdSecretId'] = 'synthetic-existing-client-id-ref'
$prompted.Clear(); $saved.Clear()
$null = Set-GatewayBwsIdentifiers -Secrets $secrets -Project $project -RepromptAll -PromptForId $prompt -SaveUserSecret $save
Assert-True (($prompted -join '|') -eq ($expected -join '|')) 'force-all prompts for every applicable ID, including configured legacy client-ID references'
Assert-True (($saved -join '|') -eq ($expected -join '|')) 'force-all replaces every applicable Gateway User Secret'

# Blank input and cancellation both name the missing key and stop before saving.
foreach ($case in @(
    @{ Name = 'blank'; Answer = { param($key, $purpose) '  ' } },
    @{ Name = 'cancelled'; Answer = { param($key, $purpose) $null } }
)) {
    $secrets = @{}
    $saved.Clear()
    $failure = $null
    try { Set-GatewayBwsIdentifiers -Secrets $secrets -Project $project -PromptForId $case.Answer -SaveUserSecret $save }
    catch { $failure = $_.Exception.Message }
    Assert-True ($failure -like "*GuardianEye:Database:ConnectionStringSecretId*") "$($case.Name) input identifies the setting that must be provided"
    Assert-True ($failure -like '*No services were stopped and no migrations were run*') "$($case.Name) input confirms it stopped before release side effects"
    Assert-True ($saved.Count -eq 0) "$($case.Name) input does not save a blank value"
}

Write-Host 'Gateway secret prompt checks passed.'

# Use a fake dotnet command to cover successful and failed User Secrets reads and writes.
$script:FailUserSecretsList = $false
function dotnet {
    if ($args[1] -eq 'list') {
        if ($script:FailUserSecretsList) {
            Write-Output 'synthetic User Secrets read failure detail'
            Write-Output 'GuardianEye:Plaid:ClientSecret = synthetic-sensitive-value'
            $global:LASTEXITCODE = 23
        } else {
            Write-Output 'GuardianEye:Database:ConnectionStringSecretId = synthetic-database-id'
            $global:LASTEXITCODE = 0
        }
    } else {
        Write-Output 'synthetic User Secrets write failure detail'
        $global:LASTEXITCODE = 23
    }
}
$loadedSecrets = Read-GatewayUserSecrets -ProjectPath $project
Assert-True ($loadedSecrets['GuardianEye:Database:ConnectionStringSecretId'] -eq 'synthetic-database-id') 'successful User Secrets reads load key-value pairs'
$script:FailUserSecretsList = $true
$readFailure = $null
try { $null = Read-GatewayUserSecrets -ProjectPath $project }
catch { $readFailure = $_.Exception.Message }
Assert-True ($readFailure -like '*synthetic User Secrets read failure detail*') 'a User Secrets read failure preserves its diagnostic cause'
Assert-True ($readFailure -like '*verify the .NET SDK, Gateway project path, and User Secrets configuration*') 'a User Secrets read failure explains the next step'
Assert-True (-not ($readFailure -match 'synthetic-sensitive-value')) 'a User Secrets read failure redacts values from list output'

# Save failures preserve the cause while redacting the entered BWS ID.
$failureValue = 'synthetic-bws-id-must-not-be-printed'
$failure = $null
try {
    Set-GatewayBwsIdentifiers -Secrets @{} -Project $project -PromptForId { param($key, $purpose) $failureValue }
} catch { $failure = $_.Exception.Message }
Remove-Item Function:\dotnet -ErrorAction SilentlyContinue
Assert-True ($failure -like '*synthetic User Secrets write failure detail*') 'a User Secrets save failure includes its actionable diagnostic cause'
Assert-True ($failure -like '*verify the Gateway project path and User Secrets configuration*') 'a User Secrets save failure explains the next step'
Assert-True (-not ($failure -match [regex]::Escape($failureValue))) 'a User Secrets save failure never prints the entered ID'
