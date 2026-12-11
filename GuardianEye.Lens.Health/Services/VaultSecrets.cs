using System.Runtime.CompilerServices;
using GuardianEye.Core.Configuration;
using Microsoft.Extensions.Configuration;

[assembly: InternalsVisibleTo("GuardianEye.Tests")]

namespace GuardianEye.Lens.Health.Services;

/// <summary>Reads a secret's value from Bitwarden Secrets Manager (the <c>bws</c> CLI and <c>BWS_ACCESS_TOKEN</c>). Configuration holds only the secret's id.</summary>
public static class VaultSecrets
{
    /// <summary>Reads a secret's value, or returns null when no item id is configured.</summary>
    /// <param name="secretId">Bitwarden Secrets Manager item id.</param>
    /// <param name="what">Caller-specific purpose used to identify the failed read in errors.</param>
    /// <returns>The trimmed value, or null when no item id is configured.</returns>
    public static string? Read(string? secretId, string what)
    {
        if (secretId is not { Length: > 0 })
            return null;

        return ReadValue(
            secretId,
            what,
            id =>
            {
                var fromVault = new ConfigurationBuilder()
                    .AddSecretsManager([new SecretMapping(id, "Secret")])
                    .Build();
                return fromVault["Secret"];
            }
        );
    }

    internal static string? ReadValue(
        string? secretId,
        string what,
        Func<string, string?> readValue
    )
    {
        if (secretId is not { Length: > 0 })
            return null;

        string? value;
        try
        {
            value = readValue(secretId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Could not read {what} from Secrets Manager item '{secretId}': {ex.Message} Check BWS_ACCESS_TOKEN, bws availability, and project access.",
                ex
            );
        }

        return value?.Trim()
            ?? throw new InvalidOperationException(
                $"Secrets Manager item '{secretId}' returned no value for {what}. Verify the item ID and project access."
            );
    }

    /// <summary>Reads the named secret off the calling thread because the BWS CLI call blocks.</summary>
    /// <param name="secretId">Bitwarden Secrets Manager item id.</param>
    /// <param name="what">Caller-specific purpose used to identify the failed read in errors.</param>
    /// <param name="ct">Cancellation token for scheduling the blocking BWS read.</param>
    /// <returns>The trimmed value, or null when no item id is configured.</returns>
    public static Task<string?> ReadAsync(string? secretId, string what, CancellationToken ct) =>
        Task.Run(() => Read(secretId, what), ct);
}
