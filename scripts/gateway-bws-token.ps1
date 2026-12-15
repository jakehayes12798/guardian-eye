# Chooses the Secrets Manager machine-account token the installed gateway service runs with (Issue #146, docs/adr/0025-gateway-secrets-access.md).
#
# The gateway is internet-facing, so it gets its OWN token for a machine account limited to the gateway project. The host's broad
# BWS_ACCESS_TOKEN (the one the host's own scripts and Lenses use) is never copied into the gateway's settings file unless the operator
# says so explicitly with -UseHostBwsToken, a transitional escape hatch that warns on every run. Nothing here prints a token.

$script:GatewayBwsTokenEnvironmentVariable = 'GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN'
$script:GatewayBwsTokenSettingsKey = 'GuardianEye:Secrets:BwsAccessToken'

function ConvertFrom-GatewaySecureString {
    # Returns a SecureString's text, or $null when it is null or empty. The BSTR copy is zeroed again straight away.
    [CmdletBinding()]
    param([securestring]$Value)

    if ($null -eq $Value -or $Value.Length -eq 0) { return $null }
    $pointer = [IntPtr]::Zero
    try {
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    } finally {
        if ($pointer -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
    }
}

function Resolve-GatewayBwsAccessToken {
    # Decides which token goes into the gateway's settings file.
    #   -ParameterToken    the installer's -GatewayBwsAccessToken
    #   -EnvironmentToken  the value of GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN
    #   -HostToken         the value of BWS_ACCESS_TOKEN (the host's broad token); only ever compared with, or used when -UseHostToken is set
    #   -Required          whether a configured integration (document encryption, Plaid, health portals) reads Secrets Manager
    # Returns an object with Token (text or $null) and Source ('parameter', 'environment', 'host' or 'none'). Throws, with the cause and the
    # next step, instead of quietly choosing the host token.
    [CmdletBinding()]
    param(
        [securestring]$ParameterToken,
        [string]$EnvironmentToken,
        [string]$HostToken,
        [switch]$UseHostToken,
        [Parameter(Mandatory)][bool]$Required
    )

    $envName = $script:GatewayBwsTokenEnvironmentVariable
    $supplied = ConvertFrom-GatewaySecureString $ParameterToken
    $source = 'parameter'
    if (-not $supplied -and -not [string]::IsNullOrWhiteSpace($EnvironmentToken)) { $supplied = $EnvironmentToken; $source = 'environment' }
    if ($supplied) { $supplied = $supplied.Trim() }

    if ($supplied -and $UseHostToken) {
        throw "Both a gateway token (-GatewayBwsAccessToken or $envName) and -UseHostBwsToken were given. Choose one: remove -UseHostBwsToken to run the gateway on its own token, or remove the gateway token to keep using the host token for now."
    }

    if ($UseHostToken) {
        if ([string]::IsNullOrWhiteSpace($HostToken)) {
            throw "-UseHostBwsToken was given but BWS_ACCESS_TOKEN is not set in this session, so there is no host token to use. Set BWS_ACCESS_TOKEN, or supply the gateway's own token with -GatewayBwsAccessToken or $envName."
        }
        return [pscustomobject]@{ Token = $HostToken.Trim(); Source = 'host' }
    }

    if ($supplied) {
        if (-not [string]::IsNullOrWhiteSpace($HostToken) -and $supplied -ceq $HostToken.Trim()) {
            throw "The gateway token from the $source is identical to BWS_ACCESS_TOKEN, the host's broad token, so the gateway would still be able to read every secret. Create a separate Secrets Manager machine account for the gateway (docs/operations.md, 'Gateway secrets access'), then pass that account's token instead. To keep the host token deliberately, remove the gateway token and add -UseHostBwsToken."
        }
        return [pscustomobject]@{ Token = $supplied; Source = $source }
    }

    if ($Required) {
        throw "The gateway needs its own Secrets Manager machine-account token and none was supplied. The host's BWS_ACCESS_TOKEN is not used for the gateway because it can read every secret. Create the gateway machine account and project (docs/operations.md, 'Gateway secrets access'), then pass its token as -GatewayBwsAccessToken (a SecureString) or set $envName in this elevated session, and run the installer again. To keep running on the host token while you migrate, add -UseHostBwsToken (not recommended; it warns on every run)."
    }
    return [pscustomobject]@{ Token = $null; Source = 'none' }
}

function Assert-NoHostTokenInSettings {
    # Safety net run on the finished settings object before it is written: the host's broad token must not be anywhere in it unless the operator
    # chose -UseHostBwsToken. Compares the serialised settings with the token; neither is printed.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]$Settings,
        [string]$HostToken,
        [switch]$AllowHostToken
    )

    if ($AllowHostToken -or [string]::IsNullOrWhiteSpace($HostToken)) { return }
    $json = $Settings | ConvertTo-Json -Depth 10
    if ($json.Contains($HostToken.Trim())) {
        throw "The host's BWS_ACCESS_TOKEN would be written into the gateway's settings file, which the internet-facing service can read. Nothing was written. Remove the host token from the Gateway User Secrets or settings (any '*:BwsAccessToken' key), supply the gateway's own token with -GatewayBwsAccessToken, and run the installer again."
    }
}
