using System.Diagnostics;

namespace GuardianEye.Tests;

/// <summary>Runs the Gateway BWS prompt checks as part of the solution test suite.</summary>
public sealed class GatewaySecretPromptScriptTests
{
    /// <summary>Verifies the prompt manifest, release ordering, cancellation, reprompt, and safe diagnostics.</summary>
    [Fact]
    public async Task Gateway_secret_prompt_checks_pass()
    {
        var repositoryRoot = FindRepositoryRoot();
        var scriptPath = Path.Combine(repositoryRoot, "scripts", "test-gateway-secret-prompts.ps1");
        Assert.True(File.Exists(scriptPath), $"Expected the prompt checks at '{scriptPath}'.");

        var startInfo = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);

        using var process = Process.Start(startInfo);
        Assert.NotNull(process);

        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await standardOutput;
        var error = await standardError;

        Assert.True(
            process.ExitCode == 0,
            $"Gateway BWS prompt checks failed with exit code {process.ExitCode}.{Environment.NewLine}{output}{Environment.NewLine}{error}"
        );
        Assert.Contains("Gateway secret prompt checks passed.", output);
    }

    private static string FindRepositoryRoot()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            if (File.Exists(Path.Combine(directory.FullName, "GuardianEye.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            $"Could not find GuardianEye.slnx above '{AppContext.BaseDirectory}'."
        );
    }
}
