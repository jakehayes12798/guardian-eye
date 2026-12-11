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

$project = Join-Path $env:TEMP 'GuardianEye.Gateway.Tests'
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
    'GuardianEye:Plaid:ClientSecretSecretId',
    'GuardianEye:Plaid:TokenProjectId'
)
Assert-True (($requirements.Key -join '|') -eq ($expected -join '|')) 'the explicit manifest resolves database and configured Plaid BWS IDs without prompting for its direct client ID'
$databaseOnly = Get-GatewayBwsIdentifierRequirements -Secrets @{ 'GuardianEye:Database:ConnectionStringSecretId' = 'synthetic-database-id' }
Assert-True (($databaseOnly.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId') 'unset optional integrations do not add prompts'
$epic = @{
    'GuardianEye:Database:ConnectionStringSecretId' = 'synthetic-database-id'
    'GuardianEye:Epic:RedirectUri' = 'https://synthetic.example/callback'
    'GuardianEye:Epic:Systems:0:FhirBase' = 'https://fhir.synthetic.example/r4'
    'GuardianEye:Epic:Systems:0:ClientId' = 'synthetic-public-client-id'
    'GuardianEye:Epic:Systems:0:PublicClient' = 'true'
}
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:Epic:TokenProjectId') 'configured public Epic clients need the token project but no client ID or secret BWS reference'
$epic['GuardianEye:Epic:Systems:0:PublicClient'] = 'false'
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:Epic:TokenProjectId|GuardianEye:Epic:Systems:0:ClientSecretId') 'configured confidential Epic clients require a per-system client secret ID'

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
$prompted.Clear(); $saved.Clear()
$null = Set-GatewayBwsIdentifiers -Secrets $secrets -Project $project -RepromptAll -PromptForId $prompt -SaveUserSecret $save
Assert-True (($prompted -join '|') -eq ($expected -join '|')) 'force-all prompts for every applicable ID, including existing values'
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
