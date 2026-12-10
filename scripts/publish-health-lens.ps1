<#
.SYNOPSIS
  Publishes the Health Lens to a stable folder so Claude can run it from there. Rebuilding the project no longer
  fails because a running MCP client has the program file locked.
.DESCRIPTION
  Re-run after changing Health Lens code. If an MCP client is running the old copy, restart it (or stop the
  'GuardianEye.Lens.Health.dll' dotnet process) so it picks up the new files.
#>
param([string]$Output = "C:\Dev\guardianeye\health-lens")

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
# Clear the previous publish first. dotnet publish only overwrites a file when the new one is newer, so a stale
# dependency (for example an older database provider left from before an upgrade) would otherwise survive and break the app.
# Only a folder that already holds this app's own published program is cleared.
if (Test-Path (Join-Path $Output "GuardianEye.Lens.Health.dll")) { Get-ChildItem $Output -Force | Remove-Item -Recurse -Force }
dotnet publish (Join-Path $repo "GuardianEye.Lens.Health") -c Release -o $Output
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }
. (Join-Path $PSScriptRoot 'set-private-folder-acl.ps1')
$interactive = [Security.Principal.WindowsIdentity]::GetCurrent().Name
Set-GuardianEyePrivateFolderAcl -Path $Output -InteractiveAccount $interactive -InteractiveAccess M
Write-Host "Published to $Output"
Write-Host "Register with Claude Code:  claude mcp add guardianeye-health -- dotnet `"$Output\GuardianEye.Lens.Health.dll`""
