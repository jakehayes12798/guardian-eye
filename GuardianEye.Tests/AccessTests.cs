using GuardianEye.Data;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GuardianEye.Tests;

/// <summary>ADR-0017: the rules that decide who may see whose health records.</summary>
[Collection("db")]
public class AccessTests(DbFixture fx)
{
    private AccessService Access => fx.Get<AccessService>();

    private async Task<Reach> ReachOf(Guid caller, Guid subject)
    {
        await using var core = fx.Core();
        return await AccessService.ReachAsync(core, caller, subject);
    }

    [DbFact]
    public async Task A_person_sees_themself_and_a_stranger_sees_nothing()
    {
        var a = fx.NewPerson();
        var b = fx.NewPerson();
        Assert.Equal(Reach.All, await ReachOf(a.Id, a.Id));
        Assert.Equal(Reach.None, await ReachOf(b.Id, a.Id));
    }

    [DbFact]
    public async Task A_standard_grant_hides_sensitive_and_includeSensitive_reveals_it()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        using (DbFixture.As(owner.Login))
            await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                includeSensitive: false,
                null,
                null
            );
        Assert.Equal(Reach.Standard, await ReachOf(friend.Id, owner.Id));

        using (DbFixture.As(owner.Login))
            await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                includeSensitive: true,
                null,
                null
            );
        Assert.Equal(Reach.All, await ReachOf(friend.Id, owner.Id));
    }

    [DbFact]
    public async Task A_grant_is_not_reversed()
    {
        var parent = fx.NewPerson();
        var child = fx.NewPerson();
        using (DbFixture.As(parent.Login))
            await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                parent.Id,
                child.Id,
                false,
                null,
                null
            );
        // The child can see the parent (that is what was granted), but the parent gained nothing over the child's data.
        Assert.Equal(Reach.None, await ReachOf(parent.Id, child.Id));
    }

    [DbFact]
    public async Task A_child_cannot_see_a_parent_without_a_grant()
    {
        var parent = fx.NewPerson();
        var child = fx.NewPerson();
        await using (var core = fx.Core())
        {
            core.Guardianships.Add(
                new Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = parent.Id,
                    ChildId = child.Id,
                    StartsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1),
                }
            );
            await core.SaveChangesAsync();
        }
        Assert.Equal(Reach.All, await ReachOf(parent.Id, child.Id));
        Assert.Equal(Reach.None, await ReachOf(child.Id, parent.Id));
    }

    [DbFact]
    public async Task An_ended_or_future_guardianship_gives_no_access()
    {
        var parent = fx.NewPerson();
        var ended = fx.NewPerson();
        var future = fx.NewPerson();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using (var core = fx.Core())
        {
            core.Guardianships.Add(
                new Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = parent.Id,
                    ChildId = ended.Id,
                    StartsOn = today.AddYears(-10),
                    EndsOn = today.AddDays(-1),
                }
            );
            core.Guardianships.Add(
                new Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = parent.Id,
                    ChildId = future.Id,
                    StartsOn = today.AddDays(5),
                }
            );
            await core.SaveChangesAsync();
        }
        Assert.Equal(Reach.None, await ReachOf(parent.Id, ended.Id));
        Assert.Equal(Reach.None, await ReachOf(parent.Id, future.Id));
    }

    [DbFact]
    public async Task Revoking_a_grant_takes_effect_immediately_and_an_expired_grant_has_no_effect()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        var other = fx.NewPerson();
        AccessGrant grant;
        using (DbFixture.As(owner.Login))
            grant = await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                true,
                null,
                null
            );
        Assert.Equal(Reach.All, await ReachOf(friend.Id, owner.Id));

        using (DbFixture.As(owner.Login))
            await Access.RevokeGrantAsync(await Access.GetCallerAsync(), grant.Id);
        Assert.Equal(Reach.None, await ReachOf(friend.Id, owner.Id));

        using (DbFixture.As(owner.Login))
            await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                owner.Id,
                other.Id,
                false,
                DateTimeOffset.UtcNow.AddMinutes(-1),
                null
            );
        Assert.Equal(Reach.None, await ReachOf(other.Id, owner.Id));
    }

    [DbFact]
    public async Task Only_the_subject_or_a_guardian_can_share_and_a_grantee_cannot_reshare()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        var third = fx.NewPerson();
        using (DbFixture.As(owner.Login))
            await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                true,
                null,
                null
            );

        using (DbFixture.As(friend.Login))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
                await Access.CreateGrantAsync(
                    await Access.GetCallerAsync(),
                    owner.Id,
                    third.Id,
                    true,
                    null,
                    null
                )
            );
        Assert.Equal(Reach.None, await ReachOf(third.Id, owner.Id));
    }

    [DbFact]
    public async Task A_grantee_may_drop_their_own_access_but_a_third_party_may_not_revoke()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        var third = fx.NewPerson();
        AccessGrant grant;
        using (DbFixture.As(owner.Login))
            grant = await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                false,
                null,
                null
            );

        using (DbFixture.As(third.Login))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
                await Access.RevokeGrantAsync(await Access.GetCallerAsync(), grant.Id)
            );
        using (DbFixture.As(friend.Login))
            await Access.RevokeGrantAsync(await Access.GetCallerAsync(), grant.Id);
        Assert.Equal(Reach.None, await ReachOf(friend.Id, owner.Id));
    }

    [DbFact]
    public async Task An_unlinked_login_has_no_person_and_sees_nobody()
    {
        using var _ = DbFixture.As("https://nobody.example/|x|" + Guid.NewGuid().ToString("N"));
        var caller = await Access.GetCallerAsync();
        Assert.Null(caller.PersonId);
        Assert.Empty(await Access.SubjectsAsync(caller));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
            await Access.ResolveAsync("me", "test")
        );
    }

    [DbFact]
    public async Task Naming_someone_who_has_not_shared_is_refused_and_logged()
    {
        var owner = fx.NewPerson();
        var stranger = fx.NewPerson();
        using (DbFixture.As(stranger.Login))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
                await Access.ResolveAsync(owner.Name, "search_health_records")
            );
        await using var core = fx.Core();
        Assert.True(
            await core.AccessLog.AnyAsync(l =>
                l.CallerPersonId == stranger.Id && l.Outcome == "denied"
            )
        );
    }

    [DbFact]
    public async Task Reading_someone_elses_data_is_logged_and_reading_your_own_is_not()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        using (DbFixture.As(friend.Login))
        {
            var caller = await Access.GetCallerAsync();
            await Access.LogReadAsync(caller, owner.Id, "search_health_records", 3);
            await Access.LogReadAsync(caller, friend.Id, "search_health_records", 3);
        }
        await using var core = fx.Core();
        Assert.Equal(1, await core.AccessLog.CountAsync(l => l.CallerPersonId == friend.Id));
    }

    [DbFact]
    public async Task The_audit_tables_are_append_only()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        using (DbFixture.As(owner.Login))
            await Access.CreateGrantAsync(
                await Access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                false,
                null,
                null
            );
        await using var core = fx.Core();
        foreach (
            var sql in new[]
            {
                "update core.grant_event set \"Note\" = 'x'",
                "delete from core.grant_event",
                "truncate core.grant_event",
            }
        )
            await Assert.ThrowsAsync<PostgresException>(async () =>
                await core.Database.ExecuteSqlRawAsync(sql)
            );
    }
}
