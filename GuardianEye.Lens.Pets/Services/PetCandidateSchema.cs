using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GuardianEye.Lens.Pets.Models;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>The kinds of value a candidate field holds.</summary>
internal enum CandidateFieldType
{
    Text,
    Date,
    Decimal,
    WeightUnit,
    ConditionStatus,
}

/// <summary>One field of a candidate: its name, type and whether a record cannot be saved without it.</summary>
/// <param name="Name">The camelCase field name used in candidate JSON and corrections.</param>
/// <param name="Type">What the value must look like.</param>
/// <param name="Required">True when the record cannot be saved without a value.</param>
/// <param name="MaxLength">The longest accepted text.</param>
internal sealed record CandidateField(
    string Name,
    CandidateFieldType Type,
    bool Required = false,
    int MaxLength = 200
);

/// <summary>
/// What a candidate may hold for each record kind, how reviewed values are validated, and how a reviewed candidate becomes the same
/// domain record the <c>record_*</c> tools create. One place, so extraction, correction and approval cannot disagree about a field.
/// </summary>
internal static class PetCandidateSchema
{
    internal const string Visit = "visit";
    internal const string Vaccination = "vaccination";
    internal const string Medication = "medication";
    internal const string Condition = "condition";
    internal const string Measurement = "measurement";

    private static readonly Dictionary<string, CandidateField[]> Kinds = new()
    {
        [Visit] =
        [
            new("date", CandidateFieldType.Date, Required: true),
            new("clinic", CandidateFieldType.Text),
            new("veterinarian", CandidateFieldType.Text),
            new("reason", CandidateFieldType.Text),
            new("summary", CandidateFieldType.Text, MaxLength: 4000),
        ],
        [Vaccination] =
        [
            new("vaccine", CandidateFieldType.Text, Required: true),
            new("administeredOn", CandidateFieldType.Date, Required: true),
            new("nextDueOn", CandidateFieldType.Date),
            new("lotNumber", CandidateFieldType.Text),
            new("manufacturer", CandidateFieldType.Text),
        ],
        [Medication] =
        [
            new("name", CandidateFieldType.Text, Required: true),
            new("dose", CandidateFieldType.Text),
            new("route", CandidateFieldType.Text),
            new("frequency", CandidateFieldType.Text),
            new("startedOn", CandidateFieldType.Date),
            new("endedOn", CandidateFieldType.Date),
            new("nextDueOn", CandidateFieldType.Date),
            new("reason", CandidateFieldType.Text),
        ],
        [Condition] =
        [
            new("name", CandidateFieldType.Text, Required: true),
            new("status", CandidateFieldType.ConditionStatus),
            new("onsetOn", CandidateFieldType.Date),
            new("resolvedOn", CandidateFieldType.Date),
            new("notes", CandidateFieldType.Text, MaxLength: 2000),
        ],
        [Measurement] =
        [
            new("kind", CandidateFieldType.Text, Required: true, MaxLength: 100),
            new("value", CandidateFieldType.Decimal, Required: true),
            new("unit", CandidateFieldType.WeightUnit),
            new("observedOn", CandidateFieldType.Date, Required: true),
            new("referenceRange", CandidateFieldType.Text),
        ],
    };

    /// <summary>Gets the fields of a record kind.</summary>
    /// <param name="kind">visit, vaccination, medication, condition or measurement.</param>
    /// <returns>The fields in display order.</returns>
    /// <exception cref="ArgumentException">The kind is not one the extraction supports.</exception>
    internal static IReadOnlyList<CandidateField> Fields(string kind) =>
        Kinds.TryGetValue(kind, out var fields)
            ? fields
            : throw new ArgumentException(
                $"'{kind}' is not a supported record kind; use visit, vaccination, medication, condition or measurement.",
                nameof(kind)
            );

    /// <summary>Checks reviewed values against the schema and normalizes them for saving.</summary>
    /// <param name="kind">The record kind.</param>
    /// <param name="values">The values by field name; a blank or <see langword="null"/> value means no value.</param>
    /// <returns>The normalized values (dates as <c>yyyy-MM-dd</c>, units as UCUM codes) and one problem message per field that cannot be saved.</returns>
    internal static (Dictionary<string, string?> Clean, List<string> Problems) Normalize(
        string kind,
        IReadOnlyDictionary<string, string?> values
    )
    {
        var fields = Fields(kind);
        var clean = new Dictionary<string, string?>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var name in values.Keys.Where(k => fields.All(f => f.Name != k)))
            problems.Add(
                $"'{name}' is not a field of a {kind}; the fields are {string.Join(", ", fields.Select(f => f.Name))}."
            );
        foreach (var field in fields)
        {
            var raw = values.TryGetValue(field.Name, out var v) ? v?.Trim() : null;
            if (string.IsNullOrEmpty(raw))
            {
                clean[field.Name] = null;
                if (field.Required)
                    problems.Add($"{field.Name} is required; supply it in the corrections.");
                continue;
            }
            clean[field.Name] = NormalizeValue(kind, field, raw, problems);
        }
        if (
            kind == Measurement
            && clean.GetValueOrDefault("kind")?.Equals("weight", StringComparison.OrdinalIgnoreCase)
                == true
            && clean.GetValueOrDefault("unit") is null
        )
            problems.Add(
                "unit is required for a weight; supply kg, g, lb or oz in the corrections."
            );
        return (clean, problems);
    }

    private static string? NormalizeValue(
        string kind,
        CandidateField field,
        string raw,
        List<string> problems
    )
    {
        switch (field.Type)
        {
            case CandidateFieldType.Date:
                if (
                    DateOnly.TryParseExact(
                        raw,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var date
                    )
                )
                    return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                problems.Add(
                    $"{field.Name} '{raw}' is not a valid yyyy-MM-dd date; write the date as year-month-day, for example 2026-02-03."
                );
                return null;
            case CandidateFieldType.Decimal:
                if (
                    decimal.TryParse(
                        raw,
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out var number
                    ) && number is > 0 and <= 100000
                )
                    return number.ToString(CultureInfo.InvariantCulture);
                problems.Add(
                    $"{field.Name} '{raw}' is not a number greater than 0; write it with a period for the decimal point, for example 11.4."
                );
                return null;
            case CandidateFieldType.WeightUnit:
                var unit = PetRecordMatching.NormalizeWeightUnit(raw);
                if (unit is not null)
                    return unit;
                if (kind == Measurement)
                    problems.Add(
                        $"unit '{raw}' is not a supported weight unit; use kg, g, lb or oz."
                    );
                return raw.Length <= field.MaxLength ? raw : null;
            case CandidateFieldType.ConditionStatus:
                var status = raw.ToLowerInvariant() switch
                {
                    "active" or "ongoing" => "Active",
                    "chronic" => "Chronic",
                    "resolved" => "Resolved",
                    _ => null,
                };
                if (status is null)
                    problems.Add($"status '{raw}' is not Active, Chronic or Resolved.");
                return status;
            default:
                if (raw.Length > field.MaxLength)
                {
                    problems.Add(
                        $"{field.Name} has {raw.Length} characters; the most allowed is {field.MaxLength}. Shorten it in the corrections."
                    );
                    return null;
                }
                return raw;
        }
    }

    /// <summary>Builds the domain record a reviewed candidate becomes.</summary>
    /// <param name="kind">The record kind.</param>
    /// <param name="petId">The pet the record belongs to.</param>
    /// <param name="sourceDocumentId">The retained PDF the values came from.</param>
    /// <param name="clean">Values already accepted by <see cref="Normalize">Normalize</see>.</param>
    /// <returns>A <see cref="Models.Visit">Visit</see>, <see cref="Models.Vaccination">Vaccination</see>, <see cref="Models.Medication">Medication</see>, <see cref="Models.Condition">Condition</see> or <see cref="Models.Measurement">Measurement</see> with a new id.</returns>
    internal static object ToRecord(
        string kind,
        Guid petId,
        Guid sourceDocumentId,
        IReadOnlyDictionary<string, string?> clean
    )
    {
        string? Text(string name) => clean.GetValueOrDefault(name);
        DateOnly? Date(string name) =>
            Text(name) is { } s
                ? DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null;
        return kind switch
        {
            Visit => new Visit
            {
                PetId = petId,
                Date = Date("date")!.Value,
                Clinic = Text("clinic"),
                Veterinarian = Text("veterinarian"),
                Reason = Text("reason"),
                Summary = Text("summary"),
                SourceDocumentId = sourceDocumentId,
            },
            Vaccination => new Vaccination
            {
                PetId = petId,
                Vaccine = Text("vaccine")!,
                AdministeredOn = Date("administeredOn")!.Value,
                NextDueOn = Date("nextDueOn"),
                LotNumber = Text("lotNumber"),
                Manufacturer = Text("manufacturer"),
                SourceDocumentId = sourceDocumentId,
            },
            Medication => new Medication
            {
                PetId = petId,
                Name = Text("name")!,
                Dose = Text("dose"),
                Route = Text("route"),
                Frequency = Text("frequency"),
                StartedOn = Date("startedOn"),
                EndedOn = Date("endedOn"),
                NextDueOn = Date("nextDueOn"),
                Reason = Text("reason"),
                SourceDocumentId = sourceDocumentId,
            },
            Condition => new Condition
            {
                PetId = petId,
                Name = Text("name")!,
                Status = Text("status") ?? "Active",
                OnsetOn = Date("onsetOn"),
                ResolvedOn = Date("resolvedOn"),
                Notes = Text("notes"),
                SourceDocumentId = sourceDocumentId,
            },
            Measurement => new Measurement
            {
                PetId = petId,
                Kind = Text("kind")!,
                Value = decimal.Parse(Text("value")!, CultureInfo.InvariantCulture),
                Unit = Text("unit"),
                ObservedOn = Date("observedOn")!.Value,
                ReferenceRange = Text("referenceRange"),
                SourceDocumentId = sourceDocumentId,
            },
            _ => throw new ArgumentException(
                $"'{kind}' is not a supported record kind.",
                nameof(kind)
            ),
        };
    }

    /// <summary>Hashes a kind and its values so the same proposal always has the same key.</summary>
    /// <param name="kind">The record kind.</param>
    /// <param name="values">The proposed values by field name.</param>
    /// <returns>A lowercase SHA-256 hex digest.</returns>
    internal static string Key(string kind, IReadOnlyDictionary<string, string?> values)
    {
        var text = new StringBuilder(kind);
        foreach (var field in Fields(kind))
            text.Append('|')
                .Append(field.Name)
                .Append('=')
                .Append(values.GetValueOrDefault(field.Name)?.Trim().ToLowerInvariant());
        return Convert
            .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))
            .ToLowerInvariant();
    }
}
