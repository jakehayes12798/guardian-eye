using GuardianEye.Core.Configuration;
using GuardianEye.Gateway;
using GuardianEye.Lens.Finance;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Pets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

    [Fact]
    public async Task MalformedConnectionDoesNotExposeValueOrAbortIndependentChecks()
    {
        const string invalid = "UnsupportedKeyword=synthetic-sensitive-value";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [DatabaseConnection.ConnectionStringKey] = invalid,
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddPetsLens(invalid, Path.GetTempPath());
        services.AddHealthLens(invalid, Path.GetTempPath());
        services.AddFinanceLens(invalid, configuration);
        await using var provider = services.BuildServiceProvider();
        var verification = new SetupVerification(
            configuration,
            new GatewayOptions(),
            [new("gateway", "v0.0.0-test")],
            provider
        );
        var checks = await verification.CheckAsync();
        Assert.Contains(checks, c => c.Check == "gateway build" && c.Passed);
        var migrations = checks.Where(c => c.Check.EndsWith("migrations")).ToArray();
        Assert.Equal(4, migrations.Length);
        Assert.All(
            migrations,
            c =>
            {
                Assert.False(c.Passed);
                Assert.Contains("unsupported setting or malformed value", c.Message);
            }
        );
        Assert.DoesNotContain("synthetic-sensitive-value", SetupVerification.FormatReport(checks));
    }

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

    [DbFact]
    public async Task GuardianManagedChildWithoutLoginDoesNotFailConfiguredLoginCheck()
    {
        using var fixture = new DbFixture();
        var guardian = fixture.NewPerson();
        await using (var db = fixture.Core())
        {
            var child = new GuardianEye.Data.DataSubject
            {
                HouseholdId = fixture.HouseholdId,
                Kind = GuardianEye.Data.DataSubjectKind.Person,
                DisplayName = $"Synthetic dependent {Guid.NewGuid():N}",
            };
            db.DataSubjects.Add(child);
            db.Set<GuardianEye.Data.Guardianship>()
                .Add(
                    new()
                    {
                        HouseholdId = fixture.HouseholdId,
                        GuardianId = guardian.Id,
                        ChildId = child.Id,
                        StartsOn = DateOnly.FromDateTime(DateTime.UtcNow),
                    }
                );
            await db.SaveChangesAsync();
        }
        var options = new GatewayOptions
        {
            Users = [new GatewayUser { Subject = guardian.Login, Access = "write" }],
        };
        var report = await new SetupVerification(
            new ConfigurationBuilder().Build(),
            options,
            [],
            fixture.Services!
        ).VerifyAsync();
        using var json = System.Text.Json.JsonDocument.Parse(report);
        var links = Assert.Single(
            json.RootElement.EnumerateArray(),
            check => check.GetProperty("check").GetString() == "Person login links"
        );
        Assert.True(links.GetProperty("passed").GetBoolean());
        Assert.DoesNotContain(guardian.Login, report);
    }
}
