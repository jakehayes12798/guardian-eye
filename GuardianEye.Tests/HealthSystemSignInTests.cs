using System.Net;
using System.Text;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Tests;

/// <summary>Connecting an Epic record from chat: the pending sign-in store, who may start one, and finishing it from the callback. Epic and Secrets Manager are stubbed; fixtures are synthetic.</summary>
public class HealthSignInStoreTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static PendingHealthSignIn Add(
        HealthSignInStore s,
        Guid? subject = null,
        Guid? provider = null
    ) =>
        s.Add(
            "v",
            Guid.NewGuid(),
            "login",
            subject ?? Guid.NewGuid(),
            provider ?? Guid.NewGuid(),
            "https://fhir.example.org/R4",
            null
        );

    [Fact]
    public void Connectable_systems_show_provider_slugs_and_names_and_never_a_secret_id()
    {
        var options = new HealthSystemOptions
        {
            Systems = new()
            {
                ["example-health"] = new HealthSystemDefinition
                {
                    FhirBase = " https://fhir.example.org/api/FHIR/R4/ ",
                    Name = " Example Health ",
                    ClientSecretId = "never-listed",
                },
                ["other-health"] = new HealthSystemDefinition
                {
                    FhirBase = "https://other.example.net/R4",
                    Name = "Other Health",
                },
            },
        };

        var systems = options.ConnectableSystems();

        Assert.Equal(
            ("example-health", "Example Health", "https://fhir.example.org/api/FHIR/R4/"),
            systems[0]
        );
        Assert.Equal(("other-health", "Other Health", "https://other.example.net/R4"), systems[1]);
    }

    [Fact]
    public void A_state_works_once()
    {
        var store = new HealthSignInStore();
        var p = Add(store);

        Assert.Equal(StateLookup.Pending, store.Peek(p.State));
        Assert.Equal(p, store.Take(p.State));
        Assert.Null(store.Take(p.State));
        Assert.Equal(StateLookup.Expired, store.Peek(p.State)); // spent, not unknown: the person is told the link was used
    }

    [Fact]
    public void A_state_expires_after_ten_minutes()
    {
        var clock = new Clock();
        var store = new HealthSignInStore(clock);
        var p = Add(store);

        clock.Now += TimeSpan.FromMinutes(9);
        Assert.Equal(StateLookup.Pending, store.Peek(p.State));
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.Equal(StateLookup.Expired, store.Peek(p.State));
        Assert.Null(store.Take(p.State));
    }

    [Fact]
    public void A_wrong_or_missing_state_is_unknown_and_leaves_pending_sign_ins_alone()
    {
        var store = new HealthSignInStore();
        var p = Add(store);

        Assert.Equal(StateLookup.Unknown, store.Peek("nope"));
        Assert.Equal(StateLookup.Unknown, store.Peek(null));
        Assert.Equal(StateLookup.Unknown, store.Peek(""));
        Assert.Null(store.Take("nope"));
        Assert.Null(store.Take(null));
        Assert.Equal(StateLookup.Pending, store.Peek(p.State));
    }

    [Fact]
    public void Starting_again_for_the_same_person_and_provider_cancels_the_earlier_link()
    {
        var store = new HealthSignInStore();
        var (person, provider) = (Guid.NewGuid(), Guid.NewGuid());
        var first = Add(store, person, provider);
        var second = Add(store, person, provider);
        var other = Add(store, Guid.NewGuid(), provider);

        Assert.Null(store.Take(first.State));
        Assert.NotNull(store.Take(second.State));
        Assert.NotNull(store.Take(other.State));
    }

    [Fact]
    public void Too_many_waiting_sign_ins_are_refused_until_some_expire()
    {
        var clock = new Clock();
        var store = new HealthSignInStore(clock, capacity: 2);
        Add(store);
        Add(store);
        Assert.Throws<InvalidOperationException>(() => Add(store));

        clock.Now += TimeSpan.FromMinutes(11);
        Assert.NotNull(Add(store));
    }

    [Fact]
    public void States_are_unique_and_long()
    {
        var store = new HealthSignInStore(capacity: 200);
        var states = Enumerable.Range(0, 100).Select(_ => Add(store).State).ToList();
        Assert.Equal(100, states.Distinct().Count());
        Assert.All(states, s => Assert.True(s.Length >= 32));
    }
}

[Collection("db")]
public class HealthSystemSignInTests(DbFixture fx)
{
    private const string Base = "https://fhir.example.org/api/FHIR/R4";
    private const string Redirect = "https://host.example/health-systems/callback";

    private sealed class MemoryStore : IRefreshTokenStore
    {
        public Dictionary<string, string> Values { get; } = [];

        public Task<string> CreateAsync(string name, string value, CancellationToken ct)
        {
            var id = Guid.NewGuid().ToString();
            Values[id] = value;
            return Task.FromResult(id);
        }

        public Task<string> ReadAsync(string secretId, CancellationToken ct) =>
            Task.FromResult(Values[secretId]);

        public Task WriteAsync(string secretId, string value, CancellationToken ct)
        {
            Values[secretId] = value;
            return Task.CompletedTask;
        }
    }

    /// <summary>A stand-in Epic: discovery, a token endpoint driven by <paramref name="token"/>, and empty record searches.</summary>
    private sealed class Epic(Func<Dictionary<string, string>, HttpResponseMessage> token)
        : HttpMessageHandler
    {
        public List<Dictionary<string, string>> TokenRequests { get; } = [];

        /// <summary>Counts SMART discovery requests so failure tests can verify discovery was not attempted.</summary>
        public int DiscoveryRequests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/.well-known/smart-configuration"))
            {
                DiscoveryRequests++;
                return Json(
                    "{\"authorization_endpoint\":\""
                        + Base
                        + "/auth\",\"token_endpoint\":\"https://fhir.example.org/oauth2/token\"}"
                );
            }
            if (path.EndsWith("/oauth2/token"))
            {
                var form = (await request.Content!.ReadAsStringAsync(ct))
                    .Split('&')
                    .Select(p => p.Split('=', 2))
                    .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                TokenRequests.Add(form);
                return token(form);
            }
            return Json(
                path.EndsWith("/MedicationRequest")
                    ? "{\"resourceType\":\"Bundle\",\"entry\":[{\"resource\":{\"resourceType\":\"MedicationRequest\",\"id\":\"m-"
                        + Guid.NewGuid().ToString("N")
                        + "\",\"status\":\"active\",\"intent\":\"order\",\"medicationCodeableConcept\":{\"text\":\"Amlodipine 5 MG\"},\"authoredOn\":\"2024-01-01\"}}]}"
                    : "{\"resourceType\":\"Bundle\",\"entry\":[]}"
            );
        }
    }

    private static HttpResponseMessage Json(
        string body,
        HttpStatusCode status = HttpStatusCode.OK
    ) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Granted() =>
        Json(
            "{\"access_token\":\"a-"
                + Guid.NewGuid().ToString("N")
                + "\",\"patient\":\"pat1\",\"refresh_token\":\"rt-secret-value\"}"
        );

    private sealed record Setup(
        HealthSystemSignIn Web,
        HealthSignInStore Store,
        MemoryStore Tokens,
        Epic Server,
        List<string?> SecretReads,
        List<string> SecretPurposes
    );

    private Setup Make(
        Func<Dictionary<string, string>, HttpResponseMessage>? token = null,
        string? systemSecretId = "system-secret-id",
        string? systemClientId = null,
        string? systemClientIdSecretId = null,
        string? defaultClientId = "client-1",
        string? defaultClientIdSecretId = null,
        Func<string?, Task<string?>>? secretReader = null,
        bool publicClient = false,
        bool configured = true,
        HealthSyncGate? gate = null
    )
    {
        var options = new HealthSystemOptions
        {
            ClientId = defaultClientId,
            ClientIdSecretId = defaultClientIdSecretId,
            ClientSecretId = "default-secret-id",
            RedirectUri = Redirect,
            TokenProjectId = "proj",
            Systems = configured
                ? new()
                {
                    ["example-health"] = new HealthSystemDefinition
                    {
                        Name = "Example Health",
                        FhirBase = Base,
                        ClientSecretId = systemSecretId,
                        ClientId = systemClientId,
                        ClientIdSecretId = systemClientIdSecretId,
                        PublicClient = publicClient,
                    },
                }
                : new(),
        };
        var tokens = new MemoryStore();
        var server = new Epic(token ?? (_ => Granted()));
        var http = new HttpClient(server);
        var store = new HealthSignInStore();
        var reads = new List<string?>();
        var purposes = new List<string>();
        var connector = new HealthSystemConnector(
            fx.Get<IDbContextFactory<HealthDbContext>>(),
            fx.Get<HealthImporter>(),
            fx.DocumentRoot,
            tokens
        );
        var web = new HealthSystemSignIn(
            options,
            store,
            fx.Get<AccessService>(),
            fx.Get<IDbContextFactory<HealthDbContext>>(),
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            connector,
            http,
            (id, what, _) =>
            {
                reads.Add(id);
                purposes.Add(what);
                return secretReader?.Invoke(id) ?? Task.FromResult<string?>("the-client-secret");
            },
            gate ?? new HealthSyncGate("Global\\GuardianEye.Tests." + Guid.NewGuid().ToString("N"))
        );
        return new Setup(web, store, tokens, server, reads, purposes);
    }

    private async Task<Provider> NewProvider()
    {
        await using var db = fx.Health();
        var p = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = "Epic-" + Guid.NewGuid().ToString("N")[..8],
            DefaultSensitivity = Sensitivity.Standard,
        };
        db.Providers.Add(p);
        await db.SaveChangesAsync();
        return p;
    }

    private static Dictionary<string, string> Query(string url) =>
        url[(url.IndexOf('?') + 1)..]
            .Split('&')
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    private async Task Guardian(Guid parent, Guid child, DateOnly? endsOn = null)
    {
        await using var core = fx.Core();
        core.Guardianships.Add(
            new Guardianship
            {
                HouseholdId = fx.HouseholdId,
                GuardianId = parent,
                ChildId = child,
                StartsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1),
                EndsOn = endsOn,
            }
        );
        await core.SaveChangesAsync();
    }

    // --== Starting ==-- //

    [DbFact]
    public async Task A_person_gets_a_sign_in_link_for_themself_that_holds_no_secret()
    {
        var (me, login, name) = fx.NewPerson();
        var provider = await NewProvider();
        var s = Make();

        using var _ = DbFixture.As(login);
        var started = await s.Web.StartAsync("me", provider.Name, "example-health");

        Assert.Equal(name, started.Person);
        Assert.StartsWith(Base + "/auth?", started.Url);
        var q = Query(started.Url);
        Assert.Equal("client-1", q["client_id"]);
        Assert.Equal(Redirect, q["redirect_uri"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Contains("offline_access", q["scope"]);
        Assert.Equal(Base, q["aud"]);
        Assert.DoesNotContain("the-client-secret", started.Url);
        Assert.False(q.ContainsKey("code_verifier"));
        Assert.Equal(StateLookup.Pending, s.Store.Peek(q["state"]));
        Assert.True(
            started.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(9)
                && started.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(10)
        );
        Assert.Empty(s.SecretReads); // starting reads no secret
    }

    [DbFact]
    public async Task A_guardian_can_start_a_sign_in_for_a_child_and_it_is_logged()
    {
        var (parent, parentLogin, _) = fx.NewPerson("Parent");
        var (child, _, childName) = fx.NewPerson("Child");
        await Guardian(parent, child);
        var provider = await NewProvider();
        var s = Make();

        using var _ = DbFixture.As(parentLogin);
        var started = await s.Web.StartAsync(childName, provider.Name, "example-health");

        Assert.Equal(childName, started.Person);
        await using var core = fx.Core();
        Assert.True(
            await core.AccessLog.AnyAsync(l =>
                l.SubjectId == child
                && l.Tool == "start_health_connection"
                && l.Outcome == "allowed"
                && l.CallerPersonId == parent
            )
        );
    }

    [DbFact]
    public async Task Someone_who_was_only_shared_a_persons_records_cannot_connect_them_even_with_sensitive_access()
    {
        var (owner, _, ownerName) = fx.NewPerson("Owner");
        var (friend, friendLogin, _) = fx.NewPerson("Friend");
        await using (var core = fx.Core())
        {
            core.AccessGrants.Add(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = owner,
                    GranteeId = friend,
                    Domain = "health",
                    IncludesSensitive = true,
                    CreatedBy = owner,
                }
            );
            await core.SaveChangesAsync();
        }
        var provider = await NewProvider();
        var s = Make();

        using var _ = DbFixture.As(friendLogin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            s.Web.StartAsync(ownerName, provider.Name, "example-health")
        );

        await using var core2 = fx.Core();
        Assert.True(
            await core2.AccessLog.AnyAsync(l =>
                l.SubjectId == owner && l.Tool == "start_health_connection" && l.Outcome == "denied"
            )
        );
    }

    [DbFact]
    public async Task A_stranger_and_a_former_guardian_cannot_start_a_sign_in()
    {
        var (stranger, strangerLogin, _) = fx.NewPerson("Stranger");
        var (other, _, otherName) = fx.NewPerson("Other");
        var (parent, parentLogin, _) = fx.NewPerson("Parent");
        var (child, _, childName) = fx.NewPerson("Child");
        await Guardian(parent, child, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1)); // ended yesterday
        var provider = await NewProvider();
        var s = Make();

        using (DbFixture.As(strangerLogin))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                s.Web.StartAsync(otherName, provider.Name, "example-health")
            );
        using (DbFixture.As(parentLogin))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                s.Web.StartAsync(childName, provider.Name, "example-health")
            );
    }

    [DbFact]
    public async Task A_login_that_is_not_linked_to_a_person_cannot_start_a_sign_in()
    {
        var provider = await NewProvider();
        var s = Make();
        using var _ = DbFixture.As(
            "https://test.example/|unlinked|" + Guid.NewGuid().ToString("N")
        );
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            s.Web.StartAsync("me", provider.Name, "example-health")
        );
    }

    [DbFact]
    public async Task An_unknown_provider_an_unlisted_health_system_and_the_sandbox_are_refused()
    {
        var (_, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var s = Make();
        using var _ = DbFixture.As(login);

        var unknown = await Assert.ThrowsAsync<ToolException>(() =>
            s.Web.StartAsync("me", "No such provider", "example-health")
        );
        Assert.Contains("No such provider", unknown.Message);
        Assert.Contains("add_health_provider", unknown.Message);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            s.Web.StartAsync("me", provider.Name, "https://elsewhere.example.net/R4")
        ); // the secret would go to that host
        var notSetUp = await Assert.ThrowsAsync<ToolException>(() =>
            Make(configured: false).Web.StartAsync("me", provider.Name, "example-health")
        );
        Assert.Contains("GuardianEye:HealthSystems", notSetUp.Message);
        Assert.Empty(s.Server.TokenRequests);
    }

    [DbFact]
    public async Task The_tool_returns_the_link_and_nothing_secret_and_is_unavailable_when_not_set_up()
    {
        var (_, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var s = Make();
        var tools = new HealthTools(
            fx.Get<IDbContextFactory<HealthDbContext>>(),
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            fx.Get<AccessService>(),
            fx.Get<HealthImporter>(),
            fx.Get<ProviderDirectory>(),
            s.Web
        );
        using var _ = DbFixture.As(login);

        var discovery = await tools.ListConnectableHealthSystems();
        Assert.Contains("\"slug\":\"example-health\"", discovery);
        Assert.DoesNotContain("system-secret-id", discovery);
        var json = await tools.StartHealthConnection(provider.Name, "example-health");
        Assert.Contains("signInLink", json);
        Assert.DoesNotContain("the-client-secret", json);
        Assert.DoesNotContain("verifier", json, StringComparison.OrdinalIgnoreCase);

        var bare = new HealthTools(
            fx.Get<IDbContextFactory<HealthDbContext>>(),
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            fx.Get<AccessService>(),
            fx.Get<HealthImporter>(),
            fx.Get<ProviderDirectory>()
        );
        var notAvailable = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
            bare.StartHealthConnection(provider.Name, "example-health")
        );
        Assert.Contains("GuardianEye:HealthSystems", notAvailable.Message);
    }

    [DbFact]
    public async Task A_near_miss_provider_name_lists_close_matches_instead_of_guessing()
    {
        var (_, login, _) = fx.NewPerson();
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using (var db = fx.Health())
        {
            db.Providers.Add(
                new Provider
                {
                    HouseholdId = fx.HouseholdId,
                    Name = $"Axess Pointe Community Health {tag}",
                    Kind = "Community health center",
                }
            );
            await db.SaveChangesAsync();
        }
        var s = Make();
        using var _ = DbFixture.As(login);

        var error = await Assert.ThrowsAsync<ToolException>(() =>
            s.Web.StartAsync("me", "AxxessPoint Community Health", "example-health")
        );

        Assert.Contains($"Axess Pointe Community Health {tag}", error.Message);
        Assert.Contains("Ask the person which one they mean", error.Message);
        Assert.Empty(s.Server.TokenRequests);
    }

    [DbFact]
    public async Task A_provider_id_and_a_health_system_display_name_are_accepted()
    {
        var (_, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var s = Make();
        using var _ = DbFixture.As(login);

        var started = await s.Web.StartAsync("me", provider.Id.ToString(), "example health");

        Assert.Equal(provider.Name, started.Provider);
        Assert.False(string.IsNullOrWhiteSpace(started.Url));
    }

    [DbFact]
    public async Task An_unlisted_health_system_error_lists_the_systems_that_can_be_connected()
    {
        var (_, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var s = Make();
        using var _ = DbFixture.As(login);

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            s.Web.StartAsync("me", provider.Name, "no-such-system")
        );

        Assert.Contains("'no-such-system'", error.Message);
        Assert.Contains("example-health (Example Health)", error.Message);
        Assert.Contains("list_connectable_health_systems", error.Message);
    }

    // --== Finishing ==-- //

    private async Task<(
        Setup S,
        Guid Person,
        Provider Provider,
        string State,
        string Challenge
    )> Started(
        Func<Dictionary<string, string>, HttpResponseMessage>? token = null,
        string? systemSecretId = "system-secret-id",
        string? systemClientId = null,
        string? systemClientIdSecretId = null,
        string? defaultClientId = "client-1",
        string? defaultClientIdSecretId = null,
        Func<string?, Task<string?>>? secretReader = null,
        bool publicClient = false
    )
    {
        var (me, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var s = Make(
            token,
            systemSecretId,
            publicClient: publicClient,
            systemClientId: systemClientId,
            systemClientIdSecretId: systemClientIdSecretId,
            defaultClientId: defaultClientId,
            defaultClientIdSecretId: defaultClientIdSecretId,
            secretReader: secretReader
        );
        using var _ = DbFixture.As(login);
        var started = await s.Web.StartAsync("me", provider.Name, "example-health");
        var q = Query(started.Url);
        return (s, me, provider, q["state"], q["code_challenge"]);
    }

    [DbFact]
    public async Task A_matching_state_is_exchanged_with_the_verifier_and_secret_and_the_connection_and_record_are_saved()
    {
        var (s, person, provider, state, challenge) = await Started();

        var result = await s.Web.CompleteAsync(state, "the-code", null);

        Assert.Equal(HealthCallbackKind.Connected, result.Kind);
        Assert.DoesNotContain("rt-secret-value", result.Message);
        var sent = Assert.Single(s.Server.TokenRequests);
        Assert.Equal("authorization_code", sent["grant_type"]);
        Assert.Equal("the-code", sent["code"]);
        Assert.Equal(Redirect, sent["redirect_uri"]);
        Assert.Equal("client-1", sent["client_id"]);
        Assert.Equal("the-client-secret", sent["client_secret"]);
        Assert.Equal(challenge, Pkce.Challenge(sent["code_verifier"])); // the verifier that was kept on the server matches the link
        Assert.Equal(["system-secret-id"], s.SecretReads);
        Assert.Equal(["OAuth client secret for fhir.example.org"], s.SecretPurposes);
        await using var db = fx.Health();
        var conn = await db
            .HealthConnections.AsNoTracking()
            .SingleAsync(c => c.SubjectId == person && c.ProviderId == provider.Id);
        Assert.Equal("system-secret-id", conn.ClientSecretId);
        Assert.Equal(Base, conn.FhirBase);
        Assert.Equal("rt-secret-value", s.Tokens.Values[conn.RefreshTokenSecretId]);
        Assert.NotNull(conn.LastSyncedAt);
        Assert.True(
            await db.Resources.AnyAsync(r =>
                r.SubjectId == person && r.ResourceType == "MedicationRequest"
            )
        );
    }

    /// <summary>Public-client sign-in sends no secret and stores the per-system client identity.</summary>
    [DbFact]
    public async Task A_public_client_sends_no_secret_and_persists_its_client_id_and_public_flag()
    {
        var (s, person, provider, state, _) = await Started(
            systemSecretId: "must-not-be-read",
            systemClientId: "synthetic-public-client-id",
            publicClient: true
        );

        var result = await s.Web.CompleteAsync(state, "synthetic-code", null);

        Assert.Equal(HealthCallbackKind.Connected, result.Kind);
        var sent = Assert.Single(s.Server.TokenRequests);
        Assert.Equal("synthetic-public-client-id", sent["client_id"]);
        Assert.DoesNotContain("client_secret", sent.Keys);
        Assert.Empty(s.SecretReads);
        await using var db = fx.Health();
        var conn = await db
            .HealthConnections.AsNoTracking()
            .SingleAsync(c => c.SubjectId == person && c.ProviderId == provider.Id);
        Assert.Null(conn.ClientSecretId);
        Assert.Equal("synthetic-public-client-id", conn.ClientId);
        Assert.True(conn.PublicClient);
    }

    /// <summary>A system-specific BWS client ID overrides direct and default IDs and survives public authorization and persistence.</summary>
    [DbFact]
    public async Task A_system_BWS_client_id_takes_precedence_and_is_persisted_through_public_sign_in()
    {
        var (s, person, provider, state, _) = await Started(
            systemSecretId: "must-not-be-read",
            systemClientId: "synthetic-direct-system-id",
            systemClientIdSecretId: "synthetic-system-client-id-item",
            defaultClientId: "synthetic-direct-default-id",
            defaultClientIdSecretId: "synthetic-default-client-id-item",
            secretReader: id =>
                Task.FromResult<string?>(
                    id == "synthetic-system-client-id-item"
                        ? "synthetic-system-bws-client-id"
                        : null
                ),
            publicClient: true
        );

        Assert.Equal(["synthetic-system-client-id-item"], s.SecretReads);
        Assert.Equal(["OAuth client ID for Example Health"], s.SecretPurposes);
        Assert.Equal(StateLookup.Pending, s.Store.Peek(state));
        var result = await s.Web.CompleteAsync(state, "synthetic-code", null);

        Assert.Equal(HealthCallbackKind.Connected, result.Kind);
        var sent = Assert.Single(s.Server.TokenRequests);
        Assert.Equal("synthetic-system-bws-client-id", sent["client_id"]);
        Assert.DoesNotContain("client_secret", sent.Keys);
        Assert.Equal(["synthetic-system-client-id-item"], s.SecretReads);
        await using var db = fx.Health();
        var conn = await db
            .HealthConnections.AsNoTracking()
            .SingleAsync(c => c.SubjectId == person && c.ProviderId == provider.Id);
        Assert.Equal("synthetic-system-bws-client-id", conn.ClientId);
        Assert.True(conn.PublicClient);
    }

    /// <summary>The default BWS client ID is used when a system has no client ID override.</summary>
    [DbFact]
    public async Task A_default_BWS_client_id_is_used_when_the_system_has_no_client_id_override()
    {
        var (s, _, _, state, _) = await Started(
            systemSecretId: "must-not-be-read",
            defaultClientId: "synthetic-direct-default-id",
            defaultClientIdSecretId: "synthetic-default-client-id-item",
            secretReader: id =>
                Task.FromResult<string?>(
                    id == "synthetic-default-client-id-item"
                        ? "synthetic-default-bws-client-id"
                        : null
                ),
            publicClient: true
        );

        Assert.Equal(StateLookup.Pending, s.Store.Peek(state));
        Assert.Equal(["synthetic-default-client-id-item"], s.SecretReads);
        Assert.Equal(["OAuth client ID for Example Health"], s.SecretPurposes);
        var pending = s.Store.Take(state);
        Assert.NotNull(pending);
        Assert.Equal("synthetic-default-bws-client-id", pending!.ClientId);
    }

    /// <summary>A blank BWS client ID stops sign-in before endpoint discovery or pending-state creation.</summary>
    [DbFact]
    public async Task A_blank_BWS_client_id_prevents_sign_in_creation()
    {
        var (_, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var setup = Make(
            defaultClientId: null,
            defaultClientIdSecretId: "synthetic-blank-client-id-item",
            secretReader: _ => Task.FromResult<string?>("  "),
            publicClient: true
        );
        using var _ = DbFixture.As(login);

        var error = await Assert.ThrowsAsync<ToolException>(() =>
            setup.Web.StartAsync("me", provider.Name, "example-health")
        );

        Assert.Contains("GuardianEye:HealthSystems:ClientIdSecretId", error.Message);
        Assert.Contains("BWS item is readable", error.Message);
        Assert.Equal(["synthetic-blank-client-id-item"], setup.SecretReads);
        Assert.Equal(["OAuth client ID for Example Health"], setup.SecretPurposes);
        Assert.Equal(0, setup.Server.DiscoveryRequests);
        Assert.Empty(setup.Server.TokenRequests);
    }

    /// <summary>An unreadable BWS client ID stops sign-in before endpoint discovery or pending-state creation.</summary>
    [DbFact]
    public async Task An_unreadable_BWS_client_id_prevents_sign_in_creation()
    {
        var (_, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var setup = Make(
            defaultClientId: null,
            defaultClientIdSecretId: "synthetic-unreadable-client-id-item",
            secretReader: _ =>
                Task.FromException<string?>(
                    new InvalidOperationException("synthetic vault read failure")
                ),
            publicClient: true
        );
        using var _ = DbFixture.As(login);

        var error = await Assert.ThrowsAsync<ToolException>(() =>
            setup.Web.StartAsync("me", provider.Name, "example-health")
        );

        Assert.Equal("synthetic vault read failure", error.Message);
        Assert.Equal(["synthetic-unreadable-client-id-item"], setup.SecretReads);
        Assert.Equal(["OAuth client ID for Example Health"], setup.SecretPurposes);
        Assert.Equal(0, setup.Server.DiscoveryRequests);
        Assert.Empty(setup.Server.TokenRequests);
    }

    [DbFact]
    public async Task A_system_with_no_secret_of_its_own_uses_the_default_one_and_stores_no_override()
    {
        var (s, person, provider, state, _) = await Started(systemSecretId: null);

        Assert.Equal(
            HealthCallbackKind.Connected,
            (await s.Web.CompleteAsync(state, "c", null)).Kind
        );

        Assert.Equal(["default-secret-id"], s.SecretReads);
        Assert.Equal(["OAuth client secret for fhir.example.org"], s.SecretPurposes);
        await using var db = fx.Health();
        Assert.Null(
            (
                await db
                    .HealthConnections.AsNoTracking()
                    .SingleAsync(c => c.SubjectId == person && c.ProviderId == provider.Id)
            ).ClientSecretId
        );
    }

    [DbFact]
    public async Task A_state_cannot_be_used_twice()
    {
        var (s, person, _, state, _) = await Started();
        Assert.Equal(
            HealthCallbackKind.Connected,
            (await s.Web.CompleteAsync(state, "c1", null)).Kind
        );

        var again = await s.Web.CompleteAsync(state, "c2", null);

        Assert.Equal(HealthCallbackKind.Expired, again.Kind);
        Assert.Single(s.Server.TokenRequests);
    }

    [DbFact]
    public async Task An_unknown_state_is_left_for_the_local_listener_and_touches_nothing()
    {
        var (s, _, _, state, _) = await Started();

        var wrong = await s.Web.CompleteAsync("not-a-state", "c", null);
        var none = await s.Web.CompleteAsync(null, "c", null);

        Assert.Equal(HealthCallbackKind.NotOurs, wrong.Kind);
        Assert.Equal(HealthCallbackKind.NotOurs, none.Kind);
        Assert.Empty(s.Server.TokenRequests);
        Assert.Empty(s.SecretReads);
        Assert.Equal(StateLookup.Pending, s.Store.Peek(state)); // a guess does not burn the real link
    }

    [DbFact]
    public async Task An_error_from_epic_ends_the_sign_in_without_an_exchange_and_without_leaking_it()
    {
        var (s, _, _, state, _) = await Started();

        var result = await s.Web.CompleteAsync(state, null, "access_denied");

        Assert.Equal(HealthCallbackKind.Failed, result.Kind);
        Assert.DoesNotContain("access_denied", result.Message);
        Assert.Empty(s.Server.TokenRequests);
        Assert.Equal(
            HealthCallbackKind.Expired,
            (await s.Web.CompleteAsync(state, "c", null)).Kind
        );
    }

    [DbFact]
    public async Task A_failed_exchange_saves_nothing_and_shows_no_detail()
    {
        var (s, person, _, state, _) = await Started(_ =>
            Json(
                "{\"error\":\"invalid_client\",\"error_description\":\"bad secret the-client-secret\"}",
                HttpStatusCode.Unauthorized
            )
        );

        var result = await s.Web.CompleteAsync(state, "c", null);

        Assert.Equal(HealthCallbackKind.Failed, result.Kind);
        Assert.DoesNotContain("invalid_client", result.Message);
        Assert.DoesNotContain("the-client-secret", result.Message);
        await using var db = fx.Health();
        Assert.False(await db.HealthConnections.AnyAsync(c => c.SubjectId == person));
        Assert.Empty(s.Tokens.Values);
    }

    [DbFact]
    public async Task A_response_with_no_refresh_token_is_reported_without_detail_and_saves_no_connection()
    {
        var (s, person, _, state, _) = await Started(_ =>
            Json("{\"access_token\":\"a\",\"patient\":\"pat1\"}")
        );

        var result = await s.Web.CompleteAsync(state, "c", null);

        Assert.Equal(HealthCallbackKind.Failed, result.Kind);
        Assert.DoesNotContain("refresh", result.Message, StringComparison.OrdinalIgnoreCase);
        await using var db = fx.Health();
        Assert.False(await db.HealthConnections.AnyAsync(c => c.SubjectId == person));
    }

    [DbFact]
    public async Task A_guardianship_that_ends_before_the_sign_in_returns_stops_the_connection()
    {
        var (parent, parentLogin, _) = fx.NewPerson("Parent");
        var (child, _, childName) = fx.NewPerson("Child");
        await Guardian(parent, child);
        var provider = await NewProvider();
        var s = Make();
        string state;
        using (DbFixture.As(parentLogin))
            state = Query((await s.Web.StartAsync(childName, provider.Name, "example-health")).Url)[
                "state"
            ];
        await using (var core = fx.Core())
        {
            var g = await core.Guardianships.SingleAsync(x =>
                x.GuardianId == parent && x.ChildId == child
            );
            g.EndsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
            await core.SaveChangesAsync();
        }

        var result = await s.Web.CompleteAsync(state, "c", null);

        Assert.Equal(HealthCallbackKind.Failed, result.Kind);
        Assert.Empty(s.Server.TokenRequests);
        await using var db = fx.Health();
        Assert.False(await db.HealthConnections.AnyAsync(c => c.SubjectId == child));
    }

    [DbFact]
    public async Task A_guardian_connecting_a_child_records_the_childs_connection()
    {
        var (parent, parentLogin, _) = fx.NewPerson("Parent");
        var (child, _, childName) = fx.NewPerson("Child");
        await Guardian(parent, child);
        var provider = await NewProvider();
        var s = Make();
        string state;
        using (DbFixture.As(parentLogin))
            state = Query((await s.Web.StartAsync(childName, provider.Name, "example-health")).Url)[
                "state"
            ];

        Assert.Equal(
            HealthCallbackKind.Connected,
            (await s.Web.CompleteAsync(state, "c", null)).Kind
        );

        await using var db = fx.Health();
        Assert.True(
            await db.HealthConnections.AnyAsync(c =>
                c.SubjectId == child && c.ProviderId == provider.Id
            )
        );
    }

    [DbFact]
    public async Task The_sync_gate_is_shared_so_only_one_holder_at_a_time()
    {
        var gate = new HealthSyncGate("Global\\GuardianEye.Tests." + Guid.NewGuid().ToString("N"));
        using (var first = await gate.TryEnterAsync(TimeSpan.Zero))
        {
            Assert.NotNull(first);
            Assert.Null(await gate.TryEnterAsync(TimeSpan.FromMilliseconds(100)));
        }
        await Task.Delay(100);
        using var again = await gate.TryEnterAsync(TimeSpan.FromSeconds(2));
        Assert.NotNull(again);
    }

    private sealed class DeniedGate : HealthSyncGate
    {
        public override Task<IDisposable?> TryEnterAsync(TimeSpan wait) =>
            throw new UnauthorizedAccessException("access to the mutex is denied");
    }

    [DbFact]
    public async Task A_sync_lock_that_cannot_be_opened_is_a_failed_page_not_an_error()
    {
        var (me, login, _) = fx.NewPerson();
        var provider = await NewProvider();
        var s = Make(gate: new DeniedGate());
        string state;
        using (DbFixture.As(login))
            state = Query((await s.Web.StartAsync("me", provider.Name, "example-health")).Url)[
                "state"
            ];

        var result = await s.Web.CompleteAsync(state, "c", null);

        Assert.Equal(HealthCallbackKind.Failed, result.Kind);
        Assert.DoesNotContain("denied", result.Message);
        await using var db = fx.Health();
        Assert.False(await db.HealthConnections.AnyAsync(c => c.SubjectId == me));
    }

    private static IConfiguration Config(string fhirBase) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["GuardianEye:HealthSystems:Systems:first-clinic:Name"] = "First Clinic",
                    ["GuardianEye:HealthSystems:Systems:second-clinic:Name"] = "Second Clinic",
                    ["GuardianEye:HealthSystems:Systems:first-clinic:FhirBase"] =
                        "https://example.org/fhir/R4",
                    ["GuardianEye:HealthSystems:Systems:second-clinic:FhirBase"] = fhirBase,
                }
            )
            .Build();

    [Theory]
    [InlineData("http://example.org/fhir/R4")]
    [InlineData("example.org/fhir/R4")]
    [InlineData("")]
    [InlineData("ftp://example.org/fhir/R4")]
    public void A_configured_fhir_address_that_is_not_https_fails_loading_and_names_the_setting(
        string fhirBase
    )
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            HealthSystemOptions.From(Config(fhirBase))
        );

        Assert.Contains("GuardianEye:HealthSystems:Systems:second-clinic:FhirBase", ex.Message);
        Assert.Contains("HTTPS", ex.Message);
    }

    [Fact]
    public void Https_fhir_addresses_load()
    {
        var options = HealthSystemOptions.From(Config("https://epic.example.org/api/FHIR/R4/"));

        Assert.Equal(2, options.Systems.Count);
    }

    [Fact]
    public void A_definition_requires_a_provider_name_and_a_valid_slug()
    {
        var values = new Dictionary<string, string?>
        {
            ["GuardianEye:HealthSystems:Systems:bad_slug:FhirBase"] = "https://example.org/r4",
        };
        var positional = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var slugError = Assert.Throws<InvalidOperationException>(() =>
            HealthSystemOptions.From(positional)
        );
        Assert.Contains("Systems:bad_slug", slugError.Message);
        Assert.Contains("slug", slugError.Message);

        var unnamed = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["GuardianEye:HealthSystems:Systems:example-clinic:FhirBase"] =
                        "https://example.org/r4",
                }
            )
            .Build();
        var nameError = Assert.Throws<InvalidOperationException>(() =>
            HealthSystemOptions.From(unnamed)
        );
        Assert.Contains("Systems:example-clinic:Name", nameError.Message);
    }

    [Fact]
    public void Legacy_settings_do_not_create_health_system_definitions()
    {
        var legacy = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["GuardianEye:Epic:Systems:0:FhirBase"] = "https://example.org/r4",
                    ["GuardianEye:Epic:Systems:0:Name"] = "Example Clinic",
                }
            )
            .Build();
        Assert.Empty(HealthSystemOptions.From(legacy).Systems);
    }
}
