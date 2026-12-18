namespace GuardianEye.Tests;

/// <summary>Verifies least-privilege database grants in the Gateway service installer.</summary>
public sealed class GatewayRolePermissionTests
{
    /// <summary>Confirms the service role receives the record-level delete grants needed for credit-report cleanup.</summary>
    [Fact]
    public void Installer_grants_delete_on_credit_reports_after_restricting_table_privileges()
    {
        var repositoryRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")
        );
        var installerPath = Path.Combine(repositoryRoot, "scripts", "install-gateway-service.ps1");
        var installer = File.ReadAllText(installerPath);
        const string grant = "GRANT DELETE ON finance.credit_report TO __ROLE__;";

        var revokeIndex = installer.IndexOf(
            "REVOKE ALL ON %I.%I FROM __ROLE__",
            StringComparison.Ordinal
        );
        var grantIndex = installer.IndexOf(grant, StringComparison.Ordinal);

        Assert.True(revokeIndex >= 0, "The installer must revoke broad privileges before grants.");
        Assert.True(
            grantIndex > revokeIndex,
            "The report delete grant must follow the role revocation loop."
        );
        Assert.True(
            installer.IndexOf(
                "GRANT DELETE ON finance.liability TO __ROLE__;",
                StringComparison.Ordinal
            ) > revokeIndex,
            "The liability delete grant must follow the role revocation loop."
        );
        Assert.DoesNotContain(
            "GRANT DELETE ON finance TO __ROLE__",
            installer,
            StringComparison.Ordinal
        );
    }

    /// <summary>Confirms the service role can delete a call recording row but can only add to the append-only recording audit.</summary>
    [Fact]
    public void Installer_lets_the_service_delete_recordings_but_only_append_to_their_audit()
    {
        var repositoryRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")
        );
        var installer = File.ReadAllText(
            Path.Combine(repositoryRoot, "scripts", "install-gateway-service.ps1")
        );
        const string grant = "GRANT DELETE ON core.call_recording TO __ROLE__;";

        var revokeIndex = installer.IndexOf(
            "REVOKE ALL ON %I.%I FROM __ROLE__",
            StringComparison.Ordinal
        );
        var grantIndex = installer.IndexOf(grant, StringComparison.Ordinal);

        Assert.True(grantIndex > revokeIndex && revokeIndex >= 0);
        Assert.Contains("'call_recording_audit') THEN", installer, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "GRANT DELETE ON core TO __ROLE__",
            installer,
            StringComparison.Ordinal
        );
    }

    /// <summary>Confirms the installer gives the service and the interactive account modify access to the recordings folder.</summary>
    [Fact]
    public void Installer_grants_both_accounts_modify_access_to_the_recordings_folder()
    {
        var repositoryRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")
        );
        var installer = File.ReadAllText(
            Path.Combine(repositoryRoot, "scripts", "install-gateway-service.ps1")
        );

        Assert.Contains("Join-Path $docRoot 'recordings'", installer, StringComparison.Ordinal);
        Assert.Matches(
            @"Set-GuardianEyePrivateFolderAcl -Path \$recordings -InteractiveAccount \$InteractiveAcct -InteractiveAccess M -ServiceAccount \$ServiceAcct -ServiceAccess M",
            installer
        );
    }
}
