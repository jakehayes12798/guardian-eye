<#
.SYNOPSIS
  Refreshes every connected health record with no sign-in (Health Lens --health-sync-all), or registers that as a daily task.

.DESCRIPTION
  Run this after the Health Lens has been published (publish-health-lens.ps1) and a record has been connected once with
  --health-connect. The task runs as the current user, so it sees that user's User Secrets and the BWS_ACCESS_TOKEN
  user environment variable that Secrets Manager needs (docs/adr/0005-secrets-via-bitwarden-on-host.md).
  The script exits 1 when any connection failed, so Task Scheduler's "Last Run Result" turns non-zero. Check it, or run
  `dotnet GuardianEye.Lens.Health.dll --health-status`, to see which connection needs a new sign-in.

.PARAMETER Register    Register a daily scheduled task (06:00, runs when the PC is next on if a run was missed) and exit.
.PARAMETER Unregister  Remove the scheduled task and exit.
#>
[CmdletBinding()]
param(
    [string]$LensDir = 'C:\Dev\guardianeye\health-lens',
    [switch]$Register,
    [switch]$Unregister
)
$ErrorActionPreference = 'Stop'
$taskName = 'GuardianEye Health Sync'

if ($Unregister) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "Removed '$taskName'."
    return
}

if ($Register) {
    $self = (Resolve-Path $PSCommandPath).Path
    $exe = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    if (-not $exe) { $exe = (Get-Command powershell).Source }
    $action = New-ScheduledTaskAction -Execute $exe -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$self`" -LensDir `"$LensDir`""
    $trigger = New-ScheduledTaskTrigger -Daily -At 6:00AM
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 1)
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings `
        -Description 'Refresh connected health records without a sign-in' -Force | Out-Null
    Write-Host "Registered '$taskName' (daily 06:00, runs as the current user; a missed run starts when the PC is next on)."
    return
}

& dotnet (Join-Path $LensDir 'GuardianEye.Lens.Health.dll') --health-sync-all
exit $LASTEXITCODE
