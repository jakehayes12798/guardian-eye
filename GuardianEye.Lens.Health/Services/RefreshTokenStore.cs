using System.Diagnostics;
using System.Text.Json;

namespace GuardianEye.Lens.Health.Services;

/// <summary>Where the rotating health portal refresh tokens live. Each token is a bearer credential for one person's record, so it is never kept in the database.</summary>
public interface IRefreshTokenStore
{
    /// <summary>Stores a new secret and returns its id.</summary>
    Task<string> CreateAsync(string name, string value, CancellationToken ct);

    Task<string> ReadAsync(string secretId, CancellationToken ct);

    Task WriteAsync(string secretId, string value, CancellationToken ct);
}

/// <summary>
/// Keeps refresh tokens in Bitwarden Secrets Manager through the <c>bws</c> CLI, which reads its machine-account token from
/// <c>BWS_ACCESS_TOKEN</c> (docs/adr/0005-secrets-via-bitwarden-on-host.md). The CLI takes a secret's value as an argument,
/// so it is visible to other processes of the same Windows user for the moment the command runs; error messages never repeat
/// the arguments.
/// </summary>
public sealed class BwsRefreshTokenStore(string projectId) : IRefreshTokenStore
{
    public async Task<string> CreateAsync(string name, string value, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(
            await RunAsync(["secret", "create", name, value, projectId], ct)
        );
        return
            json.RootElement.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } s
            ? s
            : throw new InvalidOperationException(
                "Secrets Manager did not return the new secret's id."
            );
    }

    public async Task<string> ReadAsync(string secretId, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(await RunAsync(["secret", "get", secretId], ct));
        return
            json.RootElement.TryGetProperty("value", out var v)
            && v.GetString() is { Length: > 0 } s
            ? s
            : throw new InvalidOperationException("The saved sign-in is empty in Secrets Manager.");
    }

    public async Task WriteAsync(string secretId, string value, CancellationToken ct) =>
        await RunAsync(["secret", "edit", "--value", value, secretId], ct);

    private static async Task<string> RunAsync(string[] args, CancellationToken ct)
    {
        var info = new ProcessStartInfo("bws")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
            info.ArgumentList.Add(a);
        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("Could not start bws.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(true);
            }
            catch
            { /* already gone */
            }
            throw;
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"bws {args[0]} {args[1]} failed (exit {process.ExitCode}): {(await error).Trim()} (is BWS_ACCESS_TOKEN set?)"
            );
        return await output;
    }
}
