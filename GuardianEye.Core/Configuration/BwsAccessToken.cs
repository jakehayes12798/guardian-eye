using Microsoft.Extensions.Configuration;

namespace GuardianEye.Core.Configuration;

/// <summary>
/// Finds the Bitwarden Secrets Manager machine-account token the installed gateway service must use, and hands it to the
/// <c>bws</c> CLI through <c>BWS_ACCESS_TOKEN</c> (docs/adr/0025-gateway-secrets-access.md). The service has no user profile, so the
/// installer writes the gateway's own, narrower token into its locked-down settings file; the host's broad token is never written there.
/// </summary>
public static class BwsAccessToken
{
    /// <summary>The environment variable the <c>bws</c> CLI reads its machine-account token from.</summary>
    public const string EnvironmentVariable = "BWS_ACCESS_TOKEN";

    /// <summary>The settings key the installer writes the gateway's token to. One key serves the document key, Plaid and health portal reads.</summary>
    public const string SharedConfigKey = "GuardianEye:Secrets:BwsAccessToken";

    /// <summary>
    /// Per-feature keys that earlier installers wrote, one copy of the same token for each feature. They are still honored so a settings file
    /// written before <see cref="SharedConfigKey">SharedConfigKey</see> existed keeps working until the installer is next run.
    /// </summary>
    public static IReadOnlyList<string> LegacyConfigKeys { get; } =
    [
        "GuardianEye:Documents:BwsAccessToken",
        "GuardianEye:Plaid:BwsAccessToken",
        "GuardianEye:HealthSystems:BwsAccessToken",
    ];

    /// <summary>Returns the token configured for this process, or null when none is configured. The shared key wins over the legacy keys.</summary>
    /// <param name="configuration">The gateway's configuration, including its settings file.</param>
    public static string? FromConfiguration(IConfiguration configuration)
    {
        foreach (var key in LegacyConfigKeys.Prepend(SharedConfigKey))
        {
            if (configuration[key]?.Trim() is { Length: > 0 } token)
                return token;
        }
        return null;
    }

    /// <summary>
    /// Makes this process's <c>bws</c> calls use the configured token. A configured token replaces whatever <c>BWS_ACCESS_TOKEN</c> already
    /// holds: the service must never silently fall back to a broader token that a machine-wide variable would otherwise supply.
    /// With no configured token the environment is left alone, so a developer's own session still works.
    /// </summary>
    /// <param name="configuration">The gateway's configuration, including its settings file.</param>
    /// <param name="setEnvironment">Stores the token in the process environment; null sets <c>BWS_ACCESS_TOKEN</c>. Tests pass their own.</param>
    /// <returns>True when a configured token was installed, false when the environment was left as it was.</returns>
    public static bool Apply(IConfiguration configuration, Action<string>? setEnvironment = null)
    {
        if (FromConfiguration(configuration) is not { } token)
            return false;

        (
            setEnvironment
            ?? (value => Environment.SetEnvironmentVariable(EnvironmentVariable, value))
        )(token);
        return true;
    }
}
