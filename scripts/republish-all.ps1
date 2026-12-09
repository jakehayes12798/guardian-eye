<#
.SYNOPSIS
  Stops the gateway service and every running Lens, then republishes the gateway and the Pets and Health Lenses.
.DESCRIPTION
  Run from an ELEVATED PowerShell prompt with BWS_ACCESS_TOKEN set (the gateway installer needs both, and asks once for the postgres password).
  1. Stops any running Pets Lens or Health Lens process (matched by program name on the command line).
  2. Runs publish-pets-lens.ps1 and publish-health-lens.ps1.
  3. Runs install-gateway-service.ps1, which validates its prerequisites, stops the gateway service and any hand-started gateway, publishes, refreshes settings and database grants, and restarts the service.
  The gateway is stopped only by the installer, so a failed Lens publish leaves the running gateway up.
  Stopped Lenses are not restarted here: Claude Code starts them again when you reconnect with /mcp (or restart Claude).
  The Bills Lens has no publish script yet, so it is not covered.
.PARAMETER SkipGateway
  Republish only the Lenses.
.PARAMETER SkipLenses
  Republish only the gateway.
#>
[CmdletBinding()]
param([switch]$SkipGateway, [switch]$SkipLenses)

$ErrorActionPreference = 'Stop'

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this from an elevated (Run as administrator) PowerShell prompt.' }

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

# The gateway is deliberately not stopped here: install-gateway-service.ps1 stops it itself, after it has validated its prerequisites, so a failed Lens
# publish or a missing secret never leaves a healthy gateway down.
$targets = @()
if (-not $SkipLenses) { $targets += 'GuardianEye.Lens.Pets', 'GuardianEye.Lens.Health' }

Write-Step 'Stopping running Lens processes'
foreach ($process in (Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine })) {
    foreach ($name in $targets) {
        if ($process.CommandLine -match [regex]::Escape($name)) {
            Write-Host "  stopping $($process.Name) ($($process.ProcessId)): $name"
            Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
            break
        }
    }
}
Start-Sleep -Seconds 2

if (-not $SkipLenses) {
    Write-Step 'Publishing the Pets Lens'
    & (Join-Path $PSScriptRoot 'publish-pets-lens.ps1')
    Write-Step 'Publishing the Health Lens'
    & (Join-Path $PSScriptRoot 'publish-health-lens.ps1')
}

if (-not $SkipGateway) {
    Write-Step 'Publishing and restarting the gateway'
    & (Join-Path $PSScriptRoot 'install-gateway-service.ps1')
}

Write-Host 'Done. Reconnect the Lenses in Claude Code with /mcp, then ask "what version of GuardianEye is running?".' -ForegroundColor Green
