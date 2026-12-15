using GuardianEye.Data;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>Which health systems the caller may see and how their connections stand. Fixtures are synthetic.</summary>
[Collection("db")]
public class ProviderDirectoryTests(DbFixture fx)
{
    private static readonly ProviderQuery AllProviders = new(Limit: ProviderQuery.MaxLimit);

    private ProviderDirectory Directory() =>
        new(fx.Get<IDbContextFactory<HealthDbContext>>(), fx.Get<AccessService>());

    private async Task<Provider> NewProvider(string sensitivity = Sensitivity.Standard)
    {
        await using var db = fx.Health();
        var p = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = "Prov-" + Guid.NewGuid().ToString("N")[..8],
            Kind = "Health system (Epic)",
            DefaultSensitivity = sensitivity,
        };
        db.Providers.Add(p);
        await db.SaveChangesAsync();
        return p;
    }

    private async Task Connect(
        Guid person,
        Provider provider,
        string status = HealthConnection.Active,
        string? lastError = null
    )
    {
        await using var db = fx.Health();
        db.HealthConnections.Add(
            new HealthConnection
            {
                HouseholdId = fx.HouseholdId,
                SubjectId = person,
                ProviderId = provider.Id,
                FhirBase = "https://fhir.example.org/R4",
                PatientFhirId = "p",
                RefreshTokenSecretId = "secret-" + Guid.NewGuid(),
                ClientSecretId = "never-shown",
                Status = status,
                LastSyncedAt = DateTimeOffset.UtcNow,
                LastError = lastError,
            }
        );
        await db.SaveChangesAsync();
    }

    [DbFact]
    public async Task A_person_sees_their_own_connections_with_status_and_no_secret_ids()
    {
        var me = fx.NewPerson();
        var other = fx.NewPerson();
        var mine = await NewProvider();
        var theirs = await NewProvider();
        var partial = await NewProvider();
        await Connect(me.Id, mine);
        await Connect(me.Id, theirs, HealthConnection.NeedsReconnect, "invalid_grant");
        await Connect(
            me.Id,
            partial,
            lastError: "Partial sync: document fetch skipped because the configured limit was reached."
        );
        await Connect(other.Id, mine);

        using var _ = DbFixture.As(me.Login);
        var overview = await Directory().ListAsync(AllProviders);

        var mineRow = Assert.Single(overview.Connections, c => c.Provider == mine.Name);
        Assert.Equal(me.Name, mineRow.Person);
        Assert.False(mineRow.NeedsSignIn);
        Assert.NotNull(mineRow.LastSyncedAt);
        var reconnect = Assert.Single(overview.Connections, c => c.Provider == theirs.Name);
        Assert.True(reconnect.NeedsSignIn);
        var lastError = Assert.IsType<string>(reconnect.LastError);
        Assert.Contains("saved sign-in needs to be renewed", lastError);
        Assert.Contains("invalid_grant", lastError);
        Assert.Contains("start_health_connection", lastError);
        var partialSync = Assert.Single(overview.Connections, c => c.Provider == partial.Name);
        Assert.False(partialSync.NeedsSignIn);
        Assert.True(partialSync.PartialSync);
        Assert.False(reconnect.PartialSync);
        Assert.False(mineRow.PartialSync);
        var partialError = Assert.IsType<string>(partialSync.LastError);
        Assert.Contains("imported available data", partialError);
        Assert.Contains(
            "document fetch skipped because the configured limit was reached",
            partialError
        );
        Assert.Contains("connection is still active", partialError);
        Assert.DoesNotContain("start_health_connection", partialError);
        Assert.DoesNotContain(overview.Connections, c => c.Person == other.Name); // someone else's connection is not shown
        Assert.Contains(overview.Providers, p => p.Name == mine.Name);
        var json = System.Text.Json.JsonSerializer.Serialize(overview);
        Assert.DoesNotContain("never-shown", json);
        Assert.DoesNotContain("secret-", json);
    }

    [DbFact]
    public async Task A_sensitive_provider_is_hidden_from_someone_with_only_standard_reach()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        var sensitive = await NewProvider(Sensitivity.Sensitive);
        var standard = await NewProvider();
        await Connect(owner.Id, sensitive);
        await Connect(owner.Id, standard);
        await using (var core = fx.Core())
        {
            core.AccessGrants.Add(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = owner.Id,
                    GranteeId = friend.Id,
                    Domain = AccessService.Domain,
                    IncludesSensitive = false,
                }
            );
            await core.SaveChangesAsync();
        }

        using var _ = DbFixture.As(friend.Login);
        var overview = await Directory().ListAsync(AllProviders);

        Assert.Contains(overview.Connections, c => c.Provider == standard.Name);
        Assert.DoesNotContain(overview.Connections, c => c.Provider == sensitive.Name);
        Assert.DoesNotContain(overview.Providers, p => p.Name == sensitive.Name);
    }

    [DbFact]
    public async Task A_login_not_linked_to_a_person_sees_nothing()
    {
        await NewProvider();
        using var _ = DbFixture.As(
            "https://test.example/|test|nobody-" + Guid.NewGuid().ToString("N")[..8]
        );

        var overview = await Directory().ListAsync(AllProviders);

        Assert.Empty(overview.Providers);
        Assert.Empty(overview.Connections);
    }

    [DbFact]
    public async Task The_owner_still_sees_their_own_sensitive_provider_but_an_unrelated_person_does_not()
    {
        var owner = fx.NewPerson();
        var stranger = fx.NewPerson();
        var sensitive = await NewProvider(Sensitivity.Sensitive);
        await Connect(owner.Id, sensitive);

        using (DbFixture.As(owner.Login))
            Assert.Contains((await Directory().ListAsync(AllProviders)).Providers, p =>
                p.Name == sensitive.Name
            );
        using (DbFixture.As(stranger.Login))
            Assert.DoesNotContain((await Directory().ListAsync(AllProviders)).Providers, p =>
                p.Name == sensitive.Name
            );
    }

    [DbFact]
    public async Task Reading_another_persons_connections_is_audited_but_reading_your_own_is_not()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        var provider = await NewProvider();
        await Connect(owner.Id, provider);
        await using (var core = fx.Core())
        {
            core.AccessGrants.Add(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = owner.Id,
                    GranteeId = friend.Id,
                    Domain = AccessService.Domain,
                }
            );
            await core.SaveChangesAsync();
        }

        using (DbFixture.As(owner.Login))
            await Directory().ListAsync();
        using (DbFixture.As(friend.Login))
            await Directory().ListAsync();

        await using var check = fx.Core();
        var logged = await check
            .AccessLog.AsNoTracking()
            .Where(l => l.SubjectId == owner.Id && l.Tool == "list_health_providers")
            .ToListAsync();
        var entry = Assert.Single(logged);
        Assert.Equal(friend.Id, entry.CallerPersonId);
        Assert.Equal(1, entry.Count);
    }

    private async Task<Provider> Named(string name, string? kind)
    {
        await using var db = fx.Health();
        var p = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = name,
            Kind = kind,
        };
        db.Providers.Add(p);
        await db.SaveChangesAsync();
        return p;
    }

    [DbFact]
    public async Task Test_entries_are_hidden_by_default_counted_and_shown_on_request()
    {
        var me = fx.NewPerson();
        var tag = Guid.NewGuid().ToString("N")[..8];
        await Named($"Zed Alpha {tag}", "Health system");
        await Named($"Zed Leftover {tag}", ProviderNameMatcher.TestKind);
        using var _ = DbFixture.As(me.Login);

        var hidden = await Directory().ListAsync(new ProviderQuery(NameContains: tag));
        var shown = await Directory()
            .ListAsync(new ProviderQuery(NameContains: tag, IncludeTestEntries: true));

        Assert.Equal([$"Zed Alpha {tag}"], hidden.Providers.Select(p => p.Name));
        Assert.Equal(1, hidden.HiddenTestEntries);
        Assert.Equal(1, hidden.ProviderTotal);
        Assert.Equal(2, shown.Providers.Count);
        Assert.Equal(0, shown.HiddenTestEntries);
        Assert.All(shown.Providers, p => Assert.NotEqual(Guid.Empty, p.Id));
    }

    [DbFact]
    public async Task The_list_can_be_filtered_paged_and_shows_connected_providers_first()
    {
        var me = fx.NewPerson();
        var tag = Guid.NewGuid().ToString("N")[..8];
        await Named($"Zed Alpha {tag}", "Hospital");
        await Named($"Zed Beta {tag}", "Clinic");
        var gamma = await Named($"Zed Gamma {tag}", "Clinic");
        await Connect(me.Id, gamma);
        using var _ = DbFixture.As(me.Login);

        var first = await Directory().ListAsync(new ProviderQuery(NameContains: tag, Limit: 2));
        var rest = await Directory()
            .ListAsync(new ProviderQuery(NameContains: tag, Limit: 2, Offset: 2));
        var clinics = await Directory()
            .ListAsync(new ProviderQuery(NameContains: tag, Kind: "clinic"));
        var connected = await Directory()
            .ListAsync(new ProviderQuery(NameContains: tag, ConnectedOnly: true));

        Assert.Equal(3, first.ProviderTotal);
        Assert.True(first.HasMore);
        Assert.Equal([$"Zed Gamma {tag}", $"Zed Alpha {tag}"], first.Providers.Select(p => p.Name));
        Assert.True(first.Providers[0].Connected);
        Assert.False(first.Providers[1].Connected);
        Assert.Equal([$"Zed Beta {tag}"], rest.Providers.Select(p => p.Name));
        Assert.False(rest.HasMore);
        Assert.Equal(2, clinics.ProviderTotal);
        Assert.Equal([gamma.Id], connected.Providers.Select(p => p.Id));
        Assert.Equal(
            gamma.Id,
            Assert.Single(connected.Connections.Where(c => c.ProviderId == gamma.Id)).ProviderId
        );
    }
}
