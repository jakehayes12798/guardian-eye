using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>The visits, weights and vaccinations copied from a pet owner's portal session.</summary>
public sealed class PetPortalSnapshot
{
    /// <summary>Pet subject that owns this retained portal snapshot.</summary>
    public Guid? SubjectId { get; set; }

    /// <summary>Visits visible in the portal.</summary>
    public List<PetPortalVisit> Visits { get; set; } = [];

    /// <summary>Weight readings visible in the portal.</summary>
    public List<PetPortalWeight> Weights { get; set; } = [];

    /// <summary>Vaccination history visible in the portal.</summary>
    public List<PetPortalVaccination> Vaccinations { get; set; } = [];
}

/// <summary>One visit as shown in the portal.</summary>
public sealed class PetPortalVisit
{
    /// <summary>Visit date, <c>yyyy-MM-dd</c>.</summary>
    public string Date { get; set; } = "";

    /// <summary>Clinic name as shown, if any.</summary>
    public string? Clinic { get; set; }

    /// <summary>Reason for the visit as shown, if any.</summary>
    public string? Reason { get; set; }

    /// <summary>Visit summary or line items as shown, if any.</summary>
    public string? Summary { get; set; }
}

/// <summary>One weight reading as shown in the portal.</summary>
public sealed class PetPortalWeight
{
    /// <summary>Reading date, <c>yyyy-MM-dd</c>.</summary>
    public string Date { get; set; } = "";

    /// <summary>The weight value in <see cref="Unit">Unit</see>.</summary>
    public decimal Value { get; set; }

    /// <summary>The unit as shown: kg, g, lb or oz.</summary>
    public string Unit { get; set; } = "";
}

/// <summary>One vaccination as shown in the portal.</summary>
public sealed class PetPortalVaccination
{
    /// <summary>Vaccine name as shown.</summary>
    public string Vaccine { get; set; } = "";

    /// <summary>Date given, <c>yyyy-MM-dd</c>.</summary>
    public string Date { get; set; } = "";

    /// <summary>Next due date, <c>yyyy-MM-dd</c>, if shown.</summary>
    public string? NextDueOn { get; set; }

    /// <summary>Manufacturer, if shown.</summary>
    public string? Manufacturer { get; set; }

    /// <summary>Lot number, if shown.</summary>
    public string? LotNumber { get; set; }
}

/// <summary>Validates the user-visible portal snapshot and stores its claims without replacing household records.</summary>
public static class PetPortalImporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>Validates a portal snapshot, retains it as a source document and adds the records that are not already held.</summary>
    /// <param name="db">The pets database context.</param>
    /// <param name="documents">The private document store that keeps the snapshot.</param>
    /// <param name="household">The household that owns the pet.</param>
    /// <param name="pet">The pet the records belong to.</param>
    /// <param name="recordsJson">The snapshot as JSON.</param>
    /// <returns>Counts of imported and skipped records and the source document id.</returns>
    /// <exception cref="ArgumentException">The JSON is empty, too large, malformed or holds an invalid value.</exception>
    public static async Task<object> ImportAsync(
        PetsDbContext db,
        CoreDbContext core,
        DocumentStore documents,
        GuardianEye.Data.Household household,
        Pet pet,
        string recordsJson
    )
    {
        if (string.IsNullOrWhiteSpace(recordsJson))
            throw new ArgumentException(
                "Provide the visible portal records as JSON.",
                nameof(recordsJson)
            );
        if (recordsJson.Length > 1_000_000)
            throw new ArgumentException(
                "Portal import JSON exceeds 1,000,000 characters; include only this pet's visible visits, weights, and vaccinations.",
                nameof(recordsJson)
            );

        PetPortalSnapshot snapshot;
        try
        {
            snapshot =
                JsonSerializer.Deserialize<PetPortalSnapshot>(recordsJson, JsonOptions)
                ?? throw new JsonException("The JSON value was null.");
        }
        catch (JsonException ex)
        {
            throw new ArgumentException(
                $"Portal import JSON could not be parsed at {ex.Path ?? "the document root"} (line {ex.LineNumber}, byte {ex.BytePositionInLine}): {ex.Message} Correct the JSON and retry.",
                nameof(recordsJson),
                ex
            );
        }

        if (snapshot.Visits.Count + snapshot.Weights.Count + snapshot.Vaccinations.Count == 0)
            throw new ArgumentException(
                "Portal import JSON contains no visits, weights, or vaccinations. Include at least one record visible in the owner's portal.",
                nameof(recordsJson)
            );
        if (
            snapshot.Visits.Count > 500
            || snapshot.Weights.Count > 500
            || snapshot.Vaccinations.Count > 500
        )
            throw new ArgumentException(
                "A portal import is limited to 500 visits, 500 weights, and 500 vaccinations per pet. Split larger histories into smaller imports.",
                nameof(recordsJson)
            );

        var visits = snapshot.Visits.Select((x, i) => ValidateVisit(x, i)).ToList();
        var weights = snapshot.Weights.Select((x, i) => ValidateWeight(x, i)).ToList();
        var vaccinations = snapshot
            .Vaccinations.Select((x, i) => ValidateVaccination(x, i))
            .ToList();
        var normalized = new PetPortalSnapshot
        {
            SubjectId = pet.SubjectId,
            Visits = visits.Select(x => x.Source).ToList(),
            Weights = weights.Select(x => x.Source).ToList(),
            Vaccinations = vaccinations.Select(x => x.Source).ToList(),
        };
        var normalizedJson = JsonSerializer.Serialize(normalized, JsonOptions);
        var content = System.Text.Encoding.UTF8.GetBytes(normalizedJson);
        var (document, alreadyImported) = await documents.ImportJsonAsync(
            household.Id,
            pet.SubjectId,
            "shepherd-pet-portal-import.json",
            content,
            "Visible Shepherd Pet Portal history; imported locally."
        );

        var existingVisits = await db.Visits.Where(x => x.PetId == pet.SubjectId).ToListAsync();
        // Kind is stored as typed ("Weight" from record_measurement, "weight" here), so match it case-insensitively.
        var existingWeights = await db
            .Measurements.Where(x => x.PetId == pet.SubjectId && x.Kind.ToLower() == "weight")
            .ToListAsync();
        var existingVaccinations = await db
            .Vaccinations.Where(x => x.PetId == pet.SubjectId)
            .ToListAsync();
        var importedVisits = 0;
        var importedWeights = 0;
        var importedVaccinations = 0;

        foreach (var item in visits)
        {
            if (
                existingVisits.Any(x =>
                    x.Date == item.Date
                    && Compatible(x.Clinic, item.Clinic)
                    && Compatible(x.Reason, item.Reason)
                )
            )
                continue;

            var visit = new Visit
            {
                Id = StableId(document.Sha256, pet.SubjectId, "visit", item.Key),
                PetId = pet.SubjectId,
                Date = item.Date,
                Clinic = item.Clinic,
                Reason = item.Reason,
                Summary = item.Summary,
                SourceDocumentId = document.Id,
            };
            db.Visits.Add(visit);
            await FactClaims.AssertAsync(
                core,
                household.Id,
                pet.SubjectId,
                "pets",
                $"visit:{visit.Date:yyyy-MM-dd}",
                JsonSerializer.Serialize(visit),
                "portal",
                $"portal:{document.Id:N}:{visit.Id:N}",
                sourceDocumentId: document.Id
            );
            Audit(db, "create", "visit", visit.Id, visit.PetId, new { }, visit);
            existingVisits.Add(visit);
            importedVisits++;
        }

        foreach (var item in weights)
        {
            if (
                existingWeights.Any(x =>
                    x.ObservedOn == item.Date && SameWeight(x.Value, x.Unit, item.Value, item.Unit)
                )
            )
                continue;

            var measurement = new Measurement
            {
                Id = StableId(document.Sha256, pet.SubjectId, "weight", item.Key),
                PetId = pet.SubjectId,
                Kind = "weight",
                Value = item.Value,
                Unit = item.Unit,
                ObservedOn = item.Date,
                SourceDocumentId = document.Id,
            };
            db.Measurements.Add(measurement);
            await FactClaims.AssertAsync(
                core,
                household.Id,
                pet.SubjectId,
                "pets",
                $"measurement:weight:{measurement.ObservedOn:yyyy-MM-dd}",
                JsonSerializer.Serialize(measurement),
                "portal",
                $"portal:{document.Id:N}:{measurement.Id:N}",
                sourceDocumentId: document.Id
            );
            Audit(
                db,
                "create",
                "measurement",
                measurement.Id,
                measurement.PetId,
                new { },
                measurement
            );
            existingWeights.Add(measurement);
            importedWeights++;
        }

        foreach (var item in vaccinations)
        {
            if (
                existingVaccinations.Any(x =>
                    Same(x.Vaccine, item.Vaccine) && x.AdministeredOn == item.Date
                )
            )
                continue;

            var vaccination = new Vaccination
            {
                Id = StableId(document.Sha256, pet.SubjectId, "vaccination", item.Key),
                PetId = pet.SubjectId,
                Vaccine = item.Vaccine,
                AdministeredOn = item.Date,
                NextDueOn = item.NextDueOn,
                Manufacturer = item.Manufacturer,
                LotNumber = item.LotNumber,
                SourceDocumentId = document.Id,
            };
            db.Vaccinations.Add(vaccination);
            await FactClaims.AssertAsync(
                core,
                household.Id,
                pet.SubjectId,
                "pets",
                $"vaccination:{vaccination.Vaccine.Trim().ToLowerInvariant()}:{vaccination.AdministeredOn:yyyy-MM-dd}",
                JsonSerializer.Serialize(vaccination),
                "portal",
                $"portal:{document.Id:N}:{vaccination.Id:N}",
                sourceDocumentId: document.Id
            );
            Audit(
                db,
                "create",
                "vaccination",
                vaccination.Id,
                vaccination.PetId,
                new { },
                vaccination
            );
            existingVaccinations.Add(vaccination);
            importedVaccinations++;
        }

        await db.SaveChangesAsync();
        return new
        {
            sourceDocumentId = document.Id,
            alreadyImported,
            imported = new
            {
                visits = importedVisits,
                weights = importedWeights,
                vaccinations = importedVaccinations,
            },
            skippedAsDuplicates = new
            {
                visits = visits.Count - importedVisits,
                weights = weights.Count - importedWeights,
                vaccinations = vaccinations.Count - importedVaccinations,
            },
            pet = pet.Subject?.DisplayName,
        };
    }

    private static (
        DateOnly Date,
        string? Clinic,
        string? Reason,
        string? Summary,
        PetPortalVisit Source,
        string Key
    ) ValidateVisit(PetPortalVisit value, int index)
    {
        var date = ParseDate(value.Date, $"visits[{index}].date");
        var clinic = Text(value.Clinic, 200, $"visits[{index}].clinic");
        var reason = Text(value.Reason, 200, $"visits[{index}].reason");
        var summary = Text(value.Summary, 4000, $"visits[{index}].summary");
        var source = new PetPortalVisit
        {
            Date = date.ToString("yyyy-MM-dd"),
            Clinic = clinic,
            Reason = reason,
            Summary = summary,
        };
        return (date, clinic, reason, summary, source, JsonSerializer.Serialize(source));
    }

    private static (
        DateOnly Date,
        decimal Value,
        string Unit,
        PetPortalWeight Source,
        string Key
    ) ValidateWeight(PetPortalWeight value, int index)
    {
        var date = ParseDate(value.Date, $"weights[{index}].date");
        if (value.Value <= 0 || value.Value > 1000)
            throw new ArgumentException(
                $"weights[{index}].value must be greater than 0 and no more than 1000; received {value.Value.ToString(CultureInfo.InvariantCulture)}."
            );
        var unit = value.Unit.Trim() switch
        {
            "kg" or "kilogram" or "kilograms" => "kg",
            "g" or "gram" or "grams" => "g",
            "lb" or "lbs" or "pound" or "pounds" or "[lb_av]" => "[lb_av]",
            "oz" or "ounce" or "ounces" or "[oz_av]" => "[oz_av]",
            _ => throw new ArgumentException(
                $"weights[{index}].unit '{value.Unit}' is not a supported weight unit. Use kg, g, lb, or oz as shown in the portal."
            ),
        };
        var source = new PetPortalWeight
        {
            Date = date.ToString("yyyy-MM-dd"),
            Value = value.Value,
            Unit = unit,
        };
        return (date, value.Value, unit, source, JsonSerializer.Serialize(source));
    }

    private static (
        DateOnly Date,
        DateOnly? NextDueOn,
        string Vaccine,
        string? Manufacturer,
        string? LotNumber,
        PetPortalVaccination Source,
        string Key
    ) ValidateVaccination(PetPortalVaccination value, int index)
    {
        var date = ParseDate(value.Date, $"vaccinations[{index}].date");
        var vaccine =
            Text(value.Vaccine, 200, $"vaccinations[{index}].vaccine")
            ?? throw new ArgumentException(
                $"vaccinations[{index}].vaccine is required; enter the vaccine name shown in the portal."
            );
        DateOnly? nextDue = string.IsNullOrWhiteSpace(value.NextDueOn)
            ? null
            : ParseDate(value.NextDueOn, $"vaccinations[{index}].nextDueOn");
        var manufacturer = Text(value.Manufacturer, 200, $"vaccinations[{index}].manufacturer");
        var lot = Text(value.LotNumber, 200, $"vaccinations[{index}].lotNumber");
        var source = new PetPortalVaccination
        {
            Vaccine = vaccine,
            Date = date.ToString("yyyy-MM-dd"),
            NextDueOn = nextDue?.ToString("yyyy-MM-dd"),
            Manufacturer = manufacturer,
            LotNumber = lot,
        };
        return (
            date,
            nextDue,
            vaccine,
            manufacturer,
            lot,
            source,
            JsonSerializer.Serialize(source)
        );
    }

    private static DateOnly ParseDate(string? value, string field) =>
        DateOnly.TryParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date
        )
            ? date
            : throw new ArgumentException(
                $"{field} value '{value}' is not a valid yyyy-MM-dd date. Copy the date shown in the portal using that format."
            );

    private static string? Text(string? value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
            throw new ArgumentException(
                $"{field} contains {normalized.Length} characters; the supported maximum is {maxLength}. Shorten it to the visible label or summary shown in the portal."
            );
        return normalized;
    }

    // A hand-entered record often lacks fields the portal shows, so a blank on either side is not a difference.
    private static bool Compatible(string? left, string? right) =>
        string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right) || Same(left, right);

    // Weights match across units (55 lb is about 24.9 kg) within half a percent, which covers display rounding.
    private static bool SameWeight(decimal left, string? leftUnit, decimal right, string rightUnit)
    {
        if (ToGrams(left, leftUnit) is not { } a || ToGrams(right, rightUnit) is not { } b)
            return left == right && Same(leftUnit, rightUnit);
        return Math.Abs(a - b) <= Math.Max(a, b) * 0.005m;
    }

    private static decimal? ToGrams(decimal value, string? unit) =>
        unit?.Trim().ToLowerInvariant() switch
        {
            "kg" or "kilogram" or "kilograms" => value * 1000m,
            "g" or "gram" or "grams" => value,
            "lb" or "lbs" or "pound" or "pounds" or "[lb_av]" => value * 453.59237m,
            "oz" or "ounce" or "ounces" or "[oz_av]" => value * 28.349523125m,
            _ => null,
        };

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    // The pet is part of the id: the same snapshot can legitimately be imported for two pets, and a shared id would collide.
    private static Guid StableId(string hash, Guid petId, string kind, string key)
    {
        var bytes = SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{hash}|{petId:N}|{kind}|{key}")
        );
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static void Audit(
        PetsDbContext db,
        string action,
        string kind,
        Guid id,
        Guid petId,
        object before,
        object after
    )
    {
        var identity = AuditContext.Current;
        db.ChangeLog.Add(
            new ChangeLogEntry
            {
                Action = action,
                Kind = kind,
                RecordId = id,
                PetId = petId,
                Before = JsonSerializer.Serialize(before),
                After = JsonSerializer.Serialize(after),
                Actor = identity.Actor,
                Origin = identity.Origin,
                RequestId = identity.RequestId,
            }
        );
    }
}
