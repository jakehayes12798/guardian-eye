using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Lens.Pets.Models;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>The one place a Pets Lens change is written to <c>pets.change_log</c>, so every writer records the actor, origin and request id the same way.</summary>
internal static class PetAudit
{
    /// <summary>Adds an audit row for the current caller to the context; the caller saves it with the change it describes.</summary>
    /// <param name="db">The pets context that will save the change.</param>
    /// <param name="action">What happened, such as <c>create</c>, <c>update</c>, <c>approve</c> or <c>reject</c> (at most 20 characters).</param>
    /// <param name="kind">The kind of record the change is about (at most 30 characters).</param>
    /// <param name="recordId">The id of the record that changed.</param>
    /// <param name="petId">The pet the record belongs to, if any.</param>
    /// <param name="before">The record before the change, serialized as JSON.</param>
    /// <param name="after">The record after the change, serialized as JSON; <see langword="null"/> for a deletion.</param>
    internal static void Add(
        PetsDbContext db,
        string action,
        string kind,
        Guid recordId,
        Guid? petId,
        object before,
        object? after
    )
    {
        var identity = AuditContext.Current;
        db.ChangeLog.Add(
            new ChangeLogEntry
            {
                Action = action,
                Kind = kind,
                RecordId = recordId,
                PetId = petId,
                Before = JsonSerializer.Serialize(before),
                After = after is null ? null : JsonSerializer.Serialize(after),
                Actor = identity.Actor,
                Origin = identity.Origin,
                RequestId = identity.RequestId,
            }
        );
    }
}
