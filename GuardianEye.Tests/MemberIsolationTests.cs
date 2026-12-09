using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;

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

    [DbFact]
    public async Task A_member_with_no_grant_is_refused_by_every_tool_that_names_another_person()
    {
        var (owner, _, observationId) = await OwnerWithRecords();
        var stranger = fx.NewPerson();

        using (DbFixture.As(stranger.Login))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Tools.SearchHealthRecords(owner.Name)
            );
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Tools.GetCurrentHealthList("medications", owner.Name)
            );
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Tools.ListHealthDocuments(owner.Name)
            );
            // Even a standard record cannot be fetched by id without a grant, and the refusal does not say whether it exists.
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Tools.GetHealthRecord(observationId.ToString())
            );
            Assert.Equal("No such record that you may see.", refused.Message);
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
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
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
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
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
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Tools.ListHealthShares());
        }
    }
}
