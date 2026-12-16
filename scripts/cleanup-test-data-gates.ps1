<#
.SYNOPSIS
  The safety decisions of scripts/cleanup-test-data.ps1, kept in one dot-sourceable file so tests can exercise them directly.

.DESCRIPTION
  These functions decide whether a destructive cleanup may run: which backup counts, whether a dump is readable, whether the
  typed confirmation matches, and whether the SQL is wrapped to commit or to roll back. They never touch the database.
#>

function Write-Utf8NoBomFile {
    <#
    .SYNOPSIS  Writes text as UTF-8 with no byte-order mark, the same bytes in Windows PowerShell 5.1 and PowerShell 7.
    .DESCRIPTION  psql reports a byte-order mark as a syntax error at the first statement, and Windows PowerShell 5.1 adds one
                  with Set-Content -Encoding utf8, so the file handed to psql is written through .NET instead.
    .PARAMETER Path  The file to create or replace.
    .PARAMETER Text  The full text of the file.
    #>
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Text)
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false))
}

function Read-Utf8File {
    <#
    .SYNOPSIS  Reads a whole file as UTF-8, with or without a byte-order mark, in every PowerShell version.
    .DESCRIPTION  Get-Content -Raw reads a file with no mark in the system code page on Windows PowerShell 5.1, which would
                  corrupt any non-ASCII character in the SQL.
    .PARAMETER Path  The file to read.
    #>
    param([Parameter(Mandatory)][string]$Path)
    [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($false))
}

function Get-DumpDatabaseName {
    <#
    .SYNOPSIS  The database a dump was taken from, read from the "dbname:" line of `pg_restore --list` output, or $null when absent.
    .PARAMETER ListOutput  The lines `pg_restore --list` printed.
    #>
    param([string[]]$ListOutput)
    foreach ($line in $ListOutput) {
        if ($line -match '^;\s+dbname:\s*(.+?)\s*$') { return $Matches[1] }
    }
    return $null
}

function Test-DumpReadable {
    <#
    .SYNOPSIS  True when pg_restore can read the dump and the dump was taken from the database that is about to be cleaned.
    .PARAMETER PgRestore  Path to pg_restore.
    .PARAMETER Path       The dump file to check.
    .PARAMETER Database   The database the cleanup targets; a dump of any other database does not count as its backup.
    #>
    param([string]$PgRestore, [string]$Path, [string]$Database)
    # Windows PowerShell 5.1 turns a native command's stderr into a terminating error under 'Stop', so relax it for this one call.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $listing = & $PgRestore --list $Path 2>$null }
    catch { return $false }
    finally { $ErrorActionPreference = $previous }
    if ($LASTEXITCODE -ne 0) { return $false }
    return ((Get-DumpDatabaseName -ListOutput $listing) -ceq $Database)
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
