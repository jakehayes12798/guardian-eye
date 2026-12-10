<#
.SYNOPSIS
  Backs up GuardianEye: a PostgreSQL dump plus the document store, copied to an encrypted rclone remote.

.DESCRIPTION
  1. pg_dump (custom format) of the guardianeye database, verified with pg_restore --list.
  2. Keeps the last N dumps locally (C:\Dev\backups by default).
  3. Uploads the dump and the documents folder through an rclone remote. Use an rclone "crypt" remote layered
     over Google Drive so the provider only ever holds ciphertext. Uploads use "copy", never "sync", so a mistaken
     deletion here cannot erase the off-site copy. Old off-site dumps are pruned by age.

  The database password is read from Bitwarden Secrets Manager using the secret ID in User Secrets, or from the
  PGPASSWORD environment variable if set. It is never written to disk or logged.

.PARAMETER Remote      rclone destination, e.g. "gdrive-crypt:guardianeye-backups". Default is that value.
.PARAMETER SkipUpload  Make the local dump only (use before rclone is configured).
.PARAMETER Register    Register a daily scheduled task (03:00, runs when the PC is next on if a run was missed) and exit.
.PARAMETER Unregister  Remove the scheduled task and exit.
#>
[CmdletBinding()]
param(
    [string]$Remote = 'gdrive-crypt:guardianeye-backups',
    [string]$LocalDir = 'C:\Dev\backups',
    [string]$DocumentRoot = 'C:\Dev\guardianeye-documents',
    [string]$LogDir = 'C:\Dev\logs',
    [string]$PgBin = 'C:\Program Files\PostgreSQL\17\bin',
    [string]$SecretsProject,
    [int]$KeepLocal = 14,
    [int]$KeepRemoteDays = 30,
    [switch]$SkipUpload,
    [switch]$Register,
    [switch]$Unregister
)

$ErrorActionPreference = 'Stop'
if (-not $SecretsProject) { $SecretsProject = Join-Path (Split-Path -Parent $PSCommandPath) '..\GuardianEye.Gateway' }
$taskName = 'GuardianEye backup'
$logFile = Join-Path $LogDir 'guardianeye-backup.log'
. (Join-Path $PSScriptRoot 'set-private-folder-acl.ps1')

function Write-Log([string]$msg) {
    $line = '{0:u} {1}' -f (Get-Date), $msg
    Write-Host $line
    New-Item -ItemType Directory -Force (Split-Path $logFile) | Out-Null
    Add-Content -Path $logFile -Value $line
}

if ($Unregister) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "Removed scheduled task '$taskName'."
    return
}

if ($Register) {
    $self = (Resolve-Path $PSCommandPath).Path
    $taskArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$self`" -Remote `"$Remote`" -LocalDir `"$LocalDir`" -DocumentRoot `"$DocumentRoot`" -LogDir `"$LogDir`" -PgBin `"$PgBin`" -KeepLocal $KeepLocal -KeepRemoteDays $KeepRemoteDays"
    $exe = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    if (-not $exe) { $exe = (Get-Command powershell).Source }
    $action = New-ScheduledTaskAction -Execute $exe -Argument $taskArgs
    $trigger = New-ScheduledTaskTrigger -Daily -At 3:00AM
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 2)
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings `
        -Description 'Daily GuardianEye database dump and encrypted off-site copy' -Force | Out-Null
    Write-Host "Registered '$taskName' (daily 03:00, runs as the current user while signed in; a missed run starts when the PC is next on)."
    return
}

# Permissions are tightened on every run on a best-effort basis. A failure here (for example a folder created by an elevated process that
# this account may write to but cannot change permissions on) is logged below and must never stop the backup.
$aclWarning = $null
try {
    $interactive = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    New-Item -ItemType Directory -Force $LocalDir | Out-Null
    New-Item -ItemType Directory -Force (Split-Path $logFile) | Out-Null
    Set-GuardianEyePrivateFolderAcl -Path $LocalDir -InteractiveAccount $interactive -InteractiveAccess M
    if (-not (Test-Path -LiteralPath $logFile)) { New-Item -ItemType File -Path $logFile | Out-Null }
    Set-GuardianEyePrivateFileAcl -Path $logFile -InteractiveAccount $interactive -InteractiveAccess M
} catch { $aclWarning = $_.Exception.Message }

try {
    if ($aclWarning) {
        Write-Log "WARNING: could not tighten permissions on the backup folder or log: $aclWarning The backup continues with the permissions already in place. To fix it, run the installer or this script once from an elevated PowerShell as the Windows user that owns GuardianEye."
    }
    # --== Database password (never logged) ==-- #
    $password = $env:PGPASSWORD
    if (-not $password) {
        . "$PSScriptRoot\guardianeye-database-secret.ps1"
        $cs = Get-GuardianEyeDatabaseConnectionString @($SecretsProject, (Join-Path (Split-Path -Parent $PSCommandPath) '..\GuardianEye.Lens.Pets'))
        $parts = @{}
        foreach ($kv in $cs -split ';') { if ($kv -match '^\s*([^=]+)=(.*)$') { $parts[$matches[1].Trim()] = $matches[2] } }
        $password = $parts['Password']; $dbUser = $parts['Username']; $dbName = $parts['Database']; $dbHost = $parts['Host']; $dbPort = $parts['Port']
    }
    if (-not $dbUser) { $dbUser = 'guardianeye' }
    if (-not $dbName) { $dbName = 'guardianeye' }
    if (-not $dbHost) { $dbHost = 'localhost' }
    if (-not $dbPort) { $dbPort = '5432' }
    $env:PGPASSWORD = $password

    # --== Dump ==-- #
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    New-Item -ItemType Directory -Force $LocalDir | Out-Null
    $dump = Join-Path $LocalDir "guardianeye-$stamp.dump"
    & "$PgBin\pg_dump.exe" -h $dbHost -p $dbPort -U $dbUser -d $dbName -Fc -f $dump
    if ($LASTEXITCODE -ne 0) { throw "pg_dump failed (exit $LASTEXITCODE)." }
    & "$PgBin\pg_restore.exe" --list $dump | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The dump was written but pg_restore cannot read it.' }
    $size = [math]::Round((Get-Item $dump).Length / 1KB)
    Write-Log "Dump OK: $dump ($size KB)"

    Get-ChildItem $LocalDir -Filter 'guardianeye-*.dump' | Sort-Object LastWriteTime -Descending | Select-Object -Skip $KeepLocal | Remove-Item -Force

    # --== Off-site ==-- #
    if ($SkipUpload) { Write-Log 'Upload skipped (-SkipUpload). Local dump only.'; return }

    $rclone = (Get-Command rclone -ErrorAction SilentlyContinue).Source
    if (-not $rclone) { throw 'rclone is not installed (winget install Rclone.Rclone). Local dump kept; nothing was uploaded.' }
    $remoteName = ($Remote -split ':', 2)[0] + ':'
    if (-not (& $rclone listremotes | Where-Object { $_ -eq $remoteName })) { throw "rclone remote '$remoteName' is not configured. Local dump kept; nothing was uploaded." }

    & $rclone copy $dump "$Remote/db" --retries 3
    if ($LASTEXITCODE -ne 0) { throw 'rclone failed to upload the dump.' }
    if (Test-Path $DocumentRoot) {
        & $rclone copy $DocumentRoot "$Remote/documents" --retries 3
        if ($LASTEXITCODE -ne 0) { throw 'rclone failed to upload the documents.' }
    }
    & $rclone delete "$Remote/db" --min-age "${KeepRemoteDays}d" | Out-Null
    $remoteDumps = (& $rclone lsf "$Remote/db" | Measure-Object).Count
    Write-Log "Off-site OK: $Remote ($remoteDumps dumps held)."
}
catch {
    Write-Log "FAILED: $($_.Exception.Message)"
    exit 1
}
finally { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue }
