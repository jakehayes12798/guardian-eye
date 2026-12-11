using System.Diagnostics;

namespace GuardianEye.Tests;

/// <summary>Runs the household-member onboarding script checks as part of the solution test suite.</summary>
public sealed class HouseholdMemberOnboardingScriptTests
{
    /// <summary>Verifies index selection, subject reuse, issuer validation, and Auth0 secret preservation.</summary>
    [Fact]
    public async Task Household_member_onboarding_script_checks_pass()
    {
        var repositoryRoot = FindRepositoryRoot();
        var scriptPath = Path.Combine(repositoryRoot, "scripts", "test-add-household-member.ps1");
        Assert.True(File.Exists(scriptPath), $"Expected onboarding checks at '{scriptPath}'.");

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
            $"Household onboarding checks failed with exit code {process.ExitCode}.{Environment.NewLine}{output}{Environment.NewLine}{error}"
        );
        Assert.Contains("Household member onboarding checks passed.", output);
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
