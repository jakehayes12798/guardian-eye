using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Core.Configuration;

/// <summary>
/// Identifies one Bitwarden Secrets Manager secret and the configuration key its value should populate.
/// </summary>
/// <param name="SecretId">The secret's id (GUID) in Bitwarden Secrets Manager.</param>
/// <param name="ConfigKey">The configuration key the secret's value is written to.</param>
public record SecretMapping(string SecretId, string ConfigKey);

/// <summary>
/// Supplies configuration values by reading secrets out of Bitwarden Secrets Manager via the <c>bws</c> CLI.
/// </summary>
public class SecretsManagerConfigurationSource(IReadOnlyList<SecretMapping> secrets)
    : IConfigurationSource
{
    /// <inheritdoc/>
    public IConfigurationProvider Build(IConfigurationBuilder builder) =>
        new SecretsManagerConfigurationProvider(secrets);
}

/// <remarks>Requires the <c>BWS_ACCESS_TOKEN</c> environment variable to already hold a valid Secrets Manager
/// machine-account access token (see docs/adr/0005-secrets-via-bitwarden-on-host.md); this provider never
/// prompts for or handles that token itself. Any secret this provider can't read (CLI missing, token invalid,
/// secret not found) is simply left unset, so another configuration source added earlier, such as User Secrets,
/// can still supply a fallback value.</remarks>
public class SecretsManagerConfigurationProvider(IReadOnlyList<SecretMapping> secrets)
    : ConfigurationProvider
{
    /// <inheritdoc/>
    public override void Load()
    {
        foreach (var secret in secrets)
        {
            if (TryGetSecret(secret.SecretId, out var value))
            {
                Data[secret.ConfigKey] = value;
            }
        }
    }

    private static bool TryGetSecret(string secretId, out string value)
    {
        value = "";
        try
        {
            var startInfo = new ProcessStartInfo("bws")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("secret");
            startInfo.ArgumentList.Add("get");
            startInfo.ArgumentList.Add(secretId);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(5000);

            if (process.ExitCode != 0 || string.IsNullOrEmpty(output))
            {
                return false;
            }

            // "bws secret get" prints a JSON object with a "value" field, confirmed against a real
            // `bws secret get <id>` run on 2026-12-09 (also: id, organizationId, projectId, key, note,
            // creationDate, revisionDate - all ignored here).
            using var document = JsonDocument.Parse(output);
            if (!document.RootElement.TryGetProperty("value", out var valueElement))
            {
                return false;
            }

            value = valueElement.GetString() ?? "";
            return !string.IsNullOrEmpty(value);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Extension methods for registering <see cref="SecretsManagerConfigurationSource">SecretsManagerConfigurationSource</see>.
/// </summary>
public static class SecretsManagerConfigurationExtensions
{
    /// <summary>
    /// Adds a configuration source that reads secrets from Bitwarden Secrets Manager.
    /// </summary>
    public static IConfigurationBuilder AddSecretsManager(
        this IConfigurationBuilder builder,
        IReadOnlyList<SecretMapping> secrets
    ) => builder.Add(new SecretsManagerConfigurationSource(secrets));
}
