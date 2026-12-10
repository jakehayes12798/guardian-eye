# Restricts a GuardianEye folder (or file) to SYSTEM, Administrators and the accounts that need it.
#
# Order matters: the wanted grants are written first and inherited permissions are removed second, so the
# permissions are never empty and a failure part-way leaves access wider than intended, never locked out.
# Only the top folder is changed directly. Files and subfolders below it keep inheriting from it: icacls cannot write
# explicit entries onto plain files from a folder grant, so removing inheritance below the top (icacls /inheritance:r /T)
# would leave every file with an empty permission list. Broad groups are removed explicitly (also below the top) instead
# of resetting the tree, which would drop the entries that let the next step repair files owned by another account.

function Invoke-GuardianEyeIcacls {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string[]]$Arguments,
        [Parameter(Mandatory)][string]$Purpose
    )

    $icacls = (Get-Command icacls.exe -ErrorAction Stop).Source
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = ((& $icacls $Path @Arguments 2>&1 | ForEach-Object { "$_" }) -join ' ').Trim()
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previous }

    if ($code -ne 0) {
        throw ("Could not $Purpose on '$Path': icacls exited with code $code and reported: $output " +
            "Permissions on this path may be partly changed (never emptied). Inspect them with: icacls '$Path'. " +
            "Run the script from an elevated PowerShell as the Windows user that owns GuardianEye, check that every account named " +
            "in the call exists, then run it again. If access was lost, restore it with: icacls '$Path' /grant 'Administrators:(OI)(CI)F' /T")
    }
}

function Set-GuardianEyePrivateFolderAcl {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [string]$InteractiveAccount,
        [ValidateSet('R', 'RX', 'M')][string]$InteractiveAccess = 'M',
        [string]$ServiceAccount,
        [ValidateSet('R', 'RX', 'M')][string]$ServiceAccess = 'R'
    )

    $fullPath = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Container)) {
        throw "Folder does not exist: '$fullPath'. Create it, or run the step that creates it first (for example the publish or install script), then run this again."
    }

    $rules = @('*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F')
    if ($InteractiveAccount) { $rules += "${InteractiveAccount}:(OI)(CI)$InteractiveAccess" }
    if ($ServiceAccount) { $rules += "${ServiceAccount}:(OI)(CI)$ServiceAccess" }

    Invoke-GuardianEyeIcacls -Path $fullPath -Purpose 'set the allowed permissions' -Arguments (@('/grant:r') + $rules)
    Invoke-GuardianEyeIcacls -Path $fullPath -Purpose 'disable inherited permissions' -Arguments @('/inheritance:r')
    # Everyone, Authenticated Users and Users: drop any explicit grant left over from earlier setups.
    Invoke-GuardianEyeIcacls -Path $fullPath -Purpose 'remove broad group permissions' -Arguments @('/remove:g', '*S-1-1-0', '*S-1-5-11', '*S-1-5-32-545', '/T', '/C')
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
        throw "File does not exist: '$fullPath'. Create it first, then run this again."
    }

    Invoke-GuardianEyeIcacls -Path $fullPath -Purpose 'set the allowed permissions' -Arguments @('/grant:r', '*S-1-5-18:F', '*S-1-5-32-544:F', "${InteractiveAccount}:$InteractiveAccess", '/C')
    Invoke-GuardianEyeIcacls -Path $fullPath -Purpose 'disable inherited permissions' -Arguments @('/inheritance:r', '/C')
    Invoke-GuardianEyeIcacls -Path $fullPath -Purpose 'remove broad group permissions' -Arguments @('/remove:g', '*S-1-1-0', '*S-1-5-11', '*S-1-5-32-545', '/C')
}
