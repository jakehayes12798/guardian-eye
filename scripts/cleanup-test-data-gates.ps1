<#
.SYNOPSIS
  The safety decisions of scripts/cleanup-test-data.ps1, kept in one dot-sourceable file so tests can exercise them directly.

.DESCRIPTION
  These functions decide whether a destructive cleanup may run: which backup counts, whether a dump is readable, whether the
  typed confirmation matches, and whether the SQL is wrapped to commit or to roll back. They never touch the database.
#>

function Test-DumpReadable {
    <#
    .SYNOPSIS  True when pg_restore can read the table of contents of the dump.
    .PARAMETER PgRestore  Path to pg_restore.
    .PARAMETER Path       The dump file to check.
    #>
    param([string]$PgRestore, [string]$Path)
    # Windows PowerShell 5.1 turns a native command's stderr into a terminating error under 'Stop', so relax it for this one call.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $PgRestore --list $Path 2>$null | Out-Null }
    catch { return $false }
    finally { $ErrorActionPreference = $previous }
    return ($LASTEXITCODE -eq 0)
}

function Get-RecentBackup {
    <#
    .SYNOPSIS  The newest dump that is recent, non-empty and readable, or $null when there is none.
    .PARAMETER Dir           Folder that holds guardianeye-*.dump files.
    .PARAMETER MaxAgeHours   How recent a dump must be.
    .PARAMETER IsReadable    Script block that takes a file path and returns $true when the dump can be read.
    #>
    param([string]$Dir, [int]$MaxAgeHours, [scriptblock]$IsReadable)
    if (-not (Test-Path $Dir)) { return $null }
    $recent = Get-ChildItem $Dir -Filter 'guardianeye-*.dump' -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -gt (Get-Date).AddHours(-$MaxAgeHours) } |
        Sort-Object LastWriteTime -Descending
    foreach ($candidate in $recent) {
        if ($candidate.Length -le 0) { continue }
        if (& $IsReadable $candidate.FullName) { return $candidate }
    }
    return $null
}

function Resolve-ApplyDecision {
    <#
    .SYNOPSIS  'DryRunOnly' without -Apply, 'Cancelled' when the typed text is not the database name, otherwise 'Commit'.
    .PARAMETER Apply     Whether -Apply was given.
    .PARAMETER Typed     What the person typed at the confirmation prompt.
    .PARAMETER Database  The database name that must be typed exactly.
    #>
    param([bool]$Apply, [string]$Typed, [string]$Database)
    if (-not $Apply) { return 'DryRunOnly' }
    if ($Typed -ceq $Database) { return 'Commit' }
    return 'Cancelled'
}

function New-CleanupTransactionSql {
    <#
    .SYNOPSIS  Wraps the cleanup SQL in BEGIN and exactly one ending: COMMIT only when asked, otherwise ROLLBACK.
    .PARAMETER Body    The cleanup SQL.
    .PARAMETER Commit  True to commit; false (a dry run) to roll back.
    #>
    param([string]$Body, [bool]$Commit)
    $ending = if ($Commit) { 'COMMIT;' } else { 'ROLLBACK;' }
    return "BEGIN;`n" + $Body + "`n" + $ending
}
