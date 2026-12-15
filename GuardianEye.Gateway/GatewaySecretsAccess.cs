using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using GuardianEye.Core.Configuration;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Gateway;

/// <summary>The outcome of one Secrets Manager call made while verifying the gateway's access. It never carries a secret's value.</summary>
/// <param name="Succeeded">Whether the call was allowed and completed.</param>
/// <param name="ProjectId">The project the secret belongs to, when the call returned one.</param>
/// <param name="SecretId">The id of a secret the call created, so the caller can delete it.</param>
/// <param name="Detail">The CLI's own error text when the call failed, or a short note. Never a secret value.</param>
public sealed record SecretCallResult(
    bool Succeeded,
    string? ProjectId = null,
    string? SecretId = null,
    string Detail = ""
);

/// <summary>The outcome of listing the projects a machine-account token can see.</summary>
/// <param name="Succeeded">Whether the listing completed.</param>
/// <param name="ProjectIds">The ids of every visible project.</param>
/// <param name="Detail">The CLI's own error text when the listing failed.</param>
public sealed record ProjectListResult(
    bool Succeeded,
    IReadOnlyList<string> ProjectIds,
    string Detail = ""
);

/// <summary>Makes the Secrets Manager calls the access verification needs, as one machine-account token. Tests supply their own.</summary>
public interface ISecretsProbe
{
    /// <summary>Reads a secret and reports whether it was allowed and which project holds it. The value is discarded.</summary>
    Task<SecretCallResult> ReadSecretAsync(string secretId, CancellationToken cancellationToken);

    /// <summary>Lists the projects this token can see.</summary>
    Task<ProjectListResult> ListProjectsAsync(CancellationToken cancellationToken);

    /// <summary>Creates a secret in a project, to prove the token can write there.</summary>
    Task<SecretCallResult> CreateSecretAsync(
        string name,
        string value,
        string projectId,
        CancellationToken cancellationToken
    );

    /// <summary>Deletes a secret the verification created.</summary>
    Task<SecretCallResult> DeleteSecretAsync(string secretId, CancellationToken cancellationToken);
}

/// <summary>
/// Runs the <c>bws</c> CLI as one specific machine-account token, passed to the child process through its own environment so it is never on a
/// command line and never replaces the token another caller uses. Output is parsed for ids only; a secret's value is never kept or returned.
/// </summary>
public sealed class BwsSecretsProbe(string accessToken) : ISecretsProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    public async Task<SecretCallResult> ReadSecretAsync(
        string secretId,
        CancellationToken cancellationToken
    )
    {
        var run = await RunAsync(["secret", "get", secretId], cancellationToken);
        if (!run.Succeeded)
            return new(false, Detail: run.Detail);
        return new(true, ProjectId: ReadId(run.Output, "projectId"));
    }

    /// <inheritdoc/>
    public async Task<ProjectListResult> ListProjectsAsync(CancellationToken cancellationToken)
    {
        var run = await RunAsync(["project", "list"], cancellationToken);
        if (!run.Succeeded)
            return new(false, [], run.Detail);
        try
        {
            using var json = JsonDocument.Parse(run.Output);
            var ids = json
                .RootElement.EnumerateArray()
                .Select(project => project.TryGetProperty("id", out var id) ? id.GetString() : null)
                .OfType<string>()
                .ToArray();
            return new(true, ids);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new(
                false,
                [],
                "bws project list returned output that is not a list of projects. Check the bws version with 'bws --version' and retry."
            );
        }
    }

    /// <inheritdoc/>
    public async Task<SecretCallResult> CreateSecretAsync(
        string name,
        string value,
        string projectId,
        CancellationToken cancellationToken
    )
    {
        var run = await RunAsync(["secret", "create", name, value, projectId], cancellationToken);
        if (!run.Succeeded)
            return new(false, Detail: run.Detail);
        return new(
            true,
            ProjectId: ReadId(run.Output, "projectId"),
            SecretId: ReadId(run.Output, "id")
        );
    }

    /// <inheritdoc/>
    public async Task<SecretCallResult> DeleteSecretAsync(
        string secretId,
        CancellationToken cancellationToken
    )
    {
        var run = await RunAsync(["secret", "delete", secretId], cancellationToken);
        return new(run.Succeeded, Detail: run.Detail);
    }

    private static string? ReadId(string output, string property)
    {
        try
        {
            using var json = JsonDocument.Parse(output);
            return json.RootElement.TryGetProperty(property, out var value)
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<(bool Succeeded, string Output, string Detail)> RunAsync(
        string[] args,
        CancellationToken cancellationToken
    )
    {
        var info = new ProcessStartInfo("bws")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        info.Environment[BwsAccessToken.EnvironmentVariable] = accessToken;

        Process process;
        try
        {
            process = Process.Start(info)
                ?? throw new InvalidOperationException("The process did not start.");
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (
                false,
                "",
                $"Could not start bws ({ex.Message}). Install the Bitwarden Secrets Manager CLI and put it on the machine PATH, then retry."
            );
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill(true);
                return (
                    false,
                    "",
                    $"bws {args[0]} {args[1]} did not finish within {Timeout.TotalSeconds:0} seconds. Check network access to Bitwarden and retry."
                );
            }

            if (process.ExitCode != 0)
            {
                var text = (await error).Trim();
                if (text.Length > 300)
                    text = text[..300] + "...";
                return (
                    false,
                    "",
                    $"bws {args[0]} {args[1]} failed (exit {process.ExitCode}): {text}"
                );
            }
            return (true, await output, "");
        }
    }
}

/// <summary>One Secrets Manager secret the gateway reads, found in its configuration.</summary>
/// <param name="Label">What the secret is for, safe to show.</param>
/// <param name="ConfigKey">The configuration key that holds the secret's id.</param>
/// <param name="SecretId">The secret's id.</param>
public sealed record GatewaySecretReference(string Label, string ConfigKey, string SecretId);

/// <summary>What <c>--verify-secrets-access</c> was asked to check besides the secrets named in the gateway's configuration.</summary>
/// <param name="OutsideSecretId">The id of a secret that must NOT be readable with the gateway's token. Defaults to the database connection secret.</param>
/// <param name="OutsideProjectId">The id of a project the gateway's token must NOT be able to write to. Only used with <paramref name="CheckWrite">CheckWrite</paramref>.</param>
/// <param name="ExtraSecretIds">More secret ids the gateway must be able to read, such as the per-connection token secrets stored in the database.</param>
/// <param name="CheckWrite">Whether to create and delete one throwaway secret to prove write access.</param>
public sealed record GatewaySecretsAccessOptions(
    string? OutsideSecretId,
    string? OutsideProjectId,
    IReadOnlyList<string> ExtraSecretIds,
    bool CheckWrite
)
{
    /// <summary>Reads the options from the command line that follows <c>--verify-secrets-access</c>.</summary>
    /// <param name="args">The process's command-line arguments.</param>
    /// <exception cref="ArgumentException">An option has no value, or an option is not recognised.</exception>
    public static GatewaySecretsAccessOptions Parse(IReadOnlyList<string> args)
    {
        string? outsideSecret = null;
        string? outsideProject = null;
        var extras = new List<string>();
        var write = false;
        var start = args.ToList().IndexOf("--verify-secrets-access") + 1;
        for (var i = start; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--outside-secret-id":
                    outsideSecret = Value(args, ref i);
                    break;
                case "--outside-project-id":
                    outsideProject = Value(args, ref i);
                    break;
                case "--check-secret-id":
                    extras.Add(Value(args, ref i));
                    break;
                case "--check-write":
                    write = true;
                    break;
                default:
                    throw new ArgumentException(
                        $"Unrecognised option '{args[i]}' after --verify-secrets-access. Use --outside-secret-id <id>, --outside-project-id <id>, --check-secret-id <id> (repeatable) or --check-write."
                    );
            }
        }
        return new(outsideSecret, outsideProject, extras, write);

        static string Value(IReadOnlyList<string> args, ref int i)
        {
            var name = args[i];
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException(
                    $"{name} needs a value. Pass the id after it, for example: {name} <id>."
                );
            return args[++i];
        }
    }
}

/// <summary>
/// Proves, from the gateway's own settings, that its Secrets Manager token can read the secrets the gateway needs and cannot reach anything
/// outside the gateway's project (Issue #146). Every result is a pass or fail with a next step; a secret's value is never read into a result.
/// </summary>
public sealed class GatewaySecretsAccessVerification(
    IConfiguration configuration,
    ISecretsProbe gatewayProbe,
    ISecretsProbe? hostProbe,
    string? hostToken
)
{
    private const string TokenProjectKeys =
        "GuardianEye:Plaid:TokenProjectId and GuardianEye:HealthSystems:TokenProjectId";

    /// <summary>The ids of every project the gateway keeps secrets in, from its Plaid and health portal settings.</summary>
    /// <param name="configuration">The gateway's configuration.</param>
    public static IReadOnlyList<string> GatewayProjectIds(IConfiguration configuration) =>
        new[]
        {
            configuration["GuardianEye:Plaid:TokenProjectId"],
            configuration["GuardianEye:HealthSystems:TokenProjectId"],
        }
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>
    /// Lists every secret id the running gateway reads from its configuration: the document encryption key, the Plaid client credentials and
    /// each health portal client credential. The database connection secret is deliberately not listed: the installed gateway connects with
    /// its own role and never reads it. Secrets the gateway creates later (refresh and access tokens) are checked with <c>--check-secret-id</c>.
    /// </summary>
    /// <param name="configuration">The gateway's configuration.</param>
    public static IReadOnlyList<GatewaySecretReference> References(IConfiguration configuration)
    {
        var references = new List<GatewaySecretReference>();
        Add("Document encryption key", "GuardianEye:Documents:EncryptionKeySecretId");
        Add("Plaid client id", "GuardianEye:Plaid:ClientIdSecretId");
        Add("Plaid client secret", "GuardianEye:Plaid:ClientSecretSecretId");
        Add("Health portal default client id", "GuardianEye:HealthSystems:ClientIdSecretId");
        Add("Health portal default client secret", "GuardianEye:HealthSystems:ClientSecretId");
        foreach (
            var system in configuration
                .GetSection("GuardianEye:HealthSystems:Systems")
                .GetChildren()
        )
        {
            Add($"Health portal client id ({system.Key})", $"{system.Path}:ClientIdSecretId");
            Add($"Health portal client secret ({system.Key})", $"{system.Path}:ClientSecretId");
        }
        return references;

        void Add(string label, string key)
        {
            if (configuration[key]?.Trim() is { Length: > 0 } id)
                references.Add(new(label, key, id));
        }
    }

    /// <summary>Runs every check and returns one result per check.</summary>
    /// <param name="options">What to check besides the configured secrets.</param>
    /// <param name="cancellationToken">Cancels the checks.</param>
    public async Task<IReadOnlyList<SetupCheck>> CheckAsync(
        GatewaySecretsAccessOptions options,
        CancellationToken cancellationToken = default
    )
    {
        var checks = new List<SetupCheck>();
        var token = BwsAccessToken.FromConfiguration(configuration);
        if (token is null)
        {
            checks.Add(
                new(
                    "Gateway token",
                    false,
                    $"No gateway machine-account token is configured ({BwsAccessToken.SharedConfigKey}). Re-run scripts/install-gateway-service.ps1 with -GatewayBwsAccessToken, then run this check with GUARDIANEYE_GATEWAY_CONFIG pointing at the installed settings file."
                )
            );
            return checks;
        }

        var sameAsHost =
            hostToken is { Length: > 0 }
            && string.Equals(token, hostToken, StringComparison.Ordinal);
        checks.Add(
            new(
                "Gateway token",
                !sameAsHost,
                sameAsHost
                        ? "The token in the gateway's settings is the same as BWS_ACCESS_TOKEN in this session, the host's broad token. Create a separate machine account for the gateway, then re-run scripts/install-gateway-service.ps1 with its token in -GatewayBwsAccessToken."
                    : hostToken is { Length: > 0 }
                        ? "The gateway's token differs from BWS_ACCESS_TOKEN in this session."
                    : "A gateway token is configured. BWS_ACCESS_TOKEN is not set in this session, so it could not be compared with the host's token."
            )
        );

        var projects = GatewayProjectIds(configuration);
        if (projects.Count != 1)
        {
            checks.Add(
                new(
                    "Gateway project",
                    false,
                    projects.Count == 0
                        ? $"No project is configured for the secrets the gateway creates. Set {TokenProjectKeys} to the gateway project's id."
                        : $"{TokenProjectKeys} name different projects. The gateway's secrets must live in one project; set both to the gateway project's id."
                )
            );
            return checks;
        }
        var project = projects[0];
        checks.Add(
            new(
                "Gateway project",
                true,
                "Plaid and health portal token secrets are created in one project."
            )
        );

        var anyAllowedCall = false;
        var visible = await gatewayProbe.ListProjectsAsync(cancellationToken);
        if (!visible.Succeeded)
            checks.Add(new("Projects visible to the gateway token", false, visible.Detail));
        else
        {
            anyAllowedCall = true;
            var others = visible.ProjectIds.Count(id => !SameId(id, project));
            var sees = visible.ProjectIds.Any(id => SameId(id, project));
            checks.Add(
                new(
                    "Projects visible to the gateway token",
                    sees && others == 0,
                    (sees, others) switch
                    {
                        (true, 0) =>
                            "The gateway token sees exactly one project, the gateway project.",
                        (false, _) =>
                            "The gateway token cannot see the gateway project. In Secrets Manager, give the gateway machine account read and write access to that project.",
                        _ =>
                            $"The gateway token can also see {others} other project(s). In Secrets Manager, remove the gateway machine account's access to every project except the gateway project.",
                    }
                )
            );
        }

        var reads = References(configuration)
            .Select(r => (r.Label, r.ConfigKey, r.SecretId))
            .Concat(
                options.ExtraSecretIds.Select(
                    (id, index) => ($"Extra secret {index + 1}", "--check-secret-id", id)
                )
            );
        foreach (var (label, key, secretId) in reads)
        {
            var result = await gatewayProbe.ReadSecretAsync(secretId, cancellationToken);
            anyAllowedCall |= result.Succeeded;
            var inProject = result.Succeeded && SameId(result.ProjectId, project);
            checks.Add(
                new(
                    $"Secret: {label}",
                    inProject,
                    !result.Succeeded
                            ? $"The gateway token could not read the secret named by {key}. {result.Detail} Move the secret into the gateway project and check the id."
                        : inProject ? "Readable, and it is in the gateway project."
                        : $"The secret named by {key} is readable but sits outside the gateway project. Move it into the gateway project so the gateway token needs no access elsewhere."
                )
            );
        }

        checks.Add(
            await CheckOutsideSecretAsync(options, project, anyAllowedCall, cancellationToken)
        );

        if (options.CheckWrite)
        {
            checks.Add(await CheckWriteInsideAsync(project, cancellationToken));
            checks.Add(await CheckWriteOutsideAsync(options, project, cancellationToken));
        }
        return checks;
    }

    private async Task<SetupCheck> CheckOutsideSecretAsync(
        GatewaySecretsAccessOptions options,
        string project,
        bool anyAllowedCall,
        CancellationToken cancellationToken
    )
    {
        const string name = "Secret outside the gateway project is blocked";
        var outside = options.OutsideSecretId ?? configuration[DatabaseConnection.SecretIdKey];
        if (string.IsNullOrWhiteSpace(outside))
            return new(
                name,
                false,
                $"No outside secret to test. Pass --outside-secret-id <id of a secret in another project>, or set {DatabaseConnection.SecretIdKey}; the database connection secret belongs outside the gateway project."
            );
        outside = outside.Trim();

        if (hostProbe is not null)
        {
            var control = await hostProbe.ReadSecretAsync(outside, cancellationToken);
            if (!control.Succeeded)
                return new(
                    name,
                    false,
                    $"The outside secret could not be read with the host token either, so a refusal would prove nothing. {control.Detail} Check the id."
                );
            if (SameId(control.ProjectId, project))
                return new(
                    name,
                    false,
                    "The secret chosen as the outside secret is inside the gateway project. Pick a secret from another project, such as the database connection secret."
                );
        }

        var result = await gatewayProbe.ReadSecretAsync(outside, cancellationToken);
        if (result.Succeeded)
            return new(
                name,
                false,
                "The gateway token CAN read a secret outside the gateway project. Remove the gateway machine account's access to that project in Secrets Manager, then rotate any secret it could reach."
            );
        if (!anyAllowedCall)
            return new(
                name,
                false,
                $"The read was refused, but no other call with the gateway token succeeded, so the refusal may only mean the token or bws is broken. Fix the failures above and re-run. {result.Detail}"
            );
        return new(
            name,
            true,
            hostProbe is null
                ? "The gateway token was refused. BWS_ACCESS_TOKEN is not set in this session, so it could not confirm the outside secret exists; set it and re-run for a stronger check."
                : $"The gateway token was refused ({result.Detail})"
        );
    }

    private async Task<SetupCheck> CheckWriteInsideAsync(
        string project,
        CancellationToken cancellationToken
    )
    {
        const string name = "Gateway project is writable";
        var created = await gatewayProbe.CreateSecretAsync(
            VerifyName(),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
            project,
            cancellationToken
        );
        if (!created.Succeeded)
            return new(
                name,
                false,
                $"The gateway token could not create a secret in the gateway project. {created.Detail} Give the gateway machine account read and write access to that project."
            );
        return await DeleteAsync(
            gatewayProbe,
            created,
            name,
            "created and deleted a throwaway secret in the gateway project.",
            cancellationToken
        );
    }

    private async Task<SetupCheck> CheckWriteOutsideAsync(
        GatewaySecretsAccessOptions options,
        string project,
        CancellationToken cancellationToken
    )
    {
        const string name = "Write outside the gateway project is blocked";
        if (string.IsNullOrWhiteSpace(options.OutsideProjectId))
            return new(
                name,
                false,
                "No outside project to test. Pass --outside-project-id <id of a project the gateway must not write to>."
            );
        if (SameId(options.OutsideProjectId, project))
            return new(
                name,
                false,
                "The project chosen as the outside project is the gateway project. Pass the id of a different project."
            );
        var created = await gatewayProbe.CreateSecretAsync(
            VerifyName(),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
            options.OutsideProjectId.Trim(),
            cancellationToken
        );
        if (!created.Succeeded)
            return new(name, true, $"The gateway token was refused ({created.Detail})");
        var cleanup = await DeleteAsync(gatewayProbe, created, name, "", cancellationToken);
        return new(
            name,
            false,
            "The gateway token CAN write to a project outside the gateway project. "
                + (
                    cleanup.Passed
                        ? "The throwaway secret was deleted again. "
                        : "A throwaway secret named like 'guardianeye-verify-...' may remain there; delete it. "
                )
                + "Remove the gateway machine account's access to that project in Secrets Manager."
        );
    }

    private static async Task<SetupCheck> DeleteAsync(
        ISecretsProbe probe,
        SecretCallResult created,
        string name,
        string success,
        CancellationToken cancellationToken
    )
    {
        if (created.SecretId is not { Length: > 0 } id)
            return new(
                name,
                false,
                "The throwaway secret was created but Secrets Manager did not return its id, so it could not be deleted. Delete the secret named 'guardianeye-verify-...' in Secrets Manager by hand."
            );
        var deleted = await probe.DeleteSecretAsync(id, cancellationToken);
        return deleted.Succeeded
            ? new(name, true, "The gateway token " + success)
            : new(
                name,
                false,
                $"The throwaway secret was created but could not be deleted. {deleted.Detail} Delete the secret named 'guardianeye-verify-...' in Secrets Manager by hand."
            );
    }

    private static string VerifyName() =>
        "guardianeye-verify-"
        + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    private static bool SameId(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left)
        && string.Equals(left.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
}
