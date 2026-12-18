using System.ComponentModel;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Health.Tools;

/// <summary>Local management of read-only grants for a person's own call recordings.</summary>
/// <param name="coreFactory">The household-scoped core database factory.</param>
[McpServerToolType]
public sealed class RecordingShareTools(IDbContextFactory<CoreDbContext> coreFactory)
{
    private const string GrantTool = "share_call_recordings";
    private const string ListTool = "list_call_recording_shares";
    private const string RevokeTool = "revoke_call_recording_share";

    /// <summary>Grants another adult in the household read access to the caller's recordings.</summary>
    /// <param name="with">The recipient's exact household display name.</param>
    /// <param name="confirmedAdult">Whether the caller confirmed the named recipient is an adult and approved the share.</param>
    /// <returns>The grant ID and recipient's display name.</returns>
    [
        McpServerTool(Name = GrantTool),
        Description(
            "LOCAL ONLY. Gives another adult in the household read access to your own call recordings. Ask the owner to confirm the exact recipient, that the recipient is an adult, and that they want to share all their call recordings with that person. Set confirmedAdult to true only after that confirmation."
        )
    ]
    public Task<string> ShareAsync(string with, bool confirmedAdult) =>
        ToolErrors.RunAsync(GrantTool, async () =>
        {
            if (!confirmedAdult || string.IsNullOrWhiteSpace(with))
                throw new ToolException(
                    "Recording share requires the adult recipient's exact household display name and your explicit confirmation. Confirm both, then retry with confirmedAdult set to true."
                );

            await using var core = await coreFactory.CreateDbContextAsync();
            var owner = await CurrentPersonAsync(core);
            var people = await core
                .DataSubjects.AsNoTracking()
                .Where(s => s.HouseholdId == owner.HouseholdId && s.Kind == DataSubjectKind.Person)
                .ToListAsync();
            var matches = people
                .Where(p => p.DisplayName.Equals(with.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count != 1)
                throw new ToolException(
                    "The recording recipient does not match exactly one person in your household. Check the exact display name with your household administrator, then retry."
                );

            var recipient = matches[0];
            if (
                recipient.Id == owner.Id
                || await HouseholdAccess
                    .ActiveGuardianships(core)
                    .AnyAsync(g => g.ChildId == recipient.Id)
            )
                throw new ToolException(
                    "Recording shares require a different adult. The named person is either you or has an active guardian relationship. Confirm a different adult recipient and retry."
                );
            if (
                !await core.PersonAccounts.AnyAsync(a =>
                    a.HouseholdId == owner.HouseholdId && a.PersonId == recipient.Id
                )
            )
                throw new ToolException(
                    "The recording recipient has no linked household login. Ask your household administrator to link their account, then retry."
                );

            await using var transaction = await core.Database.BeginTransactionAsync();
            await LockOwnerAsync(core, owner.Id);
            var now = DateTimeOffset.UtcNow;
            var grant = await GrantsFor(core, owner)
                .FirstOrDefaultAsync(g =>
                    g.SubjectId == owner.Id
                    && g.GranteeId == recipient.Id
                    && g.RevokedAt == null
                    && (g.ExpiresAt == null || g.ExpiresAt > now)
                );
            if (grant is null)
            {
                grant = new AccessGrant
                {
                    HouseholdId = owner.HouseholdId,
                    SubjectId = owner.Id,
                    GranteeId = recipient.Id,
                    Domain = CallRecordingService.Domain,
                    CreatedBy = owner.Id,
                };
                core.AccessGrants.Add(grant);
                AccessService.RecordGrantEvent(core, grant, "created", owner.Id);
                await core.SaveChangesAsync();
            }
            await transaction.CommitAsync();
            return JsonSerializer.Serialize(
                new { shareId = grant.Id, recipient = recipient.DisplayName }
            );
        });

    /// <summary>Lists the active recording shares the caller owns or received.</summary>
    /// <returns>The share ID, owner, recipient, and whether the caller owns the share.</returns>
    [
        McpServerTool(Name = ListTool, ReadOnly = true),
        Description(
            "Lists active call recording shares you created or received. Use the share id for a share you own when you want to revoke it."
        )
    ]
    public Task<string> ListAsync() => ToolErrors.RunAsync(ListTool, async () =>
        {
            await using var core = await coreFactory.CreateDbContextAsync();
            var person = await CurrentPersonAsync(core);
            var now = DateTimeOffset.UtcNow;
            var shares = await (
                from g in GrantsFor(core, person).AsNoTracking()
                join owner in core.DataSubjects on g.SubjectId equals owner.Id
                join recipient in core.DataSubjects on g.GranteeId equals recipient.Id
                where
                    g.RevokedAt == null
                    && (g.ExpiresAt == null || g.ExpiresAt > now)
                    && owner.HouseholdId == person.HouseholdId
                    && recipient.HouseholdId == person.HouseholdId
                orderby g.CreatedAt descending
                select new
                {
                    shareId = g.Id,
                    owner = owner.DisplayName,
                    recipient = recipient.DisplayName,
                    owned = g.SubjectId == person.Id,
                    expiresAt = g.ExpiresAt,
                }
            ).ToListAsync();
            return JsonSerializer.Serialize(new { shares });
        });

    /// <summary>Revokes a recording share created by the caller for their own recordings.</summary>
    /// <param name="shareId">The identifier from <see cref="ListAsync">ListAsync</see>.</param>
    /// <returns>The share identifier and revocation time.</returns>
    [
        McpServerTool(Name = RevokeTool, Destructive = true),
        Description(
            "LOCAL ONLY. Revokes read access granted to another person for your own recordings. Use an owned share id from list_call_recording_shares and ask the owner to confirm before calling."
        )
    ]
    public Task<string> RevokeAsync(string shareId) => ToolErrors.RunAsync(RevokeTool, async () =>
        {
            if (!Guid.TryParse(shareId, out var id))
                throw new ToolException(
                    "The recording share ID must be a GUID. Call list_call_recording_shares and copy an owned share ID, then retry."
                );
            await using var core = await coreFactory.CreateDbContextAsync();
            var owner = await CurrentPersonAsync(core);
            await using var transaction = await core.Database.BeginTransactionAsync();
            await LockOwnerAsync(core, owner.Id);
            var grant = await GrantsFor(core, owner)
                .SingleOrDefaultAsync(g => g.Id == id && g.SubjectId == owner.Id)
                ?? throw new ToolException(
                    "No recording share with that ID is owned by your account. Call list_call_recording_shares and copy an owned share ID, then retry."
                );
            if (grant.RevokedAt is null)
            {
                grant.RevokedAt = DateTimeOffset.UtcNow;
                grant.RevokedBy = owner.Id;
                AccessService.RecordGrantEvent(core, grant, "revoked", owner.Id);
                await core.SaveChangesAsync();
            }
            await transaction.CommitAsync();
            return JsonSerializer.Serialize(new { revoked = grant.Id, at = grant.RevokedAt });
        });

    private static IQueryable<AccessGrant> GrantsFor(CoreDbContext core, DataSubject person) =>
        core.AccessGrants.Where(g =>
            g.Domain == CallRecordingService.Domain
            && g.HouseholdId == person.HouseholdId
            && (g.SubjectId == person.Id || g.GranteeId == person.Id)
        );

    private static async Task<DataSubject> CurrentPersonAsync(CoreDbContext core)
    {
        var caller = await HouseholdAccess.ResolveCallerAsync(core);
        return await core
            .DataSubjects.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == caller.PersonId && s.Kind == DataSubjectKind.Person)
            ?? throw new ToolException(
                "This login is not linked to a household person. Ask a household administrator to link it before managing recording shares."
            );
    }

    // Serialize grant and revoke writes from the same owner so retries never create duplicate grants or events.
    private static Task LockOwnerAsync(CoreDbContext core, Guid ownerId) =>
        core.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM core.data_subject WHERE \"Id\" = {ownerId} FOR NO KEY UPDATE"
        );
}
