using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>Maps pet records to shared sourced claims and keeps those claims current through edits.</summary>
internal static class PetFactClaims
{
    internal static async Task AssertAsync(
        CoreDbContext core,
        Guid householdId,
        Guid petId,
        Guid recordId,
        object value,
        Guid? sourceDocumentId = null,
        string? sourceKind = null
    )
    {
        var kind = value switch
        {
            Visit => "visit",
            Vaccination => "vaccination",
            Medication => "medication",
            Condition => "condition",
            Measurement => "measurement",
            _ => "profile",
        };
        var factKey = FactKey(value, kind, recordId);
        var claimSourceKind = sourceKind ?? (sourceDocumentId is null ? "user" : "document");
        await FactClaims.AssertAsync(
            core,
            householdId,
            petId,
            "pets",
            factKey,
            JsonSerializer.Serialize(value),
            claimSourceKind,
            $"{claimSourceKind}:{sourceDocumentId?.ToString("N") ?? "household"}:{recordId:N}",
            sourceDocumentId: sourceDocumentId
        );
    }

    internal static async Task CorrectAsync(
        CoreDbContext core,
        Guid petId,
        Guid recordId,
        object value,
        Guid? sourceDocumentId = null
    )
    {
        var subject = await core.DataSubjects.FirstAsync(s => s.Id == petId);
        var suffix = $":{recordId:N}";
        var current = await core.FactClaims.FirstOrDefaultAsync(c =>
            c.SubjectId == petId && c.Lens == "pets" && c.IsEffective && c.Source.EndsWith(suffix)
        );
        var factKey = current is not null
            ? current.FactKey
            : FactKey(
                value,
                value switch
                {
                    Visit => "visit",
                    Vaccination => "vaccination",
                    Medication => "medication",
                    Condition => "condition",
                    Measurement => "measurement",
                    _ => "profile",
                },
                recordId
            );
        await FactClaims.AssertAsync(
            core,
            subject.HouseholdId,
            petId,
            "pets",
            factKey,
            JsonSerializer.Serialize(value),
            "user",
            $"user:correction:{Guid.NewGuid():N}:{recordId:N}",
            claimType: "correction",
            sourceDocumentId: sourceDocumentId
        );
    }

    internal static async Task StopAsync(CoreDbContext core, Guid petId, Guid recordId)
    {
        var current = await core.FactClaims.FirstOrDefaultAsync(c =>
            c.SubjectId == petId
            && c.Lens == "pets"
            && c.IsEffective
            && c.Source.EndsWith($":{recordId:N}")
        );
        if (current is not null)
            await FactClaims.StopClaimAsync(
                core,
                current.Id,
                $"user:delete:{Guid.NewGuid():N}:{recordId:N}"
            );
    }

    private static string FactKey(object value, string kind, Guid recordId) =>
        value switch
        {
            Visit visit => $"visit:{visit.Date:yyyy-MM-dd}",
            Vaccination vaccination =>
                $"vaccination:{vaccination.Vaccine.Trim().ToLowerInvariant()}:{vaccination.AdministeredOn:yyyy-MM-dd}",
            Medication medication =>
                $"medication:{medication.Name.Trim().ToLowerInvariant()}:{medication.StartedOn:yyyy-MM-dd}",
            Condition condition => $"condition:{condition.Name.Trim().ToLowerInvariant()}",
            Measurement measurement =>
                $"measurement:{measurement.Kind.Trim().ToLowerInvariant()}:{measurement.ObservedOn:yyyy-MM-dd}",
            _ => $"{kind}:{recordId:N}",
        };
}
