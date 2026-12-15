# Shared by the Pets and Health publishers. All file moves are between siblings on the same volume.
function Move-GuardianEyeLensDirectory {
    param([string]$Source, [string]$Destination)

    for ($attempt = 1; $attempt -le 8; $attempt++) {
        try {
            [IO.Directory]::Move($Source, $Destination)
            return
        } catch {
            $cause = $_.Exception.GetBaseException()
            if ($attempt -eq 8 -or
                ($cause -isnot [IO.IOException] -and $cause -isnot [UnauthorizedAccessException])) { throw }
            Start-Sleep -Milliseconds 500
        }
    }
}

function Remove-GuardianEyeLensTemporaryDirectory {
    param([string]$Path, [string]$Parent, [string]$ExpectedName)

    $directory = [IO.DirectoryInfo]::new([IO.Path]::GetFullPath($Path))
    if ($directory.Parent.FullName -ne $Parent -or $directory.Name -ne $ExpectedName) {
        throw "Lens cleanup refused '$Path' because it is outside the generated publish location. Inspect and remove the temporary folder manually."
    }
    if ($directory.Exists) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Lens cleanup refused '$Path' because the temporary folder is a link. Inspect it before removing it manually."
        }
        $directory.Delete($true)
    }
}

function Publish-GuardianEyeLens {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Project,
        [Parameter(Mandatory)][string]$Output,
        [Parameter(Mandatory)][string]$Entry,
        [Parameter(Mandatory)][string]$InteractiveAccount
    )

    $directory = [IO.DirectoryInfo]::new($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output))
    if (-not $directory.Parent) { throw "Lens output '$Output' is a drive root. Choose a dedicated Lens folder and retry." }
    $outputPath = $directory.FullName
    $parent = $directory.Parent.FullName
    $installed = $directory.Exists
    if ($installed -and
        (($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
         ((Get-ChildItem -LiteralPath $outputPath -Force | Select-Object -First 1) -and
          -not [IO.File]::Exists((Join-Path $outputPath $Entry))))) {
        throw "Lens output '$outputPath' is a link or contains files without '$Entry'. Choose an empty folder or the existing Lens publish folder and retry."
    }

    $suffix = [guid]::NewGuid().ToString('N')
    $stageName = ".$($directory.Name).stage-$suffix"
    $backupName = ".$($directory.Name).backup-$suffix"
    $stage = Join-Path $parent $stageName
    $backup = Join-Path $parent $backupName
    try { [IO.Directory]::CreateDirectory($stage) | Out-Null }
    catch {
        throw "Could not create the Lens staging folder '$stage' ($($_.Exception.GetBaseException().Message)). Check write access to '$parent' and retry."
    }
    $movedPrevious = $false
    try {
        & dotnet publish $Project -c Release -o $stage
        if ($LASTEXITCODE -ne 0) {
            throw "Lens dotnet publish failed with exit code $LASTEXITCODE. The installed files are unchanged. Fix the build error above and retry."
        }
        if (-not [IO.File]::Exists((Join-Path $stage $Entry))) {
            throw "Lens publish could not activate '$outputPath' because '$Entry' is missing from the staged output. Check the project and build output, then retry."
        }
        Set-GuardianEyePrivateFolderAcl -Path $stage -InteractiveAccount $InteractiveAccount -InteractiveAccess M
        try {
            if ($installed) {
                Move-GuardianEyeLensDirectory $outputPath $backup
                $movedPrevious = $true
            }
            Move-GuardianEyeLensDirectory $stage $outputPath
        } catch {
            $activationError = $_.Exception.GetBaseException().Message
            if ($movedPrevious) {
                try { Move-GuardianEyeLensDirectory $backup $outputPath }
                catch {
                    $rollbackError = $_.Exception.GetBaseException().Message
                    throw "Lens activation failed at '$outputPath' ($activationError). Restoring the prior build failed ($rollbackError). The prior build is at '$backup'. Close clients and restore that folder before reconnecting."
                }
            }
            throw "Lens activation failed at '$outputPath' ($activationError). Close any MCP clients using this Lens, check write access to the publish folder, and retry."
        }

        if ($movedPrevious) {
            try { Remove-GuardianEyeLensTemporaryDirectory $backup $parent $backupName }
            catch { Write-Warning "The new Lens is installed. Removing the old copy at '$backup' failed ($($_.Exception.GetBaseException().Message)). Close stale Lens processes and remove that backup when it is no longer needed." }
        }
    } finally {
        try { Remove-GuardianEyeLensTemporaryDirectory $stage $parent $stageName }
        catch { Write-Warning "Could not remove the staging folder '$stage' ($($_.Exception.GetBaseException().Message)). Close applications using it and remove it manually." }
    }
}
