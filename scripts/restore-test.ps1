<#
.SYNOPSIS
  Proves the off-site backup is usable: downloads the newest dump from the encrypted remote, restores it into a
  scratch database, compares row counts with the live database, and drops the scratch database.

.DESCRIPTION
  Needs a PostgreSQL superuser (default "postgres") to create and drop the scratch database; the password is asked
  once and never stored. The live database is only read. Works in Windows PowerShell 5.1 and PowerShell 7.
#>
[CmdletBinding()]
param(
    [string]$Remote = 'gdrive-crypt:guardianeye-backups',
    [string]$PgBin = 'C:\Program Files\PostgreSQL\17\bin',
    [string]$PostgresAdmin = 'postgres',
    [string]$Scratch = 'guardianeye_restoretest',
    [string]$SecretsProject
)
$ErrorActionPreference = 'Stop'
if (-not $SecretsProject) { $SecretsProject = Join-Path (Split-Path -Parent $PSCommandPath) '..\GuardianEye.Gateway' }

function ConvertTo-PlainText([System.Security.SecureString]$s) {
    $p = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($p) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p) }
}

function Get-RowCounts([string]$dbUser, [string]$password, [string]$db) {
    $env:PGPASSWORD = $password
    $sql = "select string_agg(format('select %L as t, count(*) as n from %I.%I', table_schema || '.' || table_name, table_schema, table_name), ' union all ' order by table_schema, table_name) from information_schema.tables where table_schema in ('core','pets') and table_type = 'BASE TABLE'"
    $q = (& "$PgBin\psql.exe" -h localhost -U $dbUser -d $db -tAc $sql)
    if ($LASTEXITCODE -ne 0 -or -not $q) { throw "Could not list tables in $db." }
    $rows = & "$PgBin\psql.exe" -h localhost -U $dbUser -d $db -tAF '|' -c "$q order by t"
    if ($LASTEXITCODE -ne 0) { throw "Could not count rows in $db." }
    $rows | Where-Object { $_ }
}

$work = Join-Path $env:TEMP ('ge-restore-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$created = $false
try {
    $rclone = (Get-Command rclone -ErrorAction SilentlyContinue).Source
    if (-not $rclone) {
        $rclone = (Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter rclone.exe -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
    }
    if (-not $rclone) { throw 'rclone not found.' }

    # Newest dump on the remote.
    $name = & $rclone lsf "$Remote/db" 2>$null | Where-Object { $_ -like 'guardianeye-*.dump' } | Sort-Object -Descending | Select-Object -First 1
    if (-not $name) { throw 'No dump found on the remote.' }
    Write-Host "Downloading $name from $Remote/db ..."
    & $rclone copy "$Remote/db/$name" $work 2>$null
    $dump = Join-Path $work $name
    if (-not (Test-Path $dump)) { throw 'Download failed.' }

    # Credentials: live app login from User Secrets, superuser from a prompt.
    $line = & dotnet user-secrets list --project $SecretsProject 2>$null | Where-Object { $_ -like 'GuardianEye:Database:ConnectionString*' }
    if (-not $line) { throw 'No connection string in User Secrets.' }
    $cs = ($line -split ' = ', 2)[1]
    $parts = @{}
    foreach ($kv in $cs -split ';') { if ($kv -match '^\s*([^=]+)=(.*)$') { $parts[$matches[1].Trim()] = $matches[2] } }
    $appUser = $parts['Username']; $appPass = $parts['Password']; $liveDb = $parts['Database']
    $adminPass = ConvertTo-PlainText (Read-Host "Password for PostgreSQL user '$PostgresAdmin'" -AsSecureString)

    $env:PGPASSWORD = $adminPass
    & "$PgBin\psql.exe" -h localhost -U $PostgresAdmin -d postgres -v ON_ERROR_STOP=1 -c "drop database if exists $Scratch" | Out-Null
    & "$PgBin\psql.exe" -h localhost -U $PostgresAdmin -d postgres -v ON_ERROR_STOP=1 -c "create database $Scratch" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the scratch database.' }
    $created = $true

    Write-Host 'Restoring ...'
    & "$PgBin\pg_restore.exe" -h localhost -U $PostgresAdmin -d $Scratch --no-owner --no-privileges --exit-on-error $dump
    if ($LASTEXITCODE -ne 0) { throw 'pg_restore reported errors.' }

    $restored = Get-RowCounts $PostgresAdmin $adminPass $Scratch
    $live = Get-RowCounts $appUser $appPass $liveDb

    Write-Host ''
    Write-Host ('{0,-34} {1,8} {2,8}' -f 'table', 'live', 'restored')
    $diff = 0
    $map = @{}
    foreach ($r in $restored) { $p = $r -split '\|'; $map[$p[0]] = $p[1] }
    foreach ($r in $live) {
        $p = $r -split '\|'
        $rc = if ($map.ContainsKey($p[0])) { $map[$p[0]] } else { 'MISSING' }
        $flag = if ($rc -ne $p[1]) { '  <-- differs'; $diff++ } else { '' }
        Write-Host ('{0,-34} {1,8} {2,8}{3}' -f $p[0], $p[1], $rc, $flag)
    }
    Write-Host ''
    if ($diff -eq 0) { Write-Host 'RESTORE TEST PASSED: every table matches the live database.' -ForegroundColor Green }
    else { Write-Host "$diff table(s) differ. Rows written since the dump was taken are expected to differ; anything else is not." -ForegroundColor Yellow }
}
finally {
    if ($created) {
        $env:PGPASSWORD = $adminPass
        & "$PgBin\psql.exe" -h localhost -U $PostgresAdmin -d postgres -c "drop database if exists $Scratch" | Out-Null
        Write-Host "Scratch database $Scratch dropped."
    }
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
