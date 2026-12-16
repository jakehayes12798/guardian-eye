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
    $result = Test-DumpReadable -PgRestore $failing -Path (Join-Path $root 'guardianeye-good.dump')
    Assert-That ($result -eq $false) 'A failing native pg_restore was not reported as unreadable.'
    Assert-That ($ErrorActionPreference -eq 'Stop') 'Test-DumpReadable did not restore the error preference.'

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
}
finally {
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures.Count -gt 0) { throw ("Cleanup safety gate tests failed:`n" + ($failures -join "`n")) }
Write-Host 'Cleanup safety gate tests passed.'
