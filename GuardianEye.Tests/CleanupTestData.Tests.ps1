$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/cleanup-test-data-gates.ps1')

$root = Join-Path ([IO.Path]::GetTempPath()) ('ge-cleanup-test-' + [guid]::NewGuid().ToString('N'))
$failures = [System.Collections.Generic.List[string]]::new()
function Assert-That([bool]$Condition, [string]$Message) { if (-not $Condition) { $failures.Add($Message) } }
function New-Dump([string]$Name, [string]$Content, [int]$AgeHours) {
    $path = Join-Path $root $Name
    [IO.File]::WriteAllText($path, $Content)
    (Get-Item $path).LastWriteTime = (Get-Date).AddHours(-$AgeHours)
}
$readable = { param($file) (Get-Content -Raw -LiteralPath $file) -like 'PGDMP*' }

[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    # A missing backup folder and an empty one both refuse.
    Assert-That ($null -eq (Get-RecentBackup -Dir (Join-Path $root 'absent') -MaxAgeHours 24 -IsReadable $readable)) 'A missing backup folder was accepted.'
    Assert-That ($null -eq (Get-RecentBackup -Dir $root -MaxAgeHours 24 -IsReadable $readable)) 'An empty backup folder was accepted.'

    # A stale, an empty and an unreadable dump are each refused.
    New-Dump 'guardianeye-stale.dump' 'PGDMP-synthetic' 48
    New-Dump 'guardianeye-empty.dump' '' 1
    New-Dump 'guardianeye-garbage.dump' 'not a dump' 1
    Assert-That ($null -eq (Get-RecentBackup -Dir $root -MaxAgeHours 24 -IsReadable $readable)) 'A stale, empty or unreadable dump was accepted.'

    # The newest readable dump wins over a newer unreadable one.
    New-Dump 'guardianeye-good.dump' 'PGDMP-synthetic' 5
    $found = Get-RecentBackup -Dir $root -MaxAgeHours 24 -IsReadable $readable
    Assert-That ($found -and $found.Name -eq 'guardianeye-good.dump') 'The newest readable recent dump was not chosen.'

    # Native-command failure handling: a command that writes to stderr and exits non-zero is "not readable", not a crash,
    # even with the 'Stop' preference (Windows PowerShell 5.1 would otherwise throw).
    $failing = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    if (-not $failing) { $failing = (Get-Command powershell).Source }
    $result = Test-DumpReadable -PgRestore $failing -Path (Join-Path $root 'guardianeye-good.dump') -Database 'guardianeye'
    Assert-That ($result -eq $false) 'A failing native pg_restore was not reported as unreadable.'
    Assert-That ($ErrorActionPreference -eq 'Stop') 'Test-DumpReadable did not restore the error preference.'

    # The backup must come from the database being cleaned: the dbname header is parsed and a different database never counts.
    $header = @(';', '; Archive created at 2026-01-01 00:00:00', ';     dbname: guardianeye', ';     TOC Entries: 384')
    Assert-That ((Get-DumpDatabaseName -ListOutput $header) -eq 'guardianeye') 'The dump database name was not read from the header.'
    Assert-That ($null -eq (Get-DumpDatabaseName -ListOutput @(';', '; no database line here'))) 'A dump with no dbname line was given a database name.'
    $otherDbReadable = { param($file) (Get-DumpDatabaseName -ListOutput @(';     dbname: other_db')) -ceq 'guardianeye' }
    Assert-That ($null -eq (Get-RecentBackup -Dir $root -MaxAgeHours 24 -IsReadable $otherDbReadable)) 'A dump of a different database was accepted as the backup.'

    # The apply decision: no -Apply never commits, only the exact database name does.
    Assert-That ((Resolve-ApplyDecision -Apply $false -Typed 'guardianeye' -Database 'guardianeye') -eq 'DryRunOnly') 'A dry run was allowed to commit.'
    Assert-That ((Resolve-ApplyDecision -Apply $true -Typed '' -Database 'guardianeye') -eq 'Cancelled') 'An empty confirmation was accepted.'
    Assert-That ((Resolve-ApplyDecision -Apply $true -Typed 'Guardianeye' -Database 'guardianeye') -eq 'Cancelled') 'A different-case confirmation was accepted.'
    Assert-That ((Resolve-ApplyDecision -Apply $true -Typed 'yes' -Database 'guardianeye') -eq 'Cancelled') 'A wrong confirmation was accepted.'
    Assert-That ((Resolve-ApplyDecision -Apply $true -Typed 'guardianeye' -Database 'guardianeye') -eq 'Commit') 'The exact database name was refused.'

    # The SQL wrapper: a dry run ends in ROLLBACK and never contains a COMMIT; only an applied run commits.
    $dry = New-CleanupTransactionSql -Body 'SELECT 1;' -Commit $false
    $applied = New-CleanupTransactionSql -Body 'SELECT 1;' -Commit $true
    Assert-That ($dry.StartsWith('BEGIN;') -and $dry.TrimEnd().EndsWith('ROLLBACK;') -and $dry -notmatch 'COMMIT') 'A dry run was not wrapped to roll back.'
    Assert-That ($applied.StartsWith('BEGIN;') -and $applied.TrimEnd().EndsWith('COMMIT;') -and $applied -notmatch 'ROLLBACK') 'An applied run was not wrapped to commit.'

    # psql rejects a byte-order mark as a syntax error ("ï»¿BEGIN"), and Windows PowerShell 5.1 adds one with Set-Content -Encoding utf8.
    # The SQL file the cleanup hands to psql must be UTF-8 with no mark, and non-ASCII text must survive the round trip.
    $sqlFile = Join-Path $root 'transaction.sql'
    $sample = (New-CleanupTransactionSql -Body "SELECT 'caf$([char]0xE9)';" -Commit $false)
    Write-Utf8NoBomFile -Path $sqlFile -Text $sample
    $head = [IO.File]::ReadAllBytes($sqlFile)[0..2]
    Assert-That (-not ($head[0] -eq 0xEF -and $head[1] -eq 0xBB -and $head[2] -eq 0xBF)) 'The SQL file handed to psql starts with a UTF-8 byte-order mark.'
    Assert-That ([Text.Encoding]::ASCII.GetString($head) -eq 'BEG') 'The SQL file does not start with BEGIN.'
    Assert-That ((Read-Utf8File -Path $sqlFile) -ceq $sample) 'Non-ASCII text did not survive writing and reading the SQL file.'
    $plain = Join-Path $root 'plain.sql'
    [IO.File]::WriteAllText($plain, "SELECT 'caf$([char]0xE9)';", [Text.UTF8Encoding]::new($false))
    Assert-That ((Read-Utf8File -Path $plain) -ceq "SELECT 'caf$([char]0xE9)';") 'A UTF-8 file without a byte-order mark was read with the wrong encoding.'
}
finally {
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}

$global:LASTEXITCODE = 0
if ($failures.Count -gt 0) { throw ("Cleanup safety gate tests failed:`n" + ($failures -join "`n")) }
Write-Host 'Cleanup safety gate tests passed.'
