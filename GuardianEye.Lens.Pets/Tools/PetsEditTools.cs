using System.ComponentModel;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Pets.Tools;

/// <summary>
/// Correction tools: edit or delete a single record. These run only on the local (stdio) Lens; the remote gateway's
/// allow-list does not include them. Every change is written to pets.change_log with the record's before/after JSON,
/// so a mistaken edit or deletion can be reconstructed. Parameters left out are unchanged; pass "" to clear a text or date field.
/// </summary>
public partial class PetsTools
{
    private static string? S(string? current, string? v) =>
        v is null ? current
        : v.Length == 0 ? null
        : v;

    private static DateOnly? Dt(DateOnly? current, string? v) => v is null ? current : D(v);

    private static Guid? Gd(Guid? current, string? v) => v is null ? current : G(v);

    // The edit tools' Log is the same audit write as the create tools' Audit (actor, origin and request id included).
    private static void Log(
        PetsDbContext db,
        string action,
        string kind,
        Guid recordId,
        Guid? petId,
        object before,
        object? after
    ) => Audit(db, action, kind, recordId, petId, before, after);

    private async Task CorrectPetFactAsync(
        Guid petId,
        Guid recordId,
        object value,
        Guid? sourceDocumentId
    )
    {
        await using var core = await coreFactory.CreateDbContextAsync();
        await PetFactClaims.CorrectAsync(core, petId, recordId, value, sourceDocumentId);
    }

    private async Task StopPetFactAsync(Guid petId, Guid recordId)
    {
        await using var core = await coreFactory.CreateDbContextAsync();
        await PetFactClaims.StopAsync(core, petId, recordId);
    }

    private static async Task<T> Find<T>(DbSet<T> set, Guid id, string kind)
        where T : class =>
        await set.FindAsync(id) ?? throw new ToolException($"No {kind} with id {id}.");

    [
        McpServerTool(Name = "update_visit"),
        Description(
            "Corrects a vet visit by id (from get_pet_record). Only the fields you pass change; pass \"\" to clear one. Logged in the change log."
        )
    ]
    public Task<string> UpdateVisit(
        string id,
        [Description("yyyy-MM-dd")] string? date = null,
        string? clinic = null,
        string? veterinarian = null,
        string? reason = null,
        string? summary = null,
        decimal? cost = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("update_visit", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var v = await Find(db.Visits, G(id)!.Value, "visit");
            var before = Ser(v);
            if (date is not null)
                v.Date = D(date) ?? throw new ArgumentException("A visit needs a date.");
            v.Clinic = S(v.Clinic, clinic);
            v.Veterinarian = S(v.Veterinarian, veterinarian);
            v.Reason = S(v.Reason, reason);
            v.Summary = S(v.Summary, summary);
            v.Cost = cost ?? v.Cost;
            v.SourceDocumentId = Gd(v.SourceDocumentId, sourceDocumentId);
            Log(
                db,
                "update",
                "visit",
                v.Id,
                v.PetId,
                System.Text.Json.JsonDocument.Parse(before).RootElement,
                v
            );
            await db.SaveChangesAsync();
            await CorrectPetFactAsync(v.PetId, v.Id, v, v.SourceDocumentId);
            return Ser(new { updated = v.Id });
        });

    [
        McpServerTool(Name = "update_vaccination"),
        Description(
            "Corrects a vaccination by id. Only the fields you pass change; pass \"\" to clear one. Logged in the change log."
        )
    ]
    public Task<string> UpdateVaccination(
        string id,
        string? vaccine = null,
        [Description("yyyy-MM-dd")] string? administeredOn = null,
        string? nextDueOn = null,
        string? lotNumber = null,
        string? manufacturer = null,
        string? visitId = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("update_vaccination", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var v = await Find(db.Vaccinations, G(id)!.Value, "vaccination");
            var before = System.Text.Json.JsonDocument.Parse(Ser(v)).RootElement;
            if (!string.IsNullOrWhiteSpace(vaccine))
                v.Vaccine = vaccine;
            if (administeredOn is not null)
                v.AdministeredOn = D(administeredOn)
                    ?? throw new ArgumentException("A vaccination needs a date.");
            v.NextDueOn = Dt(v.NextDueOn, nextDueOn);
            v.LotNumber = S(v.LotNumber, lotNumber);
            v.Manufacturer = S(v.Manufacturer, manufacturer);
            v.VisitId = Gd(v.VisitId, visitId);
            v.SourceDocumentId = Gd(v.SourceDocumentId, sourceDocumentId);
            Log(db, "update", "vaccination", v.Id, v.PetId, before, v);
            await db.SaveChangesAsync();
            await CorrectPetFactAsync(v.PetId, v.Id, v, v.SourceDocumentId);
            return Ser(new { updated = v.Id });
        });

    [
        McpServerTool(Name = "update_medication"),
        Description(
            "Corrects a medication by id; also use it to set endedOn when a course finishes and nextDueOn when a review or renewal is due. Pass \"\" to clear a field. Logged in the change log."
        )
    ]
    /// <summary>Corrects a medication's recorded fields, including its review or renewal due date.</summary>
    /// <param name="id">The medication identifier.</param>
    /// <param name="name">The medication name.</param>
    /// <param name="dose">The recorded dose.</param>
    /// <param name="route">The recorded route.</param>
    /// <param name="frequency">The recorded frequency.</param>
    /// <param name="startedOn">The start date in yyyy-MM-dd format.</param>
    /// <param name="endedOn">The end date in yyyy-MM-dd format.</param>
    /// <param name="nextDueOn">The review or renewal date in yyyy-MM-dd format.</param>
    /// <param name="reason">The recorded reason.</param>
    /// <param name="sourceDocumentId">The source document identifier.</param>
    /// <returns>The updated medication identifier.</returns>
    public Task<string> UpdateMedication(
        string id,
        string? name = null,
        string? dose = null,
        string? route = null,
        string? frequency = null,
        string? startedOn = null,
        string? endedOn = null,
        string? nextDueOn = null,
        string? reason = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("update_medication", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var m = await Find(db.Medications, G(id)!.Value, "medication");
            var before = System.Text.Json.JsonDocument.Parse(Ser(m)).RootElement;
            if (!string.IsNullOrWhiteSpace(name))
                m.Name = name;
            m.Dose = S(m.Dose, dose);
            m.Route = S(m.Route, route);
            m.Frequency = S(m.Frequency, frequency);
            m.Reason = S(m.Reason, reason);
            m.StartedOn = Dt(m.StartedOn, startedOn);
            m.EndedOn = Dt(m.EndedOn, endedOn);
            m.NextDueOn = Dt(m.NextDueOn, nextDueOn);
            m.SourceDocumentId = Gd(m.SourceDocumentId, sourceDocumentId);
            Log(db, "update", "medication", m.Id, m.PetId, before, m);
            await db.SaveChangesAsync();
            await CorrectPetFactAsync(m.PetId, m.Id, m, m.SourceDocumentId);
            return Ser(new { updated = m.Id });
        });

    [
        McpServerTool(Name = "update_condition"),
        Description(
            "Corrects a condition by id; also use it to mark one Resolved (status plus resolvedOn). Status is Active, Chronic, or Resolved. Pass \"\" to clear a field. Logged in the change log."
        )
    ]
    public Task<string> UpdateCondition(
        string id,
        string? name = null,
        string? status = null,
        string? onsetOn = null,
        string? resolvedOn = null,
        string? notes = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("update_condition", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var c = await Find(db.Conditions, G(id)!.Value, "condition");
            var before = System.Text.Json.JsonDocument.Parse(Ser(c)).RootElement;
            if (!string.IsNullOrWhiteSpace(name))
                c.Name = name;
            if (status is not null)
                c.Status = status is "Active" or "Chronic" or "Resolved"
                    ? status
                    : throw new ArgumentException("status must be Active, Chronic, or Resolved.");
            c.OnsetOn = Dt(c.OnsetOn, onsetOn);
            c.ResolvedOn = Dt(c.ResolvedOn, resolvedOn);
            c.Notes = S(c.Notes, notes);
            c.SourceDocumentId = Gd(c.SourceDocumentId, sourceDocumentId);
            Log(db, "update", "condition", c.Id, c.PetId, before, c);
            await db.SaveChangesAsync();
            await CorrectPetFactAsync(c.PetId, c.Id, c, c.SourceDocumentId);
            return Ser(new { updated = c.Id });
        });

    [
        McpServerTool(Name = "update_measurement"),
        Description(
            "Corrects a measurement by id. Only the fields you pass change; pass \"\" to clear a text field. Logged in the change log."
        )
    ]
    public Task<string> UpdateMeasurement(
        string id,
        string? kind = null,
        decimal? value = null,
        [Description("yyyy-MM-dd")] string? observedOn = null,
        string? unit = null,
        string? referenceRange = null,
        string? code = null,
        string? visitId = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("update_measurement", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var m = await Find(db.Measurements, G(id)!.Value, "measurement");
            var before = System.Text.Json.JsonDocument.Parse(Ser(m)).RootElement;
            if (!string.IsNullOrWhiteSpace(kind))
                m.Kind = kind;
            if (value is not null)
                m.Value = value.Value;
            if (observedOn is not null)
                m.ObservedOn = D(observedOn)
                    ?? throw new ArgumentException("A measurement needs a date.");
            m.Unit = S(m.Unit, unit);
            m.ReferenceRange = S(m.ReferenceRange, referenceRange);
            m.Code = S(m.Code, code);
            m.VisitId = Gd(m.VisitId, visitId);
            m.SourceDocumentId = Gd(m.SourceDocumentId, sourceDocumentId);
            Log(db, "update", "measurement", m.Id, m.PetId, before, m);
            await db.SaveChangesAsync();
            await CorrectPetFactAsync(m.PetId, m.Id, m, m.SourceDocumentId);
            return Ser(new { updated = m.Id });
        });

    [
        McpServerTool(Name = "delete_record", Destructive = true),
        Description(
            "Deletes ONE record by id: kind is visit, vaccination, medication, condition or measurement. Deleting a visit keeps its vaccinations and measurements but unlinks them. The deleted record is saved in the change log. Never deletes pets or documents. Confirm with the user before calling."
        )
    ]
    public Task<string> DeleteRecord(
        [Description("visit, vaccination, medication, condition or measurement")] string kind,
        string id
    ) => ToolErrors.RunAsync("delete_record", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var rid = G(id)!.Value;
            object entity;
            Guid petId;
            switch (kind.Trim().ToLower())
            {
                case "visit":
                {
                    var r = await Find(db.Visits, rid, "visit");
                    entity = r;
                    petId = r.PetId;
                    db.Visits.Remove(r);
                    break;
                }
                case "vaccination":
                {
                    var r = await Find(db.Vaccinations, rid, "vaccination");
                    entity = r;
                    petId = r.PetId;
                    db.Vaccinations.Remove(r);
                    break;
                }
                case "medication":
                {
                    var r = await Find(db.Medications, rid, "medication");
                    entity = r;
                    petId = r.PetId;
                    db.Medications.Remove(r);
                    break;
                }
                case "condition":
                {
                    var r = await Find(db.Conditions, rid, "condition");
                    entity = r;
                    petId = r.PetId;
                    db.Conditions.Remove(r);
                    break;
                }
                case "measurement":
                {
                    var r = await Find(db.Measurements, rid, "measurement");
                    entity = r;
                    petId = r.PetId;
                    db.Measurements.Remove(r);
                    break;
                }
                default:
                    throw new ArgumentException(
                        "kind must be visit, vaccination, medication, condition or measurement."
                    );
            }
            Log(db, "delete", kind.Trim().ToLower(), rid, petId, entity, null);
            await db.SaveChangesAsync();
            await StopPetFactAsync(petId, rid);
            return Ser(new { deleted = rid, kind = kind.Trim().ToLower() });
        });

    [
        McpServerTool(Name = "get_change_log", ReadOnly = true),
        Description(
            "Shows recent creates, updates, imports and deletions (newest first) with actor, origin and request id."
        )
    ]
    public Task<string> GetChangeLog(int limit = 20) =>
        ToolErrors.RunAsync("get_change_log", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var rows = await db
                .ChangeLog.OrderByDescending(x => x.At)
                .Take(Math.Clamp(limit, 1, 200))
                .ToListAsync();
            return Ser(rows);
        });
}
