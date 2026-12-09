using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Health.Services;

/// <summary>How much of a person's records a caller may see (ADR-0017).</summary>
public enum Reach
{
    None = 0,
    Standard = 1,
    All = 2,
}

public sealed record Caller(string Login, Guid? PersonId, string? Name);

public sealed record AccessibleSubject(Guid Id, string Name, string Relationship, Reach Reach);

/// <summary>
/// The single place health authorization is decided: self, active guardian, or an active grant. Never reversed,
/// never transitive, never implied by household membership. Reads of someone else's data and every denial are
/// written to the append-only <c>core.access_log</c>.
/// </summary>
public class AccessService(IDbContextFactory<CoreDbContext> coreFactory)
{
    public const string Domain = "health";
    private const string NoAccess = "You do not have access to that person's health records.";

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

    /// <summary>Resolves "me", null, or a person's name to a subject the caller may read. Denials are logged.</summary>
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
        AccessibleSubject? match = wanted is null
            ? visible.FirstOrDefault(s => s.Id == caller.PersonId)
            : visible.FirstOrDefault(s => s.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? visible.SingleOrDefault(s =>
                    s.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
                );
        if (match is null)
        {
            // Record the refused attempt against the person who was named (if there is one), so they can see it in their
            // own access log. The caller is told nothing about whether that person exists.
            Guid? target = null;
            if (wanted is not null)
            {
                await using var core = await coreFactory.CreateDbContextAsync();
                var people = await core
                    .DataSubjects.AsNoTracking()
                    .Where(s => s.Kind == DataSubjectKind.Person)
                    .ToListAsync();
                target = (
                    people.FirstOrDefault(s =>
                        s.DisplayName.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                    )
                    ?? people.FirstOrDefault(s =>
                        s.DisplayName.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
                    )
                )?.Id;
            }
            await LogAsync(caller, target, tool, "denied", 0);
            throw new UnauthorizedAccessException(
                wanted is null
                    ? "This login is not linked to a person, so it has no health records."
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

    // --== Grants ==-- //

    public async Task<AccessGrant> CreateGrantAsync(
        Caller caller,
        Guid subjectId,
        Guid granteeId,
        bool includeSensitive,
        DateTimeOffset? expiresAt,
        string? note
    )
    {
        if (caller.PersonId is not { } me)
            throw new UnauthorizedAccessException("This login is not linked to a person.");
        if (granteeId == subjectId)
            throw new ArgumentException("A person already has access to their own records.");
        await using var core = await coreFactory.CreateDbContextAsync();
        if (!await CanManageAsync(core, me, subjectId))
            throw new UnauthorizedAccessException(
                "Only a person, or their guardian, can share that person's records."
            );
        var id = AuditContext.Current;
        var grant = new AccessGrant
        {
            HouseholdId = await core.Households.Select(h => h.Id).FirstAsync(),
            SubjectId = subjectId,
            GranteeId = granteeId,
            Domain = Domain,
            IncludesSensitive = includeSensitive,
            CreatedBy = me,
            ExpiresAt = expiresAt,
            Note = note,
        };
        core.AccessGrants.Add(grant);
        core.GrantEvents.Add(Event(grant, "created", me, id));
        await core.SaveChangesAsync();
        return grant;
    }

    /// <summary>Revokes a grant. Allowed to the subject, an active guardian of the subject, or the grantee.</summary>
    public async Task<AccessGrant> RevokeGrantAsync(Caller caller, Guid grantId)
    {
        if (caller.PersonId is not { } me)
            throw new UnauthorizedAccessException("This login is not linked to a person.");
        await using var core = await coreFactory.CreateDbContextAsync();
        var grant =
            await core.AccessGrants.FirstOrDefaultAsync(g => g.Id == grantId && g.Domain == Domain)
            ?? throw new InvalidOperationException("No such share.");
        if (grant.GranteeId != me && !await CanManageAsync(core, me, grant.SubjectId))
            throw new UnauthorizedAccessException("You cannot change that share.");
        if (grant.RevokedAt is not null)
            return grant;
        grant.RevokedAt = DateTimeOffset.UtcNow;
        grant.RevokedBy = me;
        core.GrantEvents.Add(Event(grant, "revoked", me, AuditContext.Current));
        await core.SaveChangesAsync();
        return grant;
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

    private static GrantEvent Event(
        AccessGrant g,
        string action,
        Guid actor,
        AuditContext.Identity id
    ) =>
        new()
        {
            GrantId = g.Id,
            Action = action,
            SubjectId = g.SubjectId,
            GranteeId = g.GranteeId,
            Domain = g.Domain,
            IncludesSensitive = g.IncludesSensitive,
            ActorPersonId = actor,
            Actor = id.Actor,
            Origin = id.Origin,
            RequestId = id.RequestId,
            Note = g.Note,
        };
}
