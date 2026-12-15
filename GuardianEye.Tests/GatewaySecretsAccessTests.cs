using GuardianEye.Core.Configuration;
using GuardianEye.Gateway;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Tests;

/// <summary>The gateway's secrets-access verification passes only when its token is narrow, and never reports a value.</summary>
public sealed class GatewaySecretsAccessTests
{
    private const string GatewayProject = "synthetic-gateway-project";
    private const string OtherProject = "synthetic-other-project";
    private const string GatewayToken = "synthetic-gateway-token";
    private const string HostToken = "synthetic-host-token";

    /// <summary>A scripted stand-in for one machine account: it can read only the secrets in the projects it is allowed to see.</summary>
    private sealed class FakeProbe(
        Dictionary<string, string> secretProjects,
        params string[] visibleProjects
    ) : ISecretsProbe
    {
        public List<string> Created { get; } = [];
        public List<string> Deleted { get; } = [];
        public HashSet<string> WritableProjects { get; } = new(visibleProjects);
        public bool Broken { get; set; }
        public bool DeleteFails { get; set; }

        public Task<SecretCallResult> ReadSecretAsync(string secretId, CancellationToken ct) =>
            Task.FromResult(
                Broken ? new SecretCallResult(false, Detail: "synthetic: token rejected.")
                : secretProjects.TryGetValue(secretId, out var project)
                && visibleProjects.Contains(project)
                    ? new SecretCallResult(true, ProjectId: project)
                : new SecretCallResult(false, Detail: "synthetic: access denied.")
            );

        public Task<ProjectListResult> ListProjectsAsync(CancellationToken ct) =>
            Task.FromResult(
                Broken
                    ? new ProjectListResult(false, [], "synthetic: token rejected.")
                    : new ProjectListResult(true, visibleProjects)
            );

        public Task<SecretCallResult> CreateSecretAsync(
            string name,
            string value,
            string projectId,
            CancellationToken ct
        )
        {
            if (!WritableProjects.Contains(projectId))
                return Task.FromResult(
                    new SecretCallResult(false, Detail: "synthetic: write denied.")
                );
            Created.Add(name);
            return Task.FromResult(
                new SecretCallResult(
                    true,
                    ProjectId: projectId,
                    SecretId: "created-" + Created.Count
                )
            );
        }

        public Task<SecretCallResult> DeleteSecretAsync(string secretId, CancellationToken ct)
        {
            if (DeleteFails)
                return Task.FromResult(
                    new SecretCallResult(false, Detail: "synthetic: delete denied.")
                );
            Deleted.Add(secretId);
            return Task.FromResult(new SecretCallResult(true));
        }
    }

    private static Dictionary<string, string?> BaseSettings() =>
        new()
        {
            [BwsAccessToken.SharedConfigKey] = GatewayToken,
            ["GuardianEye:Plaid:TokenProjectId"] = GatewayProject,
            ["GuardianEye:HealthSystems:TokenProjectId"] = GatewayProject,
            ["GuardianEye:Documents:EncryptionKeySecretId"] = "doc-key",
            ["GuardianEye:Plaid:ClientSecretSecretId"] = "plaid-secret",
            ["GuardianEye:HealthSystems:Systems:example-clinic:ClientSecretId"] = "clinic-secret",
            [DatabaseConnection.SecretIdKey] = "database-secret",
        };

    private static IConfiguration Config(Action<Dictionary<string, string?>>? change = null)
    {
        var settings = BaseSettings();
        change?.Invoke(settings);
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private static Dictionary<string, string> Secrets() =>
        new()
        {
            ["doc-key"] = GatewayProject,
            ["plaid-secret"] = GatewayProject,
            ["clinic-secret"] = GatewayProject,
            ["connection-token"] = GatewayProject,
            ["database-secret"] = OtherProject,
        };

    private static FakeProbe NarrowGateway(Dictionary<string, string>? secrets = null) =>
        new(secrets ?? Secrets(), GatewayProject);

    private static FakeProbe BroadHost(Dictionary<string, string>? secrets = null) =>
        new(secrets ?? Secrets(), GatewayProject, OtherProject);

    private static Task<IReadOnlyList<SetupCheck>> RunAsync(
        IConfiguration config,
        ISecretsProbe gateway,
        ISecretsProbe? host,
        GatewaySecretsAccessOptions? options = null,
        string? hostToken = HostToken
    ) =>
        new GatewaySecretsAccessVerification(config, gateway, host, hostToken).CheckAsync(
            options ?? new(null, null, [], false)
        );

    private static SetupCheck Check(IReadOnlyList<SetupCheck> checks, string name) =>
        Assert.Single(checks, c => c.Check == name);

    /// <summary>A narrow token that reads every needed secret and is refused the database secret passes every check.</summary>
    [Fact]
    public async Task A_narrow_token_passes_every_check()
    {
        var checks = await RunAsync(
            Config(),
            NarrowGateway(),
            BroadHost(),
            new(null, null, ["connection-token"], false)
        );

        Assert.All(checks, c => Assert.True(c.Passed, $"{c.Check}: {c.Message}"));
        Assert.Contains(checks, c => c.Check == "Secret: Document encryption key");
        Assert.Contains(checks, c =>
            c.Check == "Secret: Health portal client secret (example-clinic)"
        );
        Assert.Contains(checks, c => c.Check == "Secret: Extra secret 1");
        Assert.True(Check(checks, "Secret outside the gateway project is blocked").Passed);
    }

    /// <summary>The report names checks and settings, never the token or any secret id.</summary>
    [Fact]
    public async Task The_report_never_contains_the_token_or_a_secret_id()
    {
        var checks = await RunAsync(
            Config(),
            NarrowGateway(),
            BroadHost(),
            new(null, null, ["connection-token"], false)
        );

        var report = SetupVerification.FormatReport(checks);

        foreach (
            var forbidden in new[]
            {
                GatewayToken,
                HostToken,
                "doc-key",
                "plaid-secret",
                "clinic-secret",
                "database-secret",
                "connection-token",
            }
        )
            Assert.DoesNotContain(forbidden, report);
    }

    /// <summary>The database connection secret is not on the list of secrets the gateway reads: the installed service connects with its own role.</summary>
    [Fact]
    public void The_database_secret_is_not_a_gateway_secret()
    {
        var references = GatewaySecretsAccessVerification.References(Config());

        Assert.DoesNotContain(references, r => r.SecretId == "database-secret");
        Assert.Equal(
            [
                "Document encryption key",
                "Plaid client secret",
                "Health portal client secret (example-clinic)",
            ],
            references.Select(r => r.Label)
        );
    }

    /// <summary>Every client id and client secret reference, default and per system, is checked.</summary>
    [Fact]
    public void Every_client_credential_reference_is_listed()
    {
        var config = Config(s =>
        {
            s["GuardianEye:Plaid:ClientIdSecretId"] = "plaid-client-id";
            s["GuardianEye:HealthSystems:ClientIdSecretId"] = "default-client-id";
            s["GuardianEye:HealthSystems:ClientSecretId"] = "default-client-secret";
            s["GuardianEye:HealthSystems:Systems:example-clinic:ClientIdSecretId"] =
                "clinic-client-id";
            s["GuardianEye:HealthSystems:Systems:second-clinic:ClientSecretId"] = "second-secret";
        });

        var ids = GatewaySecretsAccessVerification
            .References(config)
            .Select(r => r.SecretId)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "doc-key",
                "plaid-client-id",
                "plaid-secret",
                "default-client-id",
                "default-client-secret",
                "clinic-client-id",
                "clinic-secret",
                "second-secret",
            }.Order(),
            ids.Order()
        );
    }

    /// <summary>With no token in the settings the check fails at once and says how to supply one.</summary>
    [Fact]
    public async Task A_missing_gateway_token_fails_with_the_next_step()
    {
        var config = Config(s => s.Remove(BwsAccessToken.SharedConfigKey));

        var checks = await RunAsync(config, NarrowGateway(), BroadHost());

        var token = Assert.Single(checks);
        Assert.False(token.Passed);
        Assert.Contains("-GatewayBwsAccessToken", token.Message);
        Assert.Contains(BwsAccessToken.SharedConfigKey, token.Message);
    }

    /// <summary>The host's broad token copied into the gateway's settings is the exact mistake this issue removes.</summary>
    [Fact]
    public async Task The_host_token_in_the_gateway_settings_fails()
    {
        var config = Config(s => s[BwsAccessToken.SharedConfigKey] = HostToken);

        var checks = await RunAsync(config, NarrowGateway(), BroadHost());

        var token = Check(checks, "Gateway token");
        Assert.False(token.Passed);
        Assert.Contains("broad token", token.Message);
        Assert.DoesNotContain(HostToken, token.Message);
    }

    /// <summary>Without BWS_ACCESS_TOKEN in the session the token cannot be compared; the check says so rather than claiming it differs.</summary>
    [Fact]
    public async Task An_unset_host_token_is_reported_as_not_compared()
    {
        var checks = await RunAsync(Config(), NarrowGateway(), null, hostToken: null);

        var token = Check(checks, "Gateway token");
        Assert.True(token.Passed);
        Assert.Contains("could not be compared", token.Message);
    }

    /// <summary>The secrets the gateway creates must all go to one project.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData(GatewayProject, OtherProject)]
    public async Task Missing_or_split_token_projects_fail(string? plaid, string? health)
    {
        var config = Config(s =>
        {
            s["GuardianEye:Plaid:TokenProjectId"] = plaid;
            s["GuardianEye:HealthSystems:TokenProjectId"] = health;
        });

        var checks = await RunAsync(config, NarrowGateway(), BroadHost());

        var project = Check(checks, "Gateway project");
        Assert.False(project.Passed);
        Assert.Contains("TokenProjectId", project.Message);
    }

    /// <summary>A gateway token that can list other projects is too broad even if every read works.</summary>
    [Fact]
    public async Task A_token_that_sees_other_projects_fails()
    {
        var gateway = new FakeProbe(Secrets(), GatewayProject, OtherProject);

        var checks = await RunAsync(Config(), gateway, BroadHost());

        var visible = Check(checks, "Projects visible to the gateway token");
        Assert.False(visible.Passed);
        Assert.Contains("remove the gateway machine account's access", visible.Message);
    }

    /// <summary>A token that cannot see the gateway project cannot do the gateway's work.</summary>
    [Fact]
    public async Task A_token_that_cannot_see_the_gateway_project_fails()
    {
        var gateway = new FakeProbe(Secrets(), OtherProject);

        var checks = await RunAsync(Config(), gateway, BroadHost());

        Assert.Contains(
            "cannot see the gateway project",
            Check(checks, "Projects visible to the gateway token").Message
        );
    }

    /// <summary>A secret the gateway needs that was never moved is reported with its setting name and the next step.</summary>
    [Fact]
    public async Task A_needed_secret_that_was_not_moved_names_its_setting()
    {
        var secrets = Secrets();
        secrets["plaid-secret"] = OtherProject;

        var checks = await RunAsync(Config(), NarrowGateway(secrets), BroadHost(secrets));

        var plaid = Check(checks, "Secret: Plaid client secret");
        Assert.False(plaid.Passed);
        Assert.Contains("GuardianEye:Plaid:ClientSecretSecretId", plaid.Message);
        Assert.Contains("Move the secret into the gateway project", plaid.Message);
        Assert.Contains("synthetic: access denied.", plaid.Message);
    }

    /// <summary>A needed secret that the gateway token can read but that sits in another project means the token is wider than needed.</summary>
    [Fact]
    public async Task A_readable_secret_in_another_project_fails()
    {
        var secrets = Secrets();
        secrets["doc-key"] = OtherProject;
        var gateway = new FakeProbe(secrets, GatewayProject, OtherProject);

        var checks = await RunAsync(Config(), gateway, BroadHost(secrets));

        var key = Check(checks, "Secret: Document encryption key");
        Assert.False(key.Passed);
        Assert.Contains("outside the gateway project", key.Message);
    }

    /// <summary>The headline acceptance criterion: if the gateway token can read the database secret, the check fails loudly.</summary>
    [Fact]
    public async Task A_gateway_token_that_reads_an_outside_secret_fails()
    {
        var gateway = new FakeProbe(Secrets(), GatewayProject, OtherProject);

        var checks = await RunAsync(Config(), gateway, BroadHost());

        var outside = Check(checks, "Secret outside the gateway project is blocked");
        Assert.False(outside.Passed);
        Assert.Contains("CAN read", outside.Message);
    }

    /// <summary>A refusal proves nothing when the token or bws is broken, so it is not reported as a pass.</summary>
    [Fact]
    public async Task A_refusal_from_a_broken_token_is_not_proof()
    {
        var gateway = NarrowGateway();
        gateway.Broken = true;

        var checks = await RunAsync(Config(), gateway, BroadHost());

        var outside = Check(checks, "Secret outside the gateway project is blocked");
        Assert.False(outside.Passed);
        Assert.Contains("may only mean the token or bws is broken", outside.Message);
    }

    /// <summary>A typo in the outside id would also be refused, so the host token must be able to read it first.</summary>
    [Fact]
    public async Task An_outside_secret_the_host_cannot_read_is_not_proof()
    {
        var checks = await RunAsync(
            Config(),
            NarrowGateway(),
            BroadHost(),
            new("no-such-secret", null, [], false)
        );

        var outside = Check(checks, "Secret outside the gateway project is blocked");
        Assert.False(outside.Passed);
        Assert.Contains("host token either", outside.Message);
    }

    /// <summary>Choosing a secret from the gateway project as the "outside" one would make the test meaningless.</summary>
    [Fact]
    public async Task An_outside_secret_inside_the_gateway_project_is_rejected()
    {
        var checks = await RunAsync(
            Config(),
            NarrowGateway(),
            BroadHost(),
            new("doc-key", null, [], false)
        );

        var outside = Check(checks, "Secret outside the gateway project is blocked");
        Assert.False(outside.Passed);
        Assert.Contains("inside the gateway project", outside.Message);
    }

    /// <summary>With no outside secret available the check fails and says how to provide one.</summary>
    [Fact]
    public async Task No_outside_secret_fails_with_the_next_step()
    {
        var config = Config(s => s.Remove(DatabaseConnection.SecretIdKey));

        var checks = await RunAsync(config, NarrowGateway(), BroadHost());

        var outside = Check(checks, "Secret outside the gateway project is blocked");
        Assert.False(outside.Passed);
        Assert.Contains("--outside-secret-id", outside.Message);
    }

    /// <summary>Without the host token the outside refusal still counts, with a note that the secret's existence was not confirmed.</summary>
    [Fact]
    public async Task Without_a_host_token_the_outside_refusal_passes_with_a_caveat()
    {
        var checks = await RunAsync(Config(), NarrowGateway(), null, hostToken: null);

        var outside = Check(checks, "Secret outside the gateway project is blocked");
        Assert.True(outside.Passed);
        Assert.Contains("could not confirm the outside secret exists", outside.Message);
    }

    /// <summary>The write check creates one throwaway secret in the gateway project and deletes it again.</summary>
    [Fact]
    public async Task The_write_check_creates_and_deletes_a_throwaway_secret()
    {
        var gateway = NarrowGateway();

        var checks = await RunAsync(
            Config(),
            gateway,
            BroadHost(),
            new(null, OtherProject, [], true)
        );

        Assert.True(Check(checks, "Gateway project is writable").Passed);
        Assert.True(Check(checks, "Write outside the gateway project is blocked").Passed);
        var name = Assert.Single(gateway.Created);
        Assert.StartsWith("guardianeye-verify-", name);
        Assert.Equal(["created-1"], gateway.Deleted);
    }

    /// <summary>A throwaway secret that cannot be deleted is reported so the operator removes it by hand.</summary>
    [Fact]
    public async Task A_throwaway_secret_that_cannot_be_deleted_is_reported()
    {
        var gateway = NarrowGateway();
        gateway.DeleteFails = true;

        var checks = await RunAsync(
            Config(),
            gateway,
            BroadHost(),
            new(null, OtherProject, [], true)
        );

        var write = Check(checks, "Gateway project is writable");
        Assert.False(write.Passed);
        Assert.Contains("guardianeye-verify-", write.Message);
        Assert.Contains("by hand", write.Message);
    }

    /// <summary>A gateway token that can write to another project fails, and the throwaway secret it made there is cleaned up.</summary>
    [Fact]
    public async Task A_gateway_token_that_writes_outside_its_project_fails_and_cleans_up()
    {
        var gateway = NarrowGateway();
        gateway.WritableProjects.Add(OtherProject);

        var checks = await RunAsync(
            Config(),
            gateway,
            BroadHost(),
            new(null, OtherProject, [], true)
        );

        var outside = Check(checks, "Write outside the gateway project is blocked");
        Assert.False(outside.Passed);
        Assert.Contains("CAN write", outside.Message);
        Assert.Contains("deleted again", outside.Message);
        Assert.Equal(2, gateway.Created.Count);
        Assert.Equal(2, gateway.Deleted.Count);
    }

    /// <summary>The write checks do not run unless asked for, because they create a secret.</summary>
    [Fact]
    public async Task Write_checks_do_not_run_by_default()
    {
        var gateway = NarrowGateway();

        var checks = await RunAsync(Config(), gateway, BroadHost());

        Assert.Empty(gateway.Created);
        Assert.DoesNotContain(checks, c => c.Check.StartsWith("Write outside"));
    }

    /// <summary>The write check needs an outside project to test, and says so.</summary>
    [Fact]
    public async Task The_outside_write_check_needs_an_outside_project()
    {
        var checks = await RunAsync(
            Config(),
            NarrowGateway(),
            BroadHost(),
            new(null, null, [], true)
        );

        var outside = Check(checks, "Write outside the gateway project is blocked");
        Assert.False(outside.Passed);
        Assert.Contains("--outside-project-id", outside.Message);
    }

    /// <summary>The command line is read after the flag, and each option takes one value.</summary>
    [Fact]
    public void Options_are_parsed_from_the_command_line()
    {
        var options = GatewaySecretsAccessOptions.Parse([
            "--verify-secrets-access",
            "--outside-secret-id",
            "a",
            "--outside-project-id",
            "b",
            "--check-secret-id",
            "c",
            "--check-secret-id",
            "d",
            "--check-write",
        ]);

        Assert.Equal("a", options.OutsideSecretId);
        Assert.Equal("b", options.OutsideProjectId);
        Assert.Equal(["c", "d"], options.ExtraSecretIds);
        Assert.True(options.CheckWrite);
    }

    /// <summary>A flag with no value or an unknown flag is rejected with a message that names it and the next step.</summary>
    [Theory]
    [InlineData("--outside-secret-id", "needs a value")]
    [InlineData("--outside-secret-id --check-write", "needs a value")]
    [InlineData("--check-writes", "Unrecognised option '--check-writes'")]
    public void Bad_options_are_rejected_with_the_cause(string tail, string expected)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            GatewaySecretsAccessOptions.Parse(["--verify-secrets-access", .. tail.Split(' ')])
        );

        Assert.Contains(expected, error.Message);
    }
}
