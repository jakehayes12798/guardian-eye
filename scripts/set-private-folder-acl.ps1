function Set-GuardianEyePrivateFolderAcl {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$InteractiveAccount,
        [ValidateSet('R', 'RX', 'M')][string]$InteractiveAccess = 'M',
        [string]$ServiceAccount,
        [ValidateSet('R', 'RX', 'M')][string]$ServiceAccess = 'R'
    )

    $fullPath = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Container)) {
        throw "Folder does not exist: $fullPath"
    }

    $icacls = (Get-Command icacls.exe -ErrorAction Stop).Source
    # Reset removes old explicit grants; disabling inheritance then leaves only the identities granted below.
    & $icacls $fullPath /reset /T /C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not reset permissions on '$fullPath'." }
    & $icacls $fullPath /inheritance:r /T /C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not disable inherited permissions on '$fullPath'." }

    $rules = @(
        '*S-1-5-18:(OI)(CI)F',
        '*S-1-5-32-544:(OI)(CI)F',
        "${InteractiveAccount}:(OI)(CI)$InteractiveAccess"
    )
    if ($ServiceAccount) { $rules += "${ServiceAccount}:(OI)(CI)$ServiceAccess" }
    & $icacls $fullPath /grant:r @rules /T /C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not set permissions on '$fullPath'." }
}

function Set-GuardianEyePrivateFileAcl {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$InteractiveAccount,
        [ValidateSet('R', 'M')][string]$InteractiveAccess = 'M'
    )

    $fullPath = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        throw "File does not exist: $fullPath"
    }

    $icacls = (Get-Command icacls.exe -ErrorAction Stop).Source
    & $icacls $fullPath /reset /C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not reset permissions on '$fullPath'." }
    & $icacls $fullPath /inheritance:r /C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not disable inherited permissions on '$fullPath'." }
    & $icacls $fullPath /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' "${InteractiveAccount}:$InteractiveAccess" /C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not set permissions on '$fullPath'." }
}
