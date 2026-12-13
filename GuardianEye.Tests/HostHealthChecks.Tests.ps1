$ErrorActionPreference = 'Stop'
$monitor = Join-Path $PSScriptRoot '../scripts/check-host-health.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ('ge-monitor-' + [guid]::NewGuid().ToString('N'))
$probe = Join-Path $dir 'pg-isready.ps1'
$diagnosticLog = Join-Path $dir 'logs/health.log'
$monitorTestEvents = [Collections.Generic.List[object]]::new()
$monitorTestScenario = 'healthy'

# Model a directory mounted on a smaller volume than its parent drive.
Add-Type -TypeDefinition @'
namespace GuardianEye
{
    public static class HostStorage
    {
        public static ulong GetAvailableBytes(string directory)
        {
            if (directory == @"C:\Synthetic\mount\") return 1UL << 30;
            if (directory == @"C:\Synthetic\") return 20UL << 30;
            throw new System.ArgumentException("Unexpected storage directory.");
        }
    }
}
'@

function Invoke-WebRequest {
    param([uri]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec, [int]$MaximumRedirection)
    if ($Uri.IsLoopback -and $monitorTestScenario -eq 'failures') {
        throw 'Synthetic request error with a private fixture value.'
    }
    $body = if ($monitorTestScenario -eq 'bad-json') { 'invalid json' } else { '{"status":"ok"}' }
    [pscustomobject]@{ StatusCode = 200; Content = $body }
}

function Get-Item {
    param([string]$LiteralPath)
    if ($LiteralPath -eq 'synthetic-missing') { return }
    $directory = if ($LiteralPath -eq 'synthetic-mount') { 'C:\Synthetic\mount' } else { 'C:\Synthetic' }
    [pscustomobject]@{
        FullName = $directory
        PSIsContainer = $true
        PSProvider = @{ Name = 'FileSystem' }
        PSDrive = @{ Free = 20GB }
    }
}

function Write-EventLog {
    param($LogName, $Source, $EventId, $EntryType, $Message)
    $monitorTestEvents.Add(@{ LogName = $LogName; Source = $Source; EventId = $EventId; Message = $Message })
}

function Assert-Check($Results, $Name, $Status, $Detail = '*') {
    $match = @($Results | Where-Object Check -eq $Name)
    if ($match.Count -ne 1 -or $match[0].Status -ne $Status -or
        ($Status -eq 'Failed' -and $match[0].Detail -notlike $Detail)) {
        throw "Unexpected result for '$Name'. Expected $Status and message pattern '$Detail'."
    }
}

[IO.Directory]::CreateDirectory($dir) | Out-Null
try {
    [IO.File]::WriteAllText($probe, 'exit 0')
    $results = & $monitor -StoragePath 'synthetic-volume' -PgIsReady $probe -PublicHealthUrl 'https://example.invalid/healthz' -DiagnosticLogPath $diagnosticLog -EventLog
    if ($LASTEXITCODE -ne 0 -or $monitorTestEvents.Count -ne 0) { throw 'A healthy run should exit 0 and write no alert.' }
    Assert-Check $results PostgreSQL OK
    Assert-Check $results 'Local Gateway' OK
    Assert-Check $results 'Storage path 1' OK
    Assert-Check $results 'Public Gateway' OK

    $monitorTestScenario = 'failures'
    [IO.File]::WriteAllText($probe, 'exit 2')
    $results = & $monitor -StoragePath 'synthetic-mount','synthetic-missing' -PgIsReady $probe -PetsLensDll (Join-Path $dir 'missing.dll') -PublicHealthUrl 'https://example.invalid/healthz' -DiagnosticLogPath $diagnosticLog -EventLog
    if ($LASTEXITCODE -ne 1 -or $monitorTestEvents.Count -ne 1) { throw 'A failed run should exit 1 and write one alert.' }
    Assert-Check $results PostgreSQL Failed '*pg_isready exit 2*'
    Assert-Check $results 'Local Gateway' Failed '*See the monitor diagnostic log*'
    Assert-Check $results 'Pets Lens' Failed '*DLL is missing*'
    Assert-Check $results 'Storage path 1' Failed '*below the 5 GiB threshold*'
    Assert-Check $results 'Storage path 2' Failed '*configured path is missing*'
    Assert-Check $results 'Public Gateway' OK
    $event = $monitorTestEvents[0]
    if ($event.EventId -ne 4601 -or $event.Source -ne 'GuardianEyeHealth' -or $event.LogName -ne 'Application' -or
        $event.Message -notlike '*Pets Lens*' -or $event.Message -like '*private fixture value*') {
        throw 'The alert did not contain the expected redacted failure summary.'
    }
    if ([IO.File]::ReadAllText($diagnosticLog) -notlike '*Local Gateway*private fixture value*' -or
        ($results | Where-Object Check -eq 'Local Gateway').Detail -like '*private fixture value*') {
        throw 'The detailed cause should appear only in the operator diagnostic log.'
    }
    $results = & $monitor -StoragePath 'synthetic-volume' -PgIsReady $probe -DiagnosticLogPath $dir
    Assert-Check $results 'Local Gateway' Failed '*diagnostic log could not be written*'

    $monitorTestScenario = 'bad-json'
    [IO.File]::WriteAllText($probe, 'exit 0')
    $results = & $monitor -StoragePath 'synthetic-volume' -PgIsReady $probe -PublicHealthUrl 'http://example.invalid/healthz' -DiagnosticLogPath $diagnosticLog
    if ($LASTEXITCODE -ne 1) { throw 'An invalid health response should exit 1.' }
    Assert-Check $results 'Local Gateway' Failed '*not valid JSON*'
    Assert-Check $results 'Public Gateway' Failed '*HTTPS for the public Gateway*'

    Write-Output 'Host health checks passed.'
} finally {
    Remove-Item -LiteralPath $probe -Force
    if ([IO.File]::Exists($diagnosticLog)) { [IO.File]::Delete($diagnosticLog) }
    if ([IO.Directory]::Exists([IO.Path]::GetDirectoryName($diagnosticLog))) {
        [IO.Directory]::Delete([IO.Path]::GetDirectoryName($diagnosticLog))
    }
    [IO.Directory]::Delete($dir)
}

# The last negative-path assertion leaves the child's expected exit 1 in LASTEXITCODE.
exit 0
