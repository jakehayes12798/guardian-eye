using GuardianEye.Core.Auditing;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Data;

/// <summary>The person behind the current login, as recorded in <c>core.person_account</c>.</summary>
/// <param name="Login">The issuer-qualified login, or <c>local</c> for the host's own Lens.</param>
/// <param name="PersonId">The linked person, or null when the login is not linked to anyone.</param>
/// <param name="Name">The linked person's display name, or null when the login is not linked.</param>
public sealed record HouseholdCaller(string Login, Guid? PersonId, string? Name);

/// <summary>
/// The shared rules every Lens uses to identify the caller, decide whether they manage a person, and write the append-only
/// access log (ADR-0017). They live with the core schema so a Lens never keeps its own copy: self and active guardian manage a
/// person, nothing is implied by household membership, and every denial or read of someone else's data is logged.
/// </summary>
public static class HouseholdAccess
{
    /// <summary>Finds the person the current login is linked to.</summary>
    /// <param name="core">The core database context.</param>
    /// <returns>The caller, with a null person when the login is not linked to anyone.</returns>
    public static async Task<HouseholdCaller> ResolveCallerAsync(CoreDbContext core)
    {
        var login = AuditContext.Current.Actor;
        var account = await core
            .PersonAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Login == login);
        if (account is null)
            return new HouseholdCaller(login, null, null);
        var name = await core
            .DataSubjects.Where(s => s.Id == account.PersonId)
            .Select(s => s.DisplayName)
            .FirstAsync();
        return new HouseholdCaller(login, account.PersonId, name);
    }

    /// <summary>Returns the guardianships that are in effect today.</summary>
    /// <param name="core">The core database context.</param>
    /// <returns>A no-tracking query of active guardianships.</returns>
    public static IQueryable<Guardianship> ActiveGuardianships(CoreDbContext core)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return core
            .Guardianships.AsNoTracking()
            .Where(g => g.StartsOn <= today && (g.EndsOn == null || g.EndsOn >= today));
    }

    /// <summary>Decides whether a caller manages a person: they are that person, or an active guardian of them.</summary>
    /// <param name="core">The core database context.</param>
    /// <param name="caller">The calling person.</param>
    /// <param name="subject">The person whose records are being managed.</param>
    /// <returns>True when the caller may manage the subject.</returns>
    public static async Task<bool> CanManageAsync(CoreDbContext core, Guid caller, Guid subject)
    {
        if (caller == subject)
            return true;
        return await ActiveGuardianships(core)
            .AnyAsync(g => g.GuardianId == caller && g.ChildId == subject);
    }

    /// <summary>Appends one row to the access log for a read of someone's data or a refused attempt.</summary>
    /// <param name="core">The core database context to write through.</param>
    /// <param name="caller">The caller.</param>
    /// <param name="subjectId">The person or pet the call was about, if known.</param>
    /// <param name="domain">The access domain, such as <c>health</c> or <c>recordings</c>.</param>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="outcome">The outcome, such as <c>allowed</c> or <c>denied</c>.</param>
    /// <param name="count">How many records the call returned.</param>
    /// <returns>A task that completes when the row is saved.</returns>
    public static async Task WriteAccessLogAsync(
        CoreDbContext core,
        HouseholdCaller caller,
        Guid? subjectId,
        string domain,
        string tool,
        string outcome,
        int count
    )
    {
        var id = AuditContext.Current;
        core.AccessLog.Add(
            new AccessLogEntry
            {
                CallerPersonId = caller.PersonId,
                Actor = caller.Login,
                SubjectId = subjectId,
                Domain = domain,
                Tool = tool,
                Outcome = outcome,
                Count = count,
                Origin = id.Origin,
                RequestId = id.RequestId,
            }
        );
        await core.SaveChangesAsync();
    }
}
