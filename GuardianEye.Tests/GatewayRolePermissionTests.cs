namespace GuardianEye.Tests;

/// <summary>Verifies least-privilege database grants in the Gateway service installer.</summary>
public sealed class GatewayRolePermissionTests
{
    /// <summary>Confirms the service role receives only the report-table delete grant it needs.</summary>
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
        Assert.DoesNotContain(
            "GRANT DELETE ON finance TO __ROLE__",
            installer,
            StringComparison.Ordinal
        );
    }
}
