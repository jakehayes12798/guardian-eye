# Keeps the host's broad Secrets Manager token (the one the host's own scripts and Lenses use) out of the Windows user environment
# (Issue #146, docs/operations.md 'Gateway secrets access'). The token is saved encrypted with Windows DPAPI for the current user and loaded
# into ONE process's BWS_ACCESS_TOKEN when a script needs it, instead of sitting in every program the user starts.
#
# Honest limits: DPAPI protects the file from other Windows users and from being copied to another machine. A program running as the same
# user can still decrypt it, exactly as it could read a user environment variable, so this narrows exposure rather than removing it.
# It is not used by the gateway service, which has its own, narrower token. Nothing here prints a token.

function Get-HostBwsTokenPath {
    # Where the encrypted host token is kept: the user's local profile, not a roaming or shared folder.
    [CmdletBinding()]
    param()

    $base = $env:LOCALAPPDATA
    if (-not $base) { $base = [Environment]::GetFolderPath('LocalApplicationData') }
    if (-not $base) { throw 'Could not find the local application data folder, so there is nowhere to keep the host token. Set LOCALAPPDATA and retry.' }
    return Join-Path $base 'GuardianEye\host-bws-token.dpapi'
}

function Assert-HostBwsTokenPlatform {
    # DPAPI exists only on Windows; ConvertFrom-SecureString without a key would otherwise write an unprotected value elsewhere.
    if (Get-Variable -Name IsWindows -ValueOnly -ErrorAction SilentlyContinue) { return }
    if ($PSVersionTable.PSVersion.Major -ge 6) {
        throw 'The host token is protected with Windows DPAPI, which is not available on this operating system. Run this on the Windows host.'
    }
}

function Save-HostBwsToken {
    # Encrypts a token for the current Windows user and saves it. Returns the path.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][securestring]$Token,
        [string]$Path = (Get-HostBwsTokenPath)
    )

    Assert-HostBwsTokenPlatform
    if ($Token.Length -eq 0) { throw 'The host token was empty, so nothing was saved. Paste the machine-account token when prompted.' }
    New-Item -ItemType Directory -Force (Split-Path -Parent $Path) | Out-Null
    ConvertFrom-SecureString -SecureString $Token | Set-Content -Path $Path -Encoding ascii
    return $Path
}

function Import-HostBwsToken {
    # Puts the saved host token into this process's BWS_ACCESS_TOKEN when it is not already set. Returns $true when a token is available.
    [CmdletBinding()]
    param([string]$Path = (Get-HostBwsTokenPath))

    if ($env:BWS_ACCESS_TOKEN) { return $true }
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    Assert-HostBwsTokenPlatform
    try {
        $secure = ConvertTo-SecureString (Get-Content -LiteralPath $Path -Raw).Trim()
    } catch {
        throw "The saved host token at '$Path' could not be decrypted ($($_.Exception.Message)). It can only be read by the Windows user that saved it, on the machine that saved it. Run Save-HostBwsToken again with the token from your password manager."
    }
    $pointer = [IntPtr]::Zero
    try {
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        $env:BWS_ACCESS_TOKEN = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    } finally {
        if ($pointer -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
    }
    return $true
}

function Remove-UserBwsTokenEnvironment {
    # Deletes BWS_ACCESS_TOKEN from the Windows USER environment, only after a saved copy exists, so the token cannot be lost.
    # Programs already running keep their copy until restarted. Machine-level variables are not touched.
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Path = (Get-HostBwsTokenPath))

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "No saved host token at '$Path', so BWS_ACCESS_TOKEN was left in the user environment. Run Save-HostBwsToken first (the token is in your password manager), then run this again."
    }
    if ($PSCmdlet.ShouldProcess('the Windows user environment', 'remove BWS_ACCESS_TOKEN')) {
        [Environment]::SetEnvironmentVariable('BWS_ACCESS_TOKEN', $null, 'User')
    }
}
