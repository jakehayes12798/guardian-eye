using GuardianEye.Data;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>The household's people, defined in core. Fixtures are synthetic names.</summary>
[Collection("db")]
public class HouseholdPeopleTests(DbFixture fx)
{
    private static string Unique(string p) => p + "-" + Guid.NewGuid().ToString("N")[..8];

    [DbFact]
    public async Task Renaming_keeps_the_person_their_login_and_their_records()
    {
        var who = fx.NewPerson();
        var newName = Unique("Renamed");
        await using var core = fx.Core();

        var renamed = await new HouseholdPeople(core).RenamePersonAsync(who.Name, newName);

        Assert.Equal(who.Id, renamed.Id);
        await using var check = fx.Core();
        Assert.Equal(
            newName,
            (await check.DataSubjects.AsNoTracking().SingleAsync(s => s.Id == who.Id)).DisplayName
        );
        Assert.Equal(
            who.Id,
            (
                await check.PersonAccounts.AsNoTracking().SingleAsync(a => a.Login == who.Login)
            ).PersonId
        );
    }

    [DbFact]
    public async Task Renaming_to_another_persons_name_or_from_an_unknown_name_is_refused()
    {
        var a = fx.NewPerson();
        var b = fx.NewPerson();
        await using var core = fx.Core();
        var people = new HouseholdPeople(core);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            people.RenamePersonAsync(a.Name, b.Name)
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            people.RenamePersonAsync(Unique("Nobody"), Unique("X"))
        );
        await Assert.ThrowsAsync<ArgumentException>(() => people.RenamePersonAsync(a.Name, "   "));
        await using var check = fx.Core();
        Assert.Equal(
            a.Name,
            (await check.DataSubjects.AsNoTracking().SingleAsync(s => s.Id == a.Id)).DisplayName
        );
    }

    [DbFact]
    public async Task Adding_a_person_twice_adds_them_once()
    {
        var name = Unique("New");
        await using var core = fx.Core();
        var people = new HouseholdPeople(core);

        Assert.NotNull(await people.AddPersonAsync(name));
        Assert.Null(await people.AddPersonAsync(name));
        await using var check = fx.Core();
        Assert.Equal(
            1,
            await check.DataSubjects.CountAsync(s =>
                s.Kind == DataSubjectKind.Person && s.DisplayName == name
            )
        );
    }

    [DbFact]
    public async Task A_login_links_to_one_person_only_and_a_guardianship_records_the_pair()
    {
        var parent = fx.NewPerson();
        var child = fx.NewPerson();
        var login = "https://test.example/|test|" + Guid.NewGuid().ToString("N")[..8];
        await using var core = fx.Core();
        var people = new HouseholdPeople(core);

        await people.LinkAccountAsync(login, parent.Name);
        await people.LinkAccountAsync(login, parent.Name); // the same link again is harmless
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            people.LinkAccountAsync(login, child.Name)
        );
        var (g, c) = await people.AddGuardianAsync(parent.Name, child.Name);

        Assert.Equal((parent.Id, child.Id), (g.Id, c.Id));
        await using var check = fx.Core();
        Assert.Equal(1, await check.PersonAccounts.CountAsync(a => a.Login == login));
        Assert.Equal(
            1,
            await check.Guardianships.CountAsync(x =>
                x.GuardianId == parent.Id && x.ChildId == child.Id
            )
        );
    }
}
