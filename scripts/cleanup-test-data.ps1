<#
.SYNOPSIS
  Removes leftover test pets and test providers from the GuardianEye household database.

.DESCRIPTION
  Database tests that ran before the scratch-database guard left machine-named pets (Portal-1a2b3c4d, Rls-...,
  Synthetic Pet ...) and providers (Epic-1a2b3c4d, Provider-..., Synthetic ...) in the real database. This script
  removes them with scripts/sql/cleanup-test-data.sql.

  It is a dry run unless -Apply is given: the whole run happens in a transaction that is rolled back, so the report
  shows exactly what would be removed and what would be kept. Anything still referenced (for example by an
  append-only audit record or by health records) is kept and reported with the reason; no audit protection is
  turned off. Real pets and providers never match the name patterns.

  -Apply needs a PostgreSQL dump from the last 24 hours (see scripts/backup-guardianeye.ps1) and asks you to type
  the database name before it commits. The PostgreSQL admin password is asked for here, held only in this
  process's environment, and cleared when the script ends.

.PARAMETER Apply              Commit the removal instead of rolling it back.
.PARAMETER Database           The database to clean. Default guardianeye.
.PARAMETER PgHost             PostgreSQL host. Default localhost.
.PARAMETER PgPort             PostgreSQL port. Default 5432.
.PARAMETER AdminUser          A superuser login. Default postgres.
.PARAMETER BackupDir          Where scripts/backup-guardianeye.ps1 writes dumps. Default C:\Dev\backups.
.PARAMETER MaxBackupAgeHours  How recent the newest dump must be to allow -Apply. Default 24.
.PARAMETER PgBin              PostgreSQL's bin folder. Found automatically when it is on PATH or under Program Files.
#>
[CmdletBinding()]
param(
    [switch]$Apply,
    [string]$Database = 'guardianeye',
    [string]$PgHost = 'localhost',
    [int]$PgPort = 5432,
    [string]$AdminUser = 'postgres',
    [string]$BackupDir = 'C:\Dev\backups',
    [int]$MaxBackupAgeHours = 24,
    [string]$PgBin
)

$ErrorActionPreference = 'Stop'

function Find-Psql {
    param([string]$Bin)
    if ($Bin) {
        $candidate = Join-Path $Bin 'psql.exe'
        if (Test-Path $candidate) { return $candidate }
        throw "psql.exe was not found in '$Bin'. Next step: pass -PgBin with PostgreSQL's bin folder."
    }
    $onPath = Get-Command psql -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    $found = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    if ($found) { return $found }
    throw "psql.exe was not found on PATH or under C:\Program Files\PostgreSQL. Next step: pass -PgBin with PostgreSQL's bin folder."
}

function Get-RecentBackup {
    param([string]$Dir, [int]$MaxAgeHours, [string]$PgRestore)
    if (-not (Test-Path $Dir)) { return $null }
    $recent = Get-ChildItem $Dir -Filter 'guardianeye-*.dump' -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -gt (Get-Date).AddHours(-$MaxAgeHours) } |
        Sort-Object LastWriteTime -Descending
    foreach ($candidate in $recent) {
        # A dump counts only if it is not empty and pg_restore can read its table of contents, the same check backup-guardianeye.ps1 makes.
        if ($candidate.Length -le 0) { continue }
        # Windows PowerShell 5.1 turns a native command's stderr into a terminating error under 'Stop', so relax it for this one call.
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try { & $PgRestore --list $candidate.FullName 2>$null | Out-Null }
        finally { $ErrorActionPreference = $previous }
        if ($LASTEXITCODE -eq 0) { return $candidate }
    }
    return $null
}

function Invoke-Cleanup {
    param([string]$Psql, [string]$SqlPath, [bool]$Commit)
    $body = Get-Content -Raw -LiteralPath $SqlPath
    $ending = if ($Commit) { 'COMMIT;' } else { 'ROLLBACK;' }
    $script = Join-Path ([IO.Path]::GetTempPath()) ("guardianeye-cleanup-{0}.sql" -f [guid]::NewGuid().ToString('N'))
    try {
        Set-Content -LiteralPath $script -Value ("BEGIN;`n" + $body + "`n" + $ending) -Encoding utf8
        & $Psql -X -v ON_ERROR_STOP=1 -h $PgHost -p $PgPort -U $AdminUser -d $Database -f $script
        if ($LASTEXITCODE -ne 0) {
            throw "psql exited with code $LASTEXITCODE while running the cleanup against '$Database'. Nothing was committed. Next step: read the message above; a wrong password, an unknown database or a stopped PostgreSQL service are the usual causes."
        }
    }
    finally {
        Remove-Item -LiteralPath $script -Force -ErrorAction SilentlyContinue
    }
}

$sqlPath = Join-Path $PSScriptRoot 'sql\cleanup-test-data.sql'
if (-not (Test-Path $sqlPath)) { throw "The cleanup SQL file was not found at $sqlPath. Next step: run this script from a complete checkout of the repository." }
$psql = Find-Psql -Bin $PgBin
$pgRestore = Join-Path (Split-Path -Parent $psql) 'pg_restore.exe'

if ($Apply) {
    if (-not (Test-Path $pgRestore)) {
        throw "pg_restore.exe was not found next to psql at '$pgRestore', so the backup cannot be checked, and -Apply deletes data. Next step: pass -PgBin with a PostgreSQL bin folder that contains pg_restore.exe."
    }
    $backup = Get-RecentBackup -Dir $BackupDir -MaxAgeHours $MaxBackupAgeHours -PgRestore $pgRestore
    if (-not $backup) {
        throw "No usable dump newer than $MaxBackupAgeHours hours was found in '$BackupDir' (a dump must be non-empty and readable by pg_restore --list), and -Apply deletes data. Next step: run .\scripts\backup-guardianeye.ps1 -SkipUpload, then run this again."
    }
    Write-Host "Backup found: $($backup.FullName) ($($backup.LastWriteTime))"
}

$secure = Read-Host "PostgreSQL password for '$AdminUser' on ${PgHost}:$PgPort" -AsSecureString
$env:PGPASSWORD = [System.Net.NetworkCredential]::new('', $secure).Password
try {
    Write-Host ''
    Write-Host "== Dry run against '$Database' (rolled back; nothing is deleted) =="
    Invoke-Cleanup -Psql $psql -SqlPath $sqlPath -Commit $false

    if (-not $Apply) {
        Write-Host ''
        Write-Host 'This was a dry run. Review the removed and kept counts above; run again with -Apply to delete.'
        return
    }

    Write-Host ''
    $typed = Read-Host "Type the database name '$Database' to delete the records marked removed above (anything else cancels)"
    if ($typed -ne $Database) {
        Write-Host 'Cancelled. Nothing was deleted.'
        return
    }
    Write-Host "== Applying to '$Database' =="
    Invoke-Cleanup -Psql $psql -SqlPath $sqlPath -Commit $true
    Write-Host 'Done. The removed records are gone; the backup above can restore them (scripts/restore-test.ps1 shows how to check a dump).'
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
}
