using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Data;

/// <summary>
/// Defines and maintains the people of the household: who they are, what they are called, which logins are theirs and who is
/// guardian of whom (ADR-0007, ADR-0017). It lives with the core schema so every Lens and any administrative tool share one
/// definition. A person is identified by id everywhere, so a rename never touches the records that belong to them.
/// </summary>
public sealed class HouseholdPeople(CoreDbContext db)
{
    /// <summary>Adds a person to the household. Returns null (and changes nothing) when someone already has that name.</summary>
    public async Task<DataSubject?> AddPersonAsync(string name, CancellationToken ct = default)
    {
        name = RequireName(name);
        if (
            await db.DataSubjects.AnyAsync(
                s => s.Kind == DataSubjectKind.Person && s.DisplayName == name,
                ct
            )
        )
            return null;
        var person = new DataSubject
        {
            HouseholdId = await HouseholdIdAsync(ct),
            Kind = DataSubjectKind.Person,
            DisplayName = name,
        };
        db.DataSubjects.Add(person);
        await db.SaveChangesAsync(ct);
        return person;
    }

    /// <summary>Changes how a person is named. Refuses a name another person already has.</summary>
    public async Task<DataSubject> RenamePersonAsync(
        string currentName,
        string newName,
        CancellationToken ct = default
    )
    {
        newName = RequireName(newName);
        var person = await FindPersonAsync(currentName, ct);
        if (
            await db.DataSubjects.AnyAsync(
                s =>
                    s.Kind == DataSubjectKind.Person
                    && s.DisplayName == newName
                    && s.Id != person.Id,
                ct
            )
        )
            throw new InvalidOperationException(
                $"'{newName}' is already another person in this household."
            );
        person.DisplayName = newName;
        await db.SaveChangesAsync(ct);
        return person;
    }

    /// <summary>Links a login (issuer|sub, or "local") to a person. Linking the same login to the same person again does nothing.</summary>
    public async Task<DataSubject> LinkAccountAsync(
        string login,
        string personName,
        CancellationToken ct = default
    )
    {
        var person = await FindPersonAsync(personName, ct);
        var householdId = await HouseholdIdAsync(ct);
        var existing = await db.PersonAccounts.FirstOrDefaultAsync(
            a => a.HouseholdId == householdId && a.Login == login,
            ct
        );
        if (existing is not null && existing.PersonId != person.Id)
            throw new InvalidOperationException(
                "That login is already linked to a different person. Remove the link in the database first if that is intended."
            );
        if (existing is null)
            db.PersonAccounts.Add(
                new PersonAccount
                {
                    HouseholdId = householdId,
                    Login = login,
                    PersonId = person.Id,
                }
            );
        await db.SaveChangesAsync(ct);
        return person;
    }

    /// <summary>Records an active guardianship starting today.</summary>
    public async Task<(DataSubject Guardian, DataSubject Child)> AddGuardianAsync(
        string guardianName,
        string childName,
        CancellationToken ct = default
    )
    {
        var guardian = await FindPersonAsync(guardianName, ct);
        var child = await FindPersonAsync(childName, ct);
        db.Guardianships.Add(
            new Guardianship
            {
                HouseholdId = await HouseholdIdAsync(ct),
                GuardianId = guardian.Id,
                ChildId = child.Id,
                StartsOn = DateOnly.FromDateTime(DateTime.UtcNow),
            }
        );
        await db.SaveChangesAsync(ct);
        return (guardian, child);
    }

    private async Task<DataSubject> FindPersonAsync(string name, CancellationToken ct) =>
        await db.DataSubjects.FirstOrDefaultAsync(
            s => s.Kind == DataSubjectKind.Person && s.DisplayName == name,
            ct
        )
        ?? throw new InvalidOperationException(
            $"No person named '{name}'. Add them first with --add-person."
        );

    private Task<Guid> HouseholdIdAsync(CancellationToken ct) =>
        db.Households.Select(h => h.Id).FirstAsync(ct);

    private static string RequireName(string name) =>
        name?.Trim() is { Length: > 0 } n ? n : throw new ArgumentException("A name is required.");
}
