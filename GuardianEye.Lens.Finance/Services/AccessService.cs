using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>How much of a person's accounts a caller may see (ADR-0017).</summary>
public enum Reach
{
    None = 0,
    Standard = 1,
    All = 2,
}

public sealed record Caller(string Login, Guid? PersonId, string? Name);

public sealed record AccessibleSubject(Guid Id, string Name, string Relationship, Reach Reach);

/// <summary>
/// The single place finance authorization is decided: self, active guardian, or an active grant with
/// <c>Domain = "finance"</c> (ADR-0017 already names this domain as the planned second user of <c>core.access_grant</c>).
/// Never reversed, never transitive, never implied by household membership. Reads of someone else's data and every
/// denial are written to the append-only <c>core.access_log</c>. Mirrors Health's <c>AccessService</c>; kept as its own
/// copy per ADR-0004 (no shared cross-domain interface) rather than a generalized base class.
/// </summary>
public class AccessService(IDbContextFactory<CoreDbContext> coreFactory)
{
    public const string Domain = "finance";
    private const string NoAccess =
        "The supplied person is not available for this Finance request. Check list_finance_shares and use one of its personId values.";

    public async Task<Caller> GetCallerAsync()
    {
        var login = AuditContext.Current.Actor;
        await using var core = await coreFactory.CreateDbContextAsync();
        var account = await core
            .PersonAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Login == login);
        if (account is null)
            return new Caller(login, null, null);
        var name = await core
            .DataSubjects.Where(s => s.Id == account.PersonId)
            .Select(s => s.DisplayName)
            .FirstAsync();
        return new Caller(login, account.PersonId, name);
    }

    public async Task<Guid> HouseholdIdAsync()
    {
        await using var core = await coreFactory.CreateDbContextAsync();
        return await core.Households.Select(h => h.Id).FirstAsync();
    }

    public static async Task<Reach> ReachAsync(CoreDbContext core, Guid caller, Guid subject)
    {
        if (caller == subject)
            return Reach.All;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var guardian = await core.Guardianships.AnyAsync(g =>
            g.GuardianId == caller
            && g.ChildId == subject
            && g.StartsOn <= today
            && (g.EndsOn == null || g.EndsOn >= today)
        );
        if (guardian)
            return Reach.All;
        var now = DateTimeOffset.UtcNow;
        var grants = await core
            .AccessGrants.AsNoTracking()
            .Where(g => g.SubjectId == subject && g.GranteeId == caller && g.Domain == Domain)
            .ToListAsync();
        var active = grants.Where(g => g.IsActive(now)).ToList();
        if (active.Count == 0)
            return Reach.None;
        return active.Any(g => g.IncludesSensitive) ? Reach.All : Reach.Standard;
    }

    public async Task<List<AccessibleSubject>> SubjectsAsync(Caller caller)
    {
        if (caller.PersonId is not { } me)
            return [];
        await using var core = await coreFactory.CreateDbContextAsync();
        var people = await core
            .DataSubjects.AsNoTracking()
            .Where(s => s.Kind == DataSubjectKind.Person)
            .OrderBy(s => s.DisplayName)
            .ToListAsync();
        var result = new List<AccessibleSubject>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var p in people)
        {
            var reach = await ReachAsync(core, me, p.Id);
            if (reach == Reach.None)
                continue;
            var relationship =
                p.Id == me ? "you"
                : await core.Guardianships.AnyAsync(g =>
                    g.GuardianId == me
                    && g.ChildId == p.Id
                    && g.StartsOn <= today
                    && (g.EndsOn == null || g.EndsOn >= today)
                )
                    ? "your child (guardian)"
                : "shared with you";
            result.Add(new AccessibleSubject(p.Id, p.DisplayName, relationship, reach));
        }
        return result;
    }

    /// <summary>Resolves the caller or an accessible subject by stable id or unambiguous name and logs denied lookups.</summary>
    /// <param name="person">Null, <c>me</c>, a stable person id, or an exact name or unambiguous name prefix.</param>
    /// <param name="tool">The Finance tool name recorded in the access log.</param>
    /// <returns>The authorized subject and caller.</returns>
    /// <exception cref="ArgumentException">When a name prefix matches multiple accessible people; use a stable person id.</exception>
    /// <exception cref="UnauthorizedAccessException">When the login is not linked to a person or the requested subject is inaccessible.</exception>
    public async Task<(AccessibleSubject Subject, Caller Caller)> ResolveAsync(
        string? person,
        string tool
    )
    {
        var caller = await GetCallerAsync();
        var wanted =
            string.IsNullOrWhiteSpace(person)
            || person.Trim().Equals("me", StringComparison.OrdinalIgnoreCase)
                ? null
                : person.Trim();
        var visible = await SubjectsAsync(caller);
        AccessibleSubject? match = null;
        if (wanted is null)
        {
            match = visible.FirstOrDefault(s => s.Id == caller.PersonId);
        }
        else if (Guid.TryParse(wanted, out var subjectId))
        {
            match = visible.SingleOrDefault(s => s.Id == subjectId);
        }
        else
        {
            var exact = visible
                .Where(s => s.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var candidates =
                exact.Count > 0
                    ? exact
                    : visible
                        .Where(s => s.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase))
                        .ToList();
            if (candidates.Count > 1)
            {
                await LogAsync(caller, null, tool, "denied", 0);
                throw new ArgumentException(
                    "The supplied person name matches more than one person you can access. Use the intended person's personId from list_finance_shares."
                );
            }
            match = candidates.SingleOrDefault();
        }
        if (match is null)
        {
            // Record the refused attempt against the person who was named (if there is one), so they can see it in their
            // own access log. The caller is told nothing about whether that person exists.
            Guid? target = null;
            if (wanted is not null)
            {
                await using var core = await coreFactory.CreateDbContextAsync();
                if (Guid.TryParse(wanted, out var subjectId))
                {
                    target = await core
                        .DataSubjects.AsNoTracking()
                        .Where(s => s.Id == subjectId && s.Kind == DataSubjectKind.Person)
                        .Select(s => (Guid?)s.Id)
                        .SingleOrDefaultAsync();
                }
                else
                {
                    var people = await core
                        .DataSubjects.AsNoTracking()
                        .Where(s => s.Kind == DataSubjectKind.Person)
                        .ToListAsync();
                    var exact = people
                        .Where(s =>
                            s.DisplayName.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                        )
                        .ToList();
                    target = exact.Count == 1 ? exact[0].Id : null;
                }
            }
            await LogAsync(caller, target, tool, "denied", 0);
            throw new UnauthorizedAccessException(
                wanted is null
                    ? "This login is not linked to a person, so it has no finance records. Link the login to a household person before using Finance tools."
                    : NoAccess
            );
        }
        return (match, caller);
    }

    /// <summary>Records a read of someone else's data. Reading your own data is not logged.</summary>
    public async Task LogReadAsync(Caller caller, Guid subjectId, string tool, int count)
    {
        if (caller.PersonId == subjectId)
            return;
        await LogAsync(caller, subjectId, tool, "allowed", count);
    }

    public async Task LogAsync(
        Caller caller,
        Guid? subjectId,
        string tool,
        string outcome,
        int count
    )
    {
        var id = AuditContext.Current;
        await using var core = await coreFactory.CreateDbContextAsync();
        core.AccessLog.Add(
            new AccessLogEntry
            {
                CallerPersonId = caller.PersonId,
                Actor = caller.Login,
                SubjectId = subjectId,
                Domain = Domain,
                Tool = tool,
                Outcome = outcome,
                Count = count,
                Origin = id.Origin,
                RequestId = id.RequestId,
            }
        );
        await core.SaveChangesAsync();
    }

    public static async Task<bool> CanManageAsync(CoreDbContext core, Guid caller, Guid subject)
    {
        if (caller == subject)
            return true;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await core.Guardianships.AnyAsync(g =>
            g.GuardianId == caller
            && g.ChildId == subject
            && g.StartsOn <= today
            && (g.EndsOn == null || g.EndsOn >= today)
        );
    }
}
