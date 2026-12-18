$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/setup-guardianeye.ps1')

$script:settings = @{}
$script:answers = [Collections.Generic.Queue[string]]::new()
$script:writes = [Collections.Generic.List[string]]::new()
$script:applied = [Collections.Generic.List[string]]::new()
$script:verified = $false

function dotnet {
    $global:LASTEXITCODE = 0
    if ($args[0] -eq 'user-secrets' -and $args[1] -eq 'list') {
        foreach ($item in $script:settings.GetEnumerator()) { "$($item.Key) = $($item.Value)" }
    } elseif ($args[0] -eq 'user-secrets' -and $args[1] -eq 'set') {
        $script:settings[$args[2]] = $args[3]
        $script:writes.Add($args[2])
    } elseif ($args[0] -eq 'run' -and $args[-1] -eq '--verify-setup') {
        $global:LASTEXITCODE = 1
        'Synthetic build warning', '[', '{"check":"core migrations","passed":false,"message":"Pending migrations for core"}', ']'
    } else { throw 'Test refused to run an unexpected dotnet command.' }
}

function Read-Host {
    param($Prompt)
    if (-not $script:answers.Count) { throw "Unexpected setup prompt: $Prompt" }
    return $script:answers.Dequeue()
}

function Assert-Setup($Condition, $Message) {
    if (-not $Condition) { throw $Message }
}

function Assert-SetupError([scriptblock]$Action, [string]$Pattern) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -like $Pattern) { return }
        throw
    }
    throw "Expected a setup failure matching '$Pattern'."
}

foreach ($value in 'https://id.example.invalid/', 'https://gateway.example.invalid') {
    Assert-Setup (Test-SetupHttpsOrigin $value) 'Expected a valid HTTPS origin.'
}
foreach ($value in 'https://example.invalid/a/..', 'https://bad@example.invalid', 'http://example.invalid', 'https://example.invalid/?bad', 'https://localhost') {
    Assert-Setup (-not (Test-SetupHttpsOrigin $value)) 'Unsafe or malformed origin was accepted.'
}
foreach ($answer in 'https://id.example.invalid/', 'https://gateway.example.invalid', 'https://id.example.invalid/|test|owner', 'Synthetic owner', 'write') {
    $script:answers.Enqueue($answer)
}
$created = Set-SetupGatewaySettings 'synthetic-project'
Assert-Setup ($created['Gateway:Audience'] -eq 'https://gateway.example.invalid/mcp') 'The API audience did not match the connector URL.'
Assert-Setup ($script:writes.Count -eq 6) 'The wizard did not save exactly the required settings.'
$script:writes.Clear()
$null = Set-SetupGatewaySettings 'synthetic-project'
Assert-Setup ($script:writes.Count -eq 0) 'Rerunning setup rewrote completed settings.'
$script:settings['Gateway:Audience'] = 'https://other.example.invalid/mcp'
Assert-SetupError { Set-SetupGatewaySettings 'synthetic-project' } '*Gateway:Audience differs*Compare*'
Assert-Setup ($script:writes.Count -eq 0) 'The wizard changed a conflicting existing audience.'
$script:settings['Gateway:Audience'] = 'https://gateway.example.invalid/mcp'
$script:settings['Gateway:Users:0:Subject'] = 'https://wrong.example.invalid/|test|owner'
Assert-SetupError { Set-SetupGatewaySettings 'synthetic-project' } '*exact Auth0 issuer*rerun setup*'

$report = @(Get-SetupReport 'synthetic-project' 'synthetic-documents')
Assert-Setup ($report.Count -eq 1 -and $report[0].check -eq 'core migrations' -and -not $report[0].passed) 'Could not read the redacted setup report after a failed check.'

$step = {
    Invoke-SetupStep 'Synthetic service' { $script:verified } {
        $script:applied.Add('service')
        $script:verified = $true
    } 'Check the synthetic service log.'
}
& $step
& $step
Assert-Setup ($script:applied.Count -eq 1) 'The wizard did not skip a verified step on a second run.'
Assert-SetupError {
    Invoke-SetupStep 'Synthetic prerequisite' { $false } { } 'Check the synthetic prerequisite and try again.'
    $script:applied.Add('unsafe follow-up')
} '*did not pass its verification*Check the synthetic prerequisite*'
Assert-Setup ($script:applied.Count -eq 1) 'The wizard ran a later step after prerequisite verification failed.'

Write-Host 'Setup wizard tests passed.'
