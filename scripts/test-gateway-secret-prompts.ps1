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
    'GuardianEye:Epic:RedirectUri' = 'https://synthetic.example/callback'
    'GuardianEye:Epic:Systems:0:FhirBase' = 'https://fhir.synthetic.example/r4'
    'GuardianEye:Epic:Systems:0:ClientId' = 'synthetic-public-client-id'
    'GuardianEye:Epic:Systems:0:PublicClient' = 'true'
}
Assert-True (Test-GatewayEpicConfigured -Secrets $epic) 'configured Epic systems satisfy the shared configuration predicate'
Assert-True (-not (Test-GatewayEpicConfigured -Secrets @{ 'GuardianEye:Epic:RedirectUri' = 'https://synthetic.example/callback' })) 'Epic configuration requires at least one FHIR system'
Assert-True (-not (Test-GatewayEpicConfigured -Secrets @{ 'GuardianEye:Epic:Systems:0:FhirBase' = 'https://fhir.synthetic.example/r4' })) 'Epic configuration requires an HTTPS callback'
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:Epic:TokenProjectId') 'configured public Epic clients need the token project but no client ID or secret BWS reference'
$epic['GuardianEye:Epic:Systems:0:PublicClient'] = 'false'
$epic['GuardianEye:Epic:ClientSecretId'] = 'synthetic-epic-default-secret-id'
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:Epic:TokenProjectId|GuardianEye:Epic:ClientSecretId') 'a configured legacy Epic default secret satisfies confidential systems that do not override it'
$epic.Remove('GuardianEye:Epic:ClientSecretId')
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:Epic:TokenProjectId|GuardianEye:Epic:Systems:0:ClientSecretId') 'confidential Epic systems without a default secret require their per-system secret ID'
$epic['GuardianEye:Epic:ClientIdSecretId'] = 'synthetic-epic-default-client-id-ref'
$epic['GuardianEye:Epic:Systems:0:ClientIdSecretId'] = 'synthetic-epic-system-client-id-ref'
$epicRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $epic
Assert-True (($epicRequirements.Key -join '|') -eq 'GuardianEye:Database:ConnectionStringSecretId|GuardianEye:Epic:TokenProjectId|GuardianEye:Epic:ClientIdSecretId|GuardianEye:Epic:Systems:0:ClientIdSecretId|GuardianEye:Epic:Systems:0:ClientSecretId') 'configured Epic client-ID BWS references remain in the manifest for reprompt-all'

# Epic prompts name each system by its configured Name and FHIR host, not just its index.
$labelled = @{
    'GuardianEye:Database:ConnectionStringSecretId' = 'synthetic-database-id'
    'GuardianEye:Epic:RedirectUri' = 'https://synthetic.example/callback'
    'GuardianEye:Epic:Systems:0:FhirBase' = 'https://fhir.first.synthetic.example/r4'
    'GuardianEye:Epic:Systems:0:Name' = 'First Synthetic Health'
    'GuardianEye:Epic:Systems:1:FhirBase' = 'https://fhir.second.synthetic.example/r4'
}
$labelRequirements = Get-GatewayBwsIdentifierRequirements -Secrets $labelled
$firstPurpose = ($labelRequirements | Where-Object Key -eq 'GuardianEye:Epic:Systems:0:ClientSecretId').Purpose
$secondPurpose = ($labelRequirements | Where-Object Key -eq 'GuardianEye:Epic:Systems:1:ClientSecretId').Purpose
Assert-True ($firstPurpose -eq 'Epic client secret for system 0 (First Synthetic Health, fhir.first.synthetic.example)') 'a named Epic system is identified by name and FHIR host in its prompt'
Assert-True ($secondPurpose -eq 'Epic client secret for system 1 (fhir.second.synthetic.example)') 'an unnamed Epic system is identified by its FHIR host in its prompt'

# Epic system names are optional plain settings: prompted only when missing, and a blank answer skips.
$nameSecrets = @{
    'GuardianEye:Epic:RedirectUri' = 'https://synthetic.example/callback'
    'GuardianEye:Epic:Systems:0:FhirBase' = 'https://fhir.first.synthetic.example/r4'
    'GuardianEye:Epic:Systems:0:Name' = 'First Synthetic Health'
    'GuardianEye:Epic:Systems:1:FhirBase' = 'https://fhir.second.synthetic.example/r4'
    'GuardianEye:Epic:Systems:2:FhirBase' = 'https://fhir.third.synthetic.example/r4'
}
$nameRequirements = Get-GatewayEpicSystemNameRequirements -Secrets $nameSecrets
Assert-True (($nameRequirements.Key -join '|') -eq 'GuardianEye:Epic:Systems:0:Name|GuardianEye:Epic:Systems:1:Name|GuardianEye:Epic:Systems:2:Name') 'every configured Epic system gets a name requirement'
Assert-True (@(Get-GatewayEpicSystemNameRequirements -Secrets @{ 'GuardianEye:Epic:Systems:0:FhirBase' = 'https://fhir.synthetic.example/r4' }).Count -eq 0) 'no name prompts without a configured Epic callback'

$namePrompted = [System.Collections.Generic.List[string]]::new()
$nameSaved = [System.Collections.Generic.Dictionary[string,string]]::new()
$namePrompt = {
    param($key, $purpose, $current)
    $namePrompted.Add($key)
    if ($key -like '*:1:Name') { return '  Second Synthetic Clinic  ' }
    return ''
}
$nameSave = {
    param($key, $value, $projectPath)
    $nameSaved[$key] = $value
}
Set-GatewayEpicSystemNames -Secrets $nameSecrets -Project $project -PromptForName $namePrompt -SaveUserSecret $nameSave 6>&1 | Out-Null
Assert-True (($namePrompted -join '|') -eq 'GuardianEye:Epic:Systems:1:Name|GuardianEye:Epic:Systems:2:Name') 'only missing system names are prompted'
Assert-True ($nameSaved.Count -eq 1 -and $nameSaved['GuardianEye:Epic:Systems:1:Name'] -eq 'Second Synthetic Clinic') 'a trimmed answer is saved and a blank answer saves nothing'
Assert-True ($nameSecrets['GuardianEye:Epic:Systems:1:Name'] -eq 'Second Synthetic Clinic' -and -not $nameSecrets.ContainsKey('GuardianEye:Epic:Systems:2:Name')) 'the in-memory settings follow what was saved'

$namePrompted.Clear(); $nameSaved.Clear()
Set-GatewayEpicSystemNames -Secrets $nameSecrets -Project $project -RepromptAll -PromptForName $namePrompt -SaveUserSecret $nameSave 6>&1 | Out-Null
Assert-True ($namePrompted.Count -eq 3) 'reprompt-all asks about every system, including ones already named'
Assert-True ($nameSecrets['GuardianEye:Epic:Systems:0:Name'] -eq 'First Synthetic Health') 'a blank answer during reprompt-all keeps the existing name'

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
