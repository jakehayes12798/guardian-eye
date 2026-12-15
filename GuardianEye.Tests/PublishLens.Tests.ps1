$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/publish-lens.ps1')

$root = Join-Path ([IO.Path]::GetTempPath()) ('ge-publish-test-' + [guid]::NewGuid().ToString('N'))
$live = Join-Path $root 'lens'
$entry = 'Synthetic.Lens.dll'
$publishScenario = 'success'
$moveScenario = 'success'

function dotnet {
    $output = $args[([array]::IndexOf($args, '-o') + 1)]
    if ($publishScenario -ne 'missing-entry') { [IO.File]::WriteAllText((Join-Path $output $entry), 'new') }
    $global:LASTEXITCODE = if ($publishScenario -eq 'failed') { 1 } else { 0 }
}

function Set-GuardianEyePrivateFolderAcl {
    param($Path, $InteractiveAccount, $InteractiveAccess)
    if ($publishScenario -eq 'acl-failed') { throw 'Synthetic ACL failure.' }
}

function Move-GuardianEyeLensDirectory($Source, $Destination) {
    if ($moveScenario -eq 'locked' -and $Source -eq $live) { throw [IO.IOException]::new('Synthetic sharing violation.') }
    if ($moveScenario -in 'activation-failed', 'rollback-failed' -and (Split-Path -Leaf $Source) -like '*.stage-*') {
        throw [IO.IOException]::new('Synthetic activation failure.')
    }
    if ($moveScenario -eq 'rollback-failed' -and (Split-Path -Leaf $Source) -like '*.backup-*') {
        throw [IO.IOException]::new('Synthetic rollback failure.')
    }
    [IO.Directory]::Move($Source, $Destination)
}

function Assert-OldFiles {
    if ([IO.File]::ReadAllText((Join-Path $live $entry)) -ne 'old' -or
        -not [IO.File]::Exists((Join-Path $live 'obsolete.dll'))) {
        throw 'A failed publish altered the previous installation.'
    }
}

[IO.Directory]::CreateDirectory($live) | Out-Null
try {
    [IO.File]::WriteAllText((Join-Path $live $entry), 'old')
    [IO.File]::WriteAllText((Join-Path $live 'obsolete.dll'), 'old')
    foreach ($test in @(
        @{ Publish = 'failed'; Move = 'success'; Error = '*dotnet publish*exit code 1*' },
        @{ Publish = 'missing-entry'; Move = 'success'; Error = "*$entry*missing*" },
        @{ Publish = 'acl-failed'; Move = 'success'; Error = '*Synthetic ACL failure*' },
        @{ Publish = 'success'; Move = 'locked'; Error = '*Synthetic sharing violation*Close*retry*' },
        @{ Publish = 'success'; Move = 'activation-failed'; Error = '*Synthetic activation failure*Close*retry*' }
    )) {
        $publishScenario = $test.Publish
        $moveScenario = $test.Move
        $failure = $null
        try { Publish-GuardianEyeLens -Project 'Synthetic' -Output $live -Entry $entry -InteractiveAccount 'Synthetic' }
        catch { $failure = $_.Exception.Message }
        if ($failure -notlike $test.Error) { throw "Expected '$($test.Error)' but received '$failure'." }
        Assert-OldFiles
    }

    $publishScenario = 'success'
    $moveScenario = 'success'
    Publish-GuardianEyeLens -Project 'Synthetic' -Output $live -Entry $entry -InteractiveAccount 'Synthetic'
    if ([IO.File]::ReadAllText((Join-Path $live $entry)) -ne 'new' -or
        [IO.File]::Exists((Join-Path $live 'obsolete.dll'))) {
        throw 'A successful publish did not activate a complete new copy.'
    }
    if (@([IO.Directory]::GetFileSystemEntries($root)).Count -ne 1) { throw 'A completed test left a staging or backup directory.' }

    $moveScenario = 'rollback-failed'
    $failure = $null
    try { Publish-GuardianEyeLens -Project 'Synthetic' -Output $live -Entry $entry -InteractiveAccount 'Synthetic' }
    catch { $failure = $_.Exception.Message }
    $backups = [IO.Directory]::GetDirectories($root, '*.backup-*')
    if ($backups.Count -ne 1 -or [IO.Directory]::Exists($live) -or
        $failure -notlike "*Synthetic rollback failure*$($backups[0])*" -or
        [IO.File]::ReadAllText((Join-Path $backups[0] $entry)) -ne 'new') {
        throw 'A failed rollback should preserve the installed files at the reported backup path.'
    }
    Write-Output 'Lens publish preservation and rollback checks passed.'
} finally {
    if ((Split-Path -Parent ([IO.Path]::GetFullPath($root))) -eq [IO.Path]::GetTempPath().TrimEnd('\', '/') -and
        (Split-Path -Leaf $root) -like 'ge-publish-test-*') { [IO.Directory]::Delete($root, $true) }
}
