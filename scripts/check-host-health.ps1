<#
.SYNOPSIS
  Checks a Windows GuardianEye host. Returns exit code 1 if any check fails.
.DESCRIPTION
  Checks PostgreSQL availability, the local Gateway, the requested local Pets and Health
  Lenses, free space at each requested storage path, and the optional public Gateway URL.
  -EventLog writes one redacted Application event per failed run. Register the source once
  while elevated with New-EventLog -LogName Application -Source GuardianEyeHealth.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string[]]$StoragePath,
    [ValidateRange(1, 1048576)]
    [int]$MinimumFreeGiB = 5,
    [string]$PgIsReady = 'C:\Program Files\PostgreSQL\17\bin\pg_isready.exe',
    [ValidateRange(1, 65535)]
    [int]$PostgresPort = 5432,
    [uri]$LocalHealthUrl = 'http://127.0.0.1:5180/healthz',
    [uri]$PublicHealthUrl,
    [string]$PetsLensDll,
    [string]$HealthLensDll,
    [switch]$EventLog
)

$ErrorActionPreference = 'Stop'

function Check($Name, $Probe, $NextStep) {
    try {
        & $Probe
        [pscustomobject]@{ Check = $Name; Status = 'OK'; Detail = $null }
    } catch {
        [pscustomobject]@{ Check = $Name; Status = 'Failed'; Detail = "$($_.Exception.Message) $NextStep" }
    }
}

function Test-HealthResponse([uri]$Url, [bool]$Local) {
    if (-not $Url.IsAbsoluteUri -or $Url.UserInfo -or $Url.Query -or $Url.Fragment -or
        ($Local -and (-not $Url.IsLoopback -or $Url.Scheme -notin 'http', 'https')) -or
        (-not $Local -and $Url.Scheme -ne 'https')) {
        throw 'Health URL must use loopback HTTP(S) for the local Gateway or HTTPS for the public Gateway, without credentials, query, or fragment.'
    }

    try {
        $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 8 -MaximumRedirection 0
    } catch {
        $status = $_.Exception.Response.StatusCode
        if ($status) { throw "Health endpoint returned HTTP $([int]$status)." }
        throw 'Health endpoint did not complete the HTTP request within the network checks. Check connectivity and TLS.'
    }

    try {
        $body = ConvertFrom-Json -InputObject $response.Content -ErrorAction Stop
    } catch {
        throw 'Health response was not valid JSON.'
    }
    if ($response.StatusCode -ne 200 -or $body.status -cne 'ok') {
        throw 'Health response must have HTTP 200 and status ok.'
    }
}

function Test-LensReadiness([string]$Dll) {
    if (-not (Test-Path -LiteralPath $Dll -PathType Leaf)) {
        throw 'The configured Lens DLL is missing or inaccessible.'
    }
    $quotedDll = '"' + (Convert-Path -LiteralPath $Dll).Replace('"', '\"') + '"'
    $info = [Diagnostics.ProcessStartInfo]::new('dotnet', "$quotedDll --check-health")
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = $null
    try {
        try { $process = [Diagnostics.Process]::Start($info) }
        catch { throw 'Could not start dotnet. Make sure the scheduled account has .NET on PATH.' }
        $output = $process.StandardOutput.ReadToEndAsync()
        $null = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(25000)) {
            $process.Kill()
            throw 'Lens readiness did not finish within 25 seconds.'
        }
        if ($process.ExitCode -ne 0 -or $output.GetAwaiter().GetResult().Trim() -cne 'Lens is ready.') {
            throw "The Lens did not confirm database readiness (exit $($process.ExitCode))."
        }
    } finally {
        if ($process) { $process.Dispose() }
    }
}

$results = @(
    Check 'PostgreSQL' {
        if (-not (Test-Path -LiteralPath $PgIsReady -PathType Leaf)) {
            throw 'pg_isready was not found.'
        }
        & $PgIsReady -q -h 127.0.0.1 -p $PostgresPort -t 5
        if ($LASTEXITCODE -ne 0) {
            throw "PostgreSQL did not accept local connections on port $PostgresPort (pg_isready exit $LASTEXITCODE)."
        }
    } 'Check the PostgreSQL service, port and -PgIsReady.'
    Check 'Local Gateway' { Test-HealthResponse $LocalHealthUrl $true } 'Check the Gateway service and log.'
    if ($PetsLensDll) {
        Check 'Pets Lens' { Test-LensReadiness $PetsLensDll } 'Verify the publish path, monitor account configuration and Pets Lens log.'
    }
    if ($HealthLensDll) {
        Check 'Health Lens' { Test-LensReadiness $HealthLensDll } 'Verify the publish path, monitor account configuration and Health Lens log.'
    }
    for ($index = 0; $index -lt $StoragePath.Count; $index++) {
        Check "Storage path $($index + 1)" {
            $item = Get-Item -LiteralPath $StoragePath[$index] -ErrorAction SilentlyContinue
            $free = $item.PSDrive.Free
            if ($null -eq $free) { throw 'The configured path is missing, inaccessible, or has no free-space reading.' }
            if ($free -lt $MinimumFreeGiB * 1GB) {
                throw "Volume has $([math]::Round($free / 1GB, 2)) GiB free, below the $MinimumFreeGiB GiB threshold."
            }
        } 'Check the corresponding -StoragePath entry and free space on its volume.'
    }
    if ($PublicHealthUrl) {
        Check 'Public Gateway' { Test-HealthResponse $PublicHealthUrl $false } 'If the local Gateway check passed, check Tailscale Funnel and DNS.'
    }
)

$results
$failed = @($results | Where-Object Status -eq 'Failed')
if ($failed.Count -gt 0) {
    if ($EventLog) {
        try {
            $message = ($failed | ForEach-Object { "$($_.Check) - $($_.Detail)" }) -join [Environment]::NewLine
            Write-EventLog -LogName Application -Source GuardianEyeHealth -EventId 4601 -EntryType Error -Message $message
        } catch {
            Write-Warning 'Could not write health event 4601. Register the GuardianEyeHealth Application source and check the monitor account permissions.'
        }
    }
    exit 1
}
exit 0
