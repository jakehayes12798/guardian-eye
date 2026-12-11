using GuardianEye.Core.Configuration;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Lens.Health.Services;

/// <summary>Reads a secret's value from Bitwarden Secrets Manager (the <c>bws</c> CLI and <c>BWS_ACCESS_TOKEN</c>). Configuration holds only the secret's id.</summary>
public static class VaultSecrets
{
    /// <summary>Null when <paramref name="secretId"/> is empty (no secret is configured, as for a public client).</summary>
    public static string? Read(string? secretId, string what)
    {
        if (secretId is not { Length: > 0 })
            return null;
        try
        {
            var fromVault = new ConfigurationBuilder()
                .AddSecretsManager([new SecretMapping(secretId, "Secret")])
                .Build();
            return fromVault["Secret"]?.Trim()
                ?? throw new InvalidOperationException(
                    $"Secrets Manager item '{secretId}' returned no value for the {what}. Verify the item ID and project access."
                );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Could not read the {what} from Secrets Manager item '{secretId}': {ex.Message} Check BWS_ACCESS_TOKEN, bws availability, and project access.",
                ex
            );
        }
    }

    /// <summary>Reads OAuth client IDs or client secrets off the calling thread because the CLI call blocks.</summary>
    public static Task<string?> ReadAsync(string? secretId, CancellationToken ct) =>
        Task.Run(() => Read(secretId, "Epic or Healow OAuth client ID or client secret"), ct);
}
