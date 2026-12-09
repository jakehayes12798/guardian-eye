using Microsoft.Extensions.Configuration;

namespace GuardianEye.Core.Configuration;

/// <summary>
/// Finds the shared database connection string for any Lens or the gateway, so each one does not carry its own copy of the lookup.
/// An explicit connection string wins (the installed gateway service uses its own least-privilege role this way, and a developer can
/// override); otherwise the string is read from Bitwarden Secrets Manager using the secret id in configuration. Only the id is kept in
/// User Secrets or settings files, never the password.
/// </summary>
public static class DatabaseConnection
{
    /// <summary>Same key as <c>DatabaseConfig.ConnectionStringKey</c> in GuardianEye.Data (a test keeps the two equal).</summary>
    public const string ConnectionStringKey = "GuardianEye:Database:ConnectionString";

    /// <summary>The Bitwarden Secrets Manager id of the secret that holds the connection string.</summary>
    public const string SecretIdKey = "GuardianEye:Database:ConnectionStringSecretId";

    private const string ResolvedKey = "Database:ResolvedConnectionString";

    /// <param name="configuration">The app's configuration.</param>
    /// <param name="project">The project whose User Secrets the setup message names, such as <c>GuardianEye.Lens.Pets</c>.</param>
    /// <param name="readSecret">Reads one secret's value by id; null uses the <c>bws</c> CLI. Tests pass their own.</param>
    public static string Resolve(
        IConfiguration configuration,
        string project,
        Func<string, string?>? readSecret = null
    )
    {
        if (configuration[ConnectionStringKey] is { Length: > 0 } direct)
            return direct;

        var secretId = configuration[SecretIdKey];
        if (string.IsNullOrWhiteSpace(secretId))
            throw new InvalidOperationException(
                $"Missing '{SecretIdKey}'. Store the Bitwarden Secrets Manager secret id with: dotnet user-secrets set \"{SecretIdKey}\" <secret-id> --project {project}"
            );

        var value = (readSecret ?? ReadFromVault)(secretId);
        return value is { Length: > 0 }
            ? value
            : throw new InvalidOperationException(
                $"Could not read the database connection string from Bitwarden Secrets Manager. Confirm BWS_ACCESS_TOKEN, the bws CLI, and secret id '{secretId}'."
            );
    }

    private static string? ReadFromVault(string secretId) =>
        new ConfigurationBuilder()
            .AddSecretsManager([new SecretMapping(secretId, ResolvedKey)])
            .Build()[ResolvedKey];
}
