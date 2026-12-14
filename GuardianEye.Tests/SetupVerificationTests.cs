using GuardianEye.Core.Configuration;
using GuardianEye.Gateway;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Tests;

public class SetupVerificationTests
{
    [Fact]
    public void MissingDatabaseSettingNamesNextStepAndConfiguredReportRedactsValue()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var missing = SetupVerification.CheckDatabaseSetting(config);
        Assert.False(missing.Passed);
        Assert.Contains(DatabaseConnection.SecretIdKey, missing.Message);
        Assert.Contains("quickstart", missing.Message);
        config[DatabaseConnection.SecretIdKey] = "synthetic-reference";
        var present = SetupVerification.CheckDatabaseSetting(config);
        Assert.True(present.Passed);
        Assert.DoesNotContain("synthetic-reference", present.Message);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("read", false)]
    [InlineData("write", true)]
    public void ToolRequiresWriteLevelGatewayAccess(string? access, bool expected) =>
        Assert.Equal(expected, GatewayPolicy.Allows(access, "verify_guardianeye_setup"));

    [DbFact]
    public async Task UnlinkedGatewayLoginIsReportedWithoutReturningIdentity()
    {
        using var fixture = new DbFixture();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [DatabaseConnection.ConnectionStringKey] = "synthetic-placeholder",
                    ["GuardianEye:Documents:Root"] = fixture.DocumentRoot,
                }
            )
            .Build();
        var options = new GatewayOptions
        {
            Users = [new GatewayUser { Subject = "synthetic-unlinked-identity", Access = "write" }],
        };
        var report = await new SetupVerification(
            config,
            options,
            [new ComponentVersion("gateway", "v0.0.0-test")],
            fixture.Services!
        ).VerifyAsync();
        Assert.Contains("missing a login link", report);
        Assert.Contains("All migrations for this build are applied", report);
        Assert.DoesNotContain("synthetic-unlinked-identity", report);
        Assert.DoesNotContain("synthetic-placeholder", report);
    }
}
