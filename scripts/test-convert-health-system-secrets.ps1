#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'convert-health-system-secrets.ps1')

$legacy = @{
    'Gateway:PublicUrl' = 'https://gateway.example.invalid'
    'GuardianEye:Epic:RedirectUri' = 'https://gateway.example.invalid/epic/callback'
    'GuardianEye:Epic:TokenProjectId' = 'synthetic-token-project'
    'GuardianEye:Epic:Systems:0:Name' = 'First Clinic'
    'GuardianEye:Epic:Systems:0:FhirBase' = 'https://first.example.invalid/r4'
    'GuardianEye:Epic:Systems:7:FhirBase' = 'https://second.example.invalid/r4'
    'GuardianEye:Epic:Systems:7:PublicClient' = 'true'
    'GuardianEye:Epic:Systems:7:ClientId' = 'synthetic-client-id'
}
$converted = Convert-HealthSystemSecrets $legacy -ReadName { 'Second Practice' } -ReadSlug { '' }
if ($converted['GuardianEye:HealthSystems:Systems:second-practice:ClientId'] -ne 'synthetic-client-id' -or
    $converted['GuardianEye:HealthSystems:Systems:second-practice:Name'] -ne 'Second Practice' -or
    $converted['GuardianEye:HealthSystems:Systems:second-practice:PublicClient'] -ne 'true' -or
    $converted['GuardianEye:HealthSystems:Systems:first-clinic:FhirBase'] -ne 'https://first.example.invalid/r4' -or
    $converted['GuardianEye:HealthSystems:RedirectUri'] -ne 'https://gateway.example.invalid/health-systems/callback' -or
    $converted['Gateway:PublicUrl'] -ne $legacy['Gateway:PublicUrl'] -or
    ($converted.Keys -like 'GuardianEye:Epic:*')) {
    throw 'The conversion did not preserve the gapped provider configuration and move its callback.'
}
$again = Convert-HealthSystemSecrets $converted -ReadSlug { throw 'Unexpected prompt on repeat conversion.' }
if (Compare-Object @($again.GetEnumerator() | Sort-Object Key) @($converted.GetEnumerator() | Sort-Object Key) -Property Key, Value) {
    throw 'Repeat conversion changed the configuration.'
}
try {
    Convert-HealthSystemSecrets $legacy -ReadName { 'Second Practice' } -ReadSlug { 'same-clinic' } | Out-Null
    throw 'Expected slug collision to stop the conversion.'
} catch {
    if ($_.Exception.Message -notlike '*already in use*') { throw }
}
$path = [IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $legacy))
    Write-ConvertedHealthSystemSecrets $path $converted
    $saved = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
    if ($saved['GuardianEye:HealthSystems:Systems:second-practice:ClientId'] -ne 'synthetic-client-id' -or
        ($saved.Keys -like 'GuardianEye:Epic:*')) {
        throw 'The converted settings were not written to the private file.'
    }
} finally {
    Remove-Item -LiteralPath $path
}
Write-Host 'Health system secret conversion checks passed.'
