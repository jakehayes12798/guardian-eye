using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace GuardianEye.Tests;

/// <summary>
/// ADR-0007: one household member cannot read another's records. AccessTests proves the rule in the access model;
/// these prove it through every health tool a signed-in member can call. Fixtures are synthetic.
/// </summary>
[Collection("db")]
public class MemberIsolationTests(DbFixture fx)
{
    private HealthTools Tools => fx.Get<HealthTools>();
    private HealthImporter Importer => fx.Get<HealthImporter>();

    private static string Uid(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>An owner with one standard Observation and one standard medication list entry already imported.</summary>
    private async Task<(
        (Guid Id, string Login, string Name) Owner,
        Provider Provider,
        Guid ObservationId
    )> OwnerWithRecords()
    {
        var owner = fx.NewPerson();
        await using var db = fx.Health();
        var provider = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = Uid("Provider"),
            DefaultSensitivity = Sensitivity.Standard,
        };
        db.Providers.Add(provider);
        await db.SaveChangesAsync();

        var fhirId = Uid("obs");
        var obs =
            $"{{\"resourceType\":\"Observation\",\"id\":\"{fhirId}\",\"status\":\"final\",\"code\":{{\"coding\":[{{\"system\":\"http://loinc.org\",\"code\":\"8480-6\",\"display\":\"Systolic blood pressure\"}}]}},\"valueQuantity\":{{\"value\":120,\"unit\":\"mmHg\"}}}}";
        var bundle =
            $"{{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[{{\"resource\":{obs}}}]}}";
        File.WriteAllText(Path.Combine(fx.DocumentRoot, "Pending", fhirId + ".json"), bundle);
        await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            provider,
            "standard",
            fhirId + ".json",
            null
        );

        var id = (
            await db
                .Resources.AsNoTracking()
                .FirstAsync(r => r.SubjectId == owner.Id && r.FhirId == fhirId)
        ).Id;
        return (owner, provider, id);
    }

    private async Task<Guid> AddSensitiveRecord(
        (Guid Id, string Login, string Name) owner,
        Provider provider
    )
    {
        var fhirId = Uid("sensitive");
        var observation =
            $"{{\"resourceType\":\"Observation\",\"id\":\"{fhirId}\",\"status\":\"final\",\"code\":{{\"text\":\"Synthetic sensitive datum\"}},\"valueString\":\"synthetic value\"}}";
        var bundle =
            $"{{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[{{\"resource\":{observation}}}]}}";
        var file = fhirId + ".json";
        File.WriteAllText(Path.Combine(fx.DocumentRoot, "Pending", file), bundle);
        await Importer.ImportAsync(fx.HouseholdId, owner.Id, provider, "sensitive", file, null);
        await using var db = fx.Health();
        return await db
            .Resources.AsNoTracking()
            .Where(r => r.SubjectId == owner.Id && r.FhirId == fhirId)
            .Select(r => r.Id)
            .SingleAsync();
    }

    [DbFact]
    public async Task A_member_with_no_grant_is_refused_by_every_tool_that_names_another_person()
    {
        var (owner, _, observationId) = await OwnerWithRecords();
        var stranger = fx.NewPerson();

        using (DbFixture.As(stranger.Login))
        {
            await Assert.ThrowsAsync<McpException>(() => Tools.SearchHealthRecords(owner.Name));
            await Assert.ThrowsAsync<McpException>(() =>
                Tools.GetCurrentHealthList("medications", owner.Name)
            );
            await Assert.ThrowsAsync<McpException>(() => Tools.ListHealthDocuments(owner.Name));
            // Even a standard record cannot be fetched by id without a grant, and the refusal does not say whether it exists.
            var refused = await Assert.ThrowsAsync<McpException>(() =>
                Tools.GetHealthRecord(observationId.ToString())
            );
            Assert.Contains(
                "No health record with that id exists that you may see",
                refused.Message
            );
            Assert.Contains("Use search_health_records", refused.Message);
        }

        await using var core = fx.Core();
        Assert.True(
            await core.AccessLog.CountAsync(l =>
                l.CallerPersonId == stranger.Id && l.Outcome == "denied"
            ) >= 4
        );
    }

    [DbFact]
    public async Task Without_a_grant_the_other_person_never_appears_in_a_members_own_views()
    {
        var (owner, _, _) = await OwnerWithRecords();
        var stranger = fx.NewPerson();

        using (DbFixture.As(stranger.Login))
        {
            // "me" is the signed-in person, so a default search holds none of the owner's records.
            using var mine = JsonDocument.Parse(await Tools.SearchHealthRecords("me"));
            Assert.DoesNotContain(owner.Name, mine.RootElement.GetRawText());
            Assert.DoesNotContain("Systolic", mine.RootElement.GetRawText());

            var people = await Tools.ListHealthPeople();
            Assert.DoesNotContain(owner.Name, people);
            Assert.DoesNotContain(owner.Name, await Tools.ListHealthShares());
            Assert.DoesNotContain(owner.Name, await Tools.GetHealthAccessLog());
        }
    }

    /// <summary>Provenance cannot consume the recents limit, and search and access rules stay available.</summary>
    [DbFact]
    public async Task Clinical_recents_filter_provenance_before_the_limit()
    {
        var owner = fx.NewPerson();
        var stranger = fx.NewPerson();
        var provider = fx.NewHealthProvider("Synthetic recents provider");
        await using (var db = fx.Health())
        {
            db.Providers.Add(provider);
            await db.SaveChangesAsync();
        }

        var file = Uid("recents") + ".json";
        var bundle = JsonSerializer.Serialize(
            new
            {
                resourceType = "Bundle",
                type = "collection",
                entry = new[] { "2020-01-01", "2020-01-02", "2020-01-03" }.Select(date => new
                {
                    resource = new
                    {
                        resourceType = "Observation",
                        id = Uid("obs"),
                        status = "final",
                        code = new { text = "Synthetic observation" },
                        effectiveDateTime = date,
                    },
                }),
            }
        );
        File.WriteAllText(Path.Combine(fx.DocumentRoot, "Pending", file), bundle);
        await Importer.ImportAsync(fx.HouseholdId, owner.Id, provider, "standard", file, null);

        using (DbFixture.As(owner.Login))
        {
            using var recents = JsonDocument.Parse(
                await Tools.SearchHealthRecords(
                    "me",
                    "Observation",
                    limit: 2,
                    includeProvenance: false
                )
            );
            var records = recents.RootElement.GetProperty("records");
            Assert.Equal(2, records.GetArrayLength());
            Assert.Equal("2020-01-03", records[0].GetProperty("date").GetString());
            Assert.Equal("2020-01-02", records[1].GetProperty("date").GetString());
            Assert.All(records.EnumerateArray(), record =>
            {
                Assert.Equal(provider.Name, record.GetProperty("provider").GetString());
                Assert.Equal("document", record.GetProperty("sourceType").GetString());
            });

            using var provenance = JsonDocument.Parse(
                await Tools.SearchHealthRecords("me", "Provenance")
            );
            Assert.Equal(3, provenance.RootElement.GetProperty("count").GetInt32());

            using var allRecents = JsonDocument.Parse(
                await Tools.SearchHealthRecords("me", limit: 2, includeProvenance: false)
            );
            Assert.DoesNotContain(
                allRecents.RootElement.GetProperty("records").EnumerateArray(),
                record => record.GetProperty("type").GetString() == "Provenance"
            );
            Assert.Contains(
                allRecents.RootElement.GetProperty("records").EnumerateArray(),
                record => record.GetProperty("date").GetString() == "2020-01-03"
            );
        }

        using (DbFixture.As(stranger.Login))
        {
            using var ownRecents = JsonDocument.Parse(
                await Tools.SearchHealthRecords("me", limit: 2, includeProvenance: false)
            );
            Assert.Equal(0, ownRecents.RootElement.GetProperty("count").GetInt32());
            await Assert.ThrowsAsync<McpException>(() =>
                Tools.SearchHealthRecords(owner.Name, limit: 2, includeProvenance: false)
            );
        }
    }

    [DbFact]
    public async Task A_member_cannot_write_to_another_persons_record_or_share_it_on_their_behalf()
    {
        var (owner, provider, _) = await OwnerWithRecords();
        var stranger = fx.NewPerson();
        var accomplice = fx.NewPerson();
        var file = Uid("upload") + ".json";
        File.WriteAllText(
            Path.Combine(fx.DocumentRoot, "Pending", file),
            "{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[]}"
        );

        await using var db = fx.Health();
        var runsBefore = await db.IngestRuns.CountAsync(r => r.SubjectId == owner.Id);

        using (DbFixture.As(stranger.Login))
        {
            await Assert.ThrowsAsync<McpException>(() =>
                Tools.ImportHealthFile(file, provider.Name, owner.Name)
            );
            // Sharing someone else's records with a third person is refused, and no grant is created.
            await Assert.ThrowsAnyAsync<Exception>(() =>
                Tools.ShareHealthData(accomplice.Name, owner.Name)
            );
        }

        await using var core = fx.Core();
        Assert.False(await core.AccessGrants.AnyAsync(g => g.SubjectId == owner.Id));
        Assert.Equal(runsBefore, await db.IngestRuns.CountAsync(r => r.SubjectId == owner.Id));
    }

    [DbFact]
    public async Task A_grant_is_one_way_and_a_third_member_cannot_revoke_it_or_see_it()
    {
        var (owner, _, _) = await OwnerWithRecords();
        var friend = fx.NewPerson();
        var stranger = fx.NewPerson();

        string shareId;
        using (DbFixture.As(owner.Login))
            shareId = JsonDocument
                .Parse(await Tools.ShareHealthData(friend.Name))
                .RootElement.GetProperty("shareId")
                .GetString()!;

        using (DbFixture.As(friend.Login))
        {
            Assert.Contains("Systolic", await Tools.SearchHealthRecords(owner.Name));
            // Being shared with is one way: the friend still cannot read a third member, who shared nothing.
            await Assert.ThrowsAsync<McpException>(() =>
                Tools.GetCurrentHealthList("medications", stranger.Name)
            );
        }

        using (DbFixture.As(stranger.Login))
        {
            Assert.DoesNotContain(shareId, await Tools.ListHealthShares());
            await Assert.ThrowsAnyAsync<Exception>(() => Tools.RevokeHealthShare(shareId));
        }

        // The refused revoke changed nothing: the friend still has access.
        using (DbFixture.As(friend.Login))
            Assert.Contains("Systolic", await Tools.SearchHealthRecords(owner.Name));
    }

    /// <summary>Verifies cross-member health grants in both directions, including sensitivity, audit, and revocation.</summary>
    [DbFact]
    public async Task Cross_member_sharing_is_scoped_audited_and_revocable_in_both_directions()
    {
        var (first, firstProvider, firstObservationId) = await OwnerWithRecords();
        var (second, secondProvider, secondObservationId) = await OwnerWithRecords();
        var firstSensitiveId = await AddSensitiveRecord(first, firstProvider);
        var secondSensitiveId = await AddSensitiveRecord(second, secondProvider);

        string firstToSecondShare;
        using (DbFixture.As(first.Login))
            firstToSecondShare = JsonDocument
                .Parse(await Tools.ShareHealthData(second.Name))
                .RootElement.GetProperty("shareId")
                .GetString()!;

        using (DbFixture.As(second.Login))
        {
            using var firstRecords = JsonDocument.Parse(
                await Tools.SearchHealthRecords(first.Name)
            );
            Assert.Contains(firstObservationId.ToString(), firstRecords.RootElement.GetRawText());
            Assert.DoesNotContain(
                "Synthetic sensitive datum",
                firstRecords.RootElement.GetRawText()
            );
            await Assert.ThrowsAsync<McpException>(() =>
                Tools.GetHealthRecord(firstSensitiveId.ToString())
            );
            using var visiblePeople = JsonDocument.Parse(await Tools.ListHealthPeople());
            var sharedPerson = visiblePeople
                .RootElement.GetProperty("people")
                .EnumerateArray()
                .Single(p => p.GetProperty("name").GetString() == first.Name);
            Assert.False(sharedPerson.GetProperty("includesSensitive").GetBoolean());
        }
        using (DbFixture.As(first.Login))
        {
            using var accessLog = JsonDocument.Parse(await Tools.GetHealthAccessLog());
            Assert.Contains(accessLog.RootElement.EnumerateArray(), entry =>
                entry.GetProperty("viewedBy").GetString() == second.Name
                && entry.GetProperty("tool").GetString() == "search_health_records"
                && entry.GetProperty("outcome").GetString() == "allowed"
            );
        }

        // A grant in the reverse direction is independent and remains one way.
        string secondToFirstShare;
        using (DbFixture.As(second.Login))
            secondToFirstShare = JsonDocument
                .Parse(await Tools.ShareHealthData(first.Name))
                .RootElement.GetProperty("shareId")
                .GetString()!;
        using (DbFixture.As(first.Login))
        {
            using var secondRecords = JsonDocument.Parse(
                await Tools.SearchHealthRecords(second.Name)
            );
            Assert.Contains(secondObservationId.ToString(), secondRecords.RootElement.GetRawText());
            Assert.DoesNotContain(
                "Synthetic sensitive datum",
                secondRecords.RootElement.GetRawText()
            );
            await Assert.ThrowsAsync<McpException>(() =>
                Tools.GetHealthRecord(secondSensitiveId.ToString())
            );
        }
        using (DbFixture.As(second.Login))
        {
            using var accessLog = JsonDocument.Parse(await Tools.GetHealthAccessLog());
            Assert.Contains(accessLog.RootElement.EnumerateArray(), entry =>
                entry.GetProperty("viewedBy").GetString() == first.Name
                && entry.GetProperty("tool").GetString() == "search_health_records"
                && entry.GetProperty("outcome").GetString() == "allowed"
            );
        }

        // Explicitly including sensitive records reveals that tier to the grantee.
        string sensitiveShare;
        using (DbFixture.As(first.Login))
        {
            await Tools.RevokeHealthShare(firstToSecondShare);
            sensitiveShare = JsonDocument
                .Parse(await Tools.ShareHealthData(second.Name, includeSensitive: true))
                .RootElement.GetProperty("shareId")
                .GetString()!;
        }
        using (DbFixture.As(second.Login))
        {
            Assert.Contains(
                "Synthetic sensitive datum",
                await Tools.SearchHealthRecords(first.Name)
            );
            Assert.Contains(
                "Synthetic sensitive datum",
                await Tools.GetHealthRecord(firstSensitiveId.ToString())
            );
            await Tools.RevokeHealthShare(secondToFirstShare);
        }

        // Revoking the reverse grant removes first's access to second on the next request.
        using (DbFixture.As(first.Login))
            await Assert.ThrowsAsync<McpException>(() => Tools.SearchHealthRecords(second.Name));

        // Revoking the sensitive grant removes second's access to first on the next request.
        using (DbFixture.As(first.Login))
            await Tools.RevokeHealthShare(sensitiveShare);
        using (DbFixture.As(second.Login))
            await Assert.ThrowsAsync<McpException>(() => Tools.SearchHealthRecords(first.Name));
    }

    [DbFact]
    public async Task A_login_not_linked_to_a_person_sees_nobody_through_any_tool()
    {
        var (owner, _, observationId) = await OwnerWithRecords();
        using (DbFixture.As("https://test.example/|test|unlinked-" + Guid.NewGuid().ToString("N")))
        {
            using var people = JsonDocument.Parse(await Tools.ListHealthPeople());
            Assert.False(people.RootElement.GetProperty("linkedToPerson").GetBoolean());
            Assert.Equal(0, people.RootElement.GetProperty("people").GetArrayLength());
            await Assert.ThrowsAnyAsync<Exception>(() => Tools.SearchHealthRecords(owner.Name));
            await Assert.ThrowsAnyAsync<Exception>(() =>
                Tools.GetHealthRecord(observationId.ToString())
            );
            await Assert.ThrowsAsync<McpException>(() => Tools.ListHealthShares());
        }
    }
}
