using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Lens.Pets.Models;

namespace GuardianEye.Lens.Pets.Services;

public sealed class PetPortalSnapshot
{
    public List<PetPortalVisit> Visits { get; set; } = [];
    public List<PetPortalWeight> Weights { get; set; } = [];
    public List<PetPortalVaccination> Vaccinations { get; set; } = [];
}

public sealed class PetPortalVisit
{
    public string Date { get; set; } = "";
    public string? Clinic { get; set; }
    public string? Reason { get; set; }
    public string? Summary { get; set; }
}

public sealed class PetPortalWeight
{
    public string Date { get; set; } = "";
    public decimal Value { get; set; }
    public string Unit { get; set; } = "";
}

public sealed class PetPortalVaccination
{
    public string Vaccine { get; set; } = "";
    public string Date { get; set; } = "";
    public string? NextDueOn { get; set; }
    public string? Manufacturer { get; set; }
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

    public static async Task<object> ImportAsync(
        PetsDbContext db,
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

        var existingVisits = db.Visits.Where(x => x.PetId == pet.SubjectId).ToList();
        var existingWeights = db
            .Measurements.Where(x => x.PetId == pet.SubjectId && x.Kind == "weight")
            .ToList();
        var existingVaccinations = db.Vaccinations.Where(x => x.PetId == pet.SubjectId).ToList();
        var importedVisits = 0;
        var importedWeights = 0;
        var importedVaccinations = 0;

        foreach (var item in visits)
        {
            if (
                existingVisits.Any(x =>
                    x.Date == item.Date
                    && Same(x.Clinic, item.Clinic)
                    && Same(x.Reason, item.Reason)
                    && Same(x.Summary, item.Summary)
                )
            )
                continue;

            var visit = new Visit
            {
                Id = StableId(document.Sha256, "visit", item.Key),
                PetId = pet.SubjectId,
                Date = item.Date,
                Clinic = item.Clinic,
                Reason = item.Reason,
                Summary = item.Summary,
                SourceDocumentId = document.Id,
            };
            db.Visits.Add(visit);
            Audit(db, "create", "visit", visit.Id, visit.PetId, new { }, visit);
            existingVisits.Add(visit);
            importedVisits++;
        }

        foreach (var item in weights)
        {
            if (
                existingWeights.Any(x =>
                    x.ObservedOn == item.Date && x.Value == item.Value && Same(x.Unit, item.Unit)
                )
            )
                continue;

            var measurement = new Measurement
            {
                Id = StableId(document.Sha256, "weight", item.Key),
                PetId = pet.SubjectId,
                Kind = "weight",
                Value = item.Value,
                Unit = item.Unit,
                ObservedOn = item.Date,
                SourceDocumentId = document.Id,
            };
            db.Measurements.Add(measurement);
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
                    Same(x.Vaccine, item.Vaccine)
                    && x.AdministeredOn == item.Date
                    && x.NextDueOn == item.NextDueOn
                    && Same(x.Manufacturer, item.Manufacturer)
                    && Same(x.LotNumber, item.LotNumber)
                )
            )
                continue;

            var vaccination = new Vaccination
            {
                Id = StableId(document.Sha256, "vaccination", item.Key),
                PetId = pet.SubjectId,
                Vaccine = item.Vaccine,
                AdministeredOn = item.Date,
                NextDueOn = item.NextDueOn,
                Manufacturer = item.Manufacturer,
                LotNumber = item.LotNumber,
                SourceDocumentId = document.Id,
            };
            db.Vaccinations.Add(vaccination);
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

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static Guid StableId(string hash, string kind, string key)
    {
        var bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{hash}|{kind}|{key}"));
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
