using System.Globalization;
using System.Text.RegularExpressions;
using GuardianEye.Lens.Pets.Models;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>A medical fact proposed from one line of a document, with everything the user needs to check it.</summary>
/// <param name="Kind">visit, vaccination, medication, condition or measurement.</param>
/// <param name="Page">The 1-based page the line is on.</param>
/// <param name="Excerpt">The line the values were read from.</param>
/// <param name="Values">The proposed values by field name; a value the line did not give clearly is <see langword="null"/>.</param>
/// <param name="Flags">What is missing, ambiguous or malformed.</param>
/// <param name="PatientName">The patient named by the nearest heading above the line, if any.</param>
internal sealed record ProposedCandidate(
    string Kind,
    int Page,
    string Excerpt,
    IReadOnlyDictionary<string, string?> Values,
    IReadOnlyList<ExtractionFlag> Flags,
    string? PatientName
);

/// <summary>What one pass over a document found.</summary>
/// <param name="Candidates">The proposed facts, one per distinct line of values.</param>
/// <param name="SectionsFound">How many recognized section headings the document has.</param>
/// <param name="IgnoredLines">Lines outside the recognized sections, or inside them but with nothing to extract (counted, never echoed, because they can hold owner contact details).</param>
/// <param name="RepeatedLinesMerged">Lines that repeated an earlier line's values exactly.</param>
internal sealed record ExtractionOutcome(
    IReadOnlyList<ProposedCandidate> Candidates,
    int SectionsFound,
    int IgnoredLines,
    int RepeatedLinesMerged
);

/// <summary>
/// Reads candidate medical facts from the text of a clinic record. It is a rule-based reader, not a language model: it recognizes section
/// headings (Vaccinations, Weights, Visits, Medications, Conditions) and takes one record per line beneath them. It proposes only what
/// the line states; a date it cannot read one way, a missing required value or an unreadable value is left empty and flagged for the user.
/// </summary>
internal static partial class PetRecordExtractor
{
    /// <summary>The most candidates one document may stage.</summary>
    internal const int MaxCandidates = 500;

    /// <summary>Reads candidate facts from page text.</summary>
    /// <param name="pages">The text lines of each page.</param>
    /// <param name="petNames">The names and aliases of the pet the extraction is for, used to flag a record under another patient's heading.</param>
    /// <returns>The candidates and counts of what was and was not read.</returns>
    internal static ExtractionOutcome Extract(
        IReadOnlyList<PdfPageLines> pages,
        IReadOnlyCollection<string> petNames
    )
    {
        var candidates = new List<ProposedCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? section = null;
        string? patient = null;
        string? clinic = null;
        int sections = 0,
            ignored = 0,
            repeated = 0;

        foreach (var page in pages)
        foreach (var raw in page.Lines)
        {
            var line = raw.Trim();
            var plain = Collapse(line);
            if (plain.Length == 0 || NoiseLine().IsMatch(plain))
                continue;
            if (PatientLine().Match(line) is { Success: true } p)
            {
                patient = p.Groups["n"].Value.Trim();
                continue;
            }
            if (ClinicLine().Match(line) is { Success: true } c)
            {
                clinic = c.Groups["n"].Value.Trim();
                continue;
            }
            if (SectionOf(plain) is { } heading)
            {
                section = heading;
                sections++;
                continue;
            }
            if (TerminatorHeading().IsMatch(plain))
            {
                section = null;
                continue;
            }
            if (section is null || IsColumnHeader(plain))
            {
                if (section is null)
                    ignored++;
                continue;
            }
            if (NothingToReport().IsMatch(plain))
            {
                ignored++;
                continue;
            }

            var flags = new List<ExtractionFlag>();
            var values = Parse(section, line, clinic, flags);
            var key = PetCandidateSchema.Key(section, values);
            if (!seen.Add(key))
            {
                repeated++;
                continue;
            }
            candidates.Add(
                new ProposedCandidate(
                    section,
                    page.Number,
                    line.Length <= 500 ? line : line[..497] + "...",
                    values,
                    flags,
                    patient
                )
            );
        }

        return new ExtractionOutcome(
            candidates.Select(c => WithPatientFlag(c, petNames)).ToList(),
            sections,
            ignored,
            repeated
        );
    }

    /// <summary>Decides whether a patient heading in a document names the pet being extracted.</summary>
    /// <param name="patient">The patient name as printed, which may carry a species or breed.</param>
    /// <param name="petNames">The pet's name and aliases.</param>
    /// <returns>True when one of the names appears as a whole word in the heading.</returns>
    internal static bool NamesPet(string patient, IEnumerable<string> petNames) =>
        petNames.Any(n =>
            n.Trim().Length > 0
            && Regex.IsMatch(patient, $@"\b{Regex.Escape(n.Trim())}\b", RegexOptions.IgnoreCase)
        );

    private static ProposedCandidate WithPatientFlag(
        ProposedCandidate candidate,
        IReadOnlyCollection<string> petNames
    )
    {
        if (candidate.PatientName is not { } patient || NamesPet(patient, petNames))
            return candidate;
        return candidate with
        {
            Flags =
            [
                .. candidate.Flags,
                new ExtractionFlag(
                    "patient-mismatch",
                    null,
                    $"This line is under the patient heading '{patient}', which does not match this pet ({string.Join(" or ", petNames)}). Reject it if it belongs to another animal, or confirm it if the name differs only on the document.",
                    false
                ),
            ],
        };
    }

    // --== LINE PARSING ==-- //

    private static Dictionary<string, string?> Parse(
        string kind,
        string line,
        string? clinic,
        List<ExtractionFlag> flags
    )
    {
        var values = PetCandidateSchema
            .Fields(kind)
            .ToDictionary(f => f.Name, _ => (string?)null, StringComparer.Ordinal);
        var (hits, rest) = SplitDates(line);

        switch (kind)
        {
            case PetCandidateSchema.Vaccination:
                rest = TakeLot(rest, values);
                rest = TakeManufacturer(rest, values);
                SetText(kind, values, flags, "vaccine", Clean(rest), "vaccine name");
                SetDate(
                    values,
                    flags,
                    "administeredOn",
                    hits.Where(h => h.Role != "due"),
                    true,
                    "date given"
                );
                SetDate(
                    values,
                    flags,
                    "nextDueOn",
                    hits.Where(h => h.Role == "due"),
                    false,
                    "next due date"
                );
                break;
            case PetCandidateSchema.Visit:
                var reason = Clean(rest);
                if (reason?.Length > 200)
                    SetText(kind, values, flags, "summary", reason, "visit summary");
                else
                    SetText(kind, values, flags, "reason", reason, "reason");
                values["clinic"] = clinic;
                SetDate(values, flags, "date", hits, true, "visit date");
                break;
            case PetCandidateSchema.Medication:
                rest = Take(MedicationFor(), rest, values, "reason");
                rest = Take(Dose(), rest, values, "dose");
                rest = Take(Frequency(), rest, values, "frequency");
                rest = Take(Route(), rest, values, "route");
                SetText(kind, values, flags, "name", Clean(rest), "medication name");
                SetDate(
                    values,
                    flags,
                    "startedOn",
                    hits.Where(h => h.Role is not ("end" or "due")),
                    false,
                    "start date"
                );
                SetDate(
                    values,
                    flags,
                    "endedOn",
                    hits.Where(h => h.Role == "end"),
                    false,
                    "end date"
                );
                SetDate(
                    values,
                    flags,
                    "nextDueOn",
                    hits.Where(h => h.Role == "due"),
                    false,
                    "renewal date"
                );
                break;
            case PetCandidateSchema.Condition:
                // A status word is taken only when the line sets it apart (its own column, or "Status: ..."), never out of the condition's name.
                rest = Take(StatusLabel(), rest, values, "status");
                if (values["status"] is null)
                    rest = Take(StatusCell(), rest, values, "status");
                SetText(kind, values, flags, "name", Clean(rest), "condition name");
                SetDate(
                    values,
                    flags,
                    "onsetOn",
                    hits.Where(h => h.Role is not "end"),
                    false,
                    "onset date"
                );
                SetDate(
                    values,
                    flags,
                    "resolvedOn",
                    hits.Where(h => h.Role == "end"),
                    false,
                    "resolved date"
                );
                break;
            default:
                values["kind"] = "weight";
                ParseWeight(rest, values, flags);
                SetDate(values, flags, "observedOn", hits, true, "weight date");
                break;
        }
        return values;
    }

    private static void ParseWeight(
        string rest,
        Dictionary<string, string?> values,
        List<ExtractionFlag> flags
    )
    {
        var readings = WeightReading().Matches(rest);
        if (readings.Count > 0)
        {
            var first = readings[0];
            var value = decimal.Parse(first.Groups["v"].Value, CultureInfo.InvariantCulture);
            var unit = first.Groups["u"].Value;
            var disagree = readings
                .Skip(1)
                .Any(m =>
                    !PetRecordMatching.SameWeight(
                        value,
                        unit,
                        decimal.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture),
                        m.Groups["u"].Value
                    )
                );
            if (disagree)
            {
                flags.Add(
                    Ambiguous(
                        "value",
                        $"The line shows more than one weight ({string.Join(", ", readings.Select(m => m.Value))}), so it is unclear which is the reading. Supply value and unit in the corrections."
                    )
                );
                return;
            }
            SetWeight(values, flags, value, unit);
            return;
        }
        var bare = BareNumber().Matches(rest);
        if (bare.Count == 1)
        {
            SetWeight(
                values,
                flags,
                decimal.Parse(bare[0].Value, CultureInfo.InvariantCulture),
                null
            );
            flags.Add(
                Ambiguous(
                    "unit",
                    $"The weight {bare[0].Value} has no unit, and it could be kg or lb. Supply unit (kg, g, lb or oz) in the corrections."
                )
            );
            return;
        }
        flags.Add(
            bare.Count == 0
                ? Missing("value", "weight")
                : Ambiguous(
                    "value",
                    $"The line holds several numbers ({string.Join(", ", bare.Select(m => m.Value))}) and no unit, so the weight cannot be told apart. Supply value and unit in the corrections."
                )
        );
    }

    private static void SetWeight(
        Dictionary<string, string?> values,
        List<ExtractionFlag> flags,
        decimal value,
        string? unit
    )
    {
        if (value is <= 0 or > 1000)
        {
            flags.Add(
                Ambiguous(
                    "value",
                    $"The weight {value.ToString(CultureInfo.InvariantCulture)} is outside 0 to 1000 and is probably misread. Supply the correct value in the corrections."
                )
            );
            return;
        }
        values["value"] = value.ToString(CultureInfo.InvariantCulture);
        values["unit"] = unit?.ToLowerInvariant();
    }

    // --== DATES ==-- //

    private sealed record DateHit(DateParse Parse, string? Role);

    private static (List<DateHit> Hits, string Remainder) SplitDates(string line)
    {
        var hits = new List<DateHit>();
        var cuts = new List<(int Start, int End)>();
        foreach (Match match in PetDateParser.Find(line))
        {
            var (role, labelStart) = RoleBefore(line[..match.Index]);
            hits.Add(new DateHit(PetDateParser.Parse(match.Value), role));
            cuts.Add((labelStart, match.Index + match.Length));
        }
        var rest = line;
        foreach (var (start, end) in cuts.OrderByDescending(c => c.Start))
            rest = rest.Remove(start, end - start).Insert(start, "  ");
        return (hits, rest);
    }

    private static (string? Role, int Start) RoleBefore(string prefix)
    {
        foreach (var (role, pattern) in RolePatterns)
            if (pattern.Match(prefix) is { Success: true } m)
                return (role, m.Index);
        return (null, prefix.Length);
    }

    private static readonly (string Role, Regex Pattern)[] RolePatterns =
    [
        (
            "due",
            Label(
                @"next\s+due|due\s+date|due|booster|expires?|expiry|exp\.?|renew(?:al)?|refill\s+due"
            )
        ),
        ("end", Label(@"resolved|end(?:ed)?|stopped|discontinued|until|through|finished")),
        ("start", Label(@"start(?:ed)?|began|begin|since|from|onset|diagnosed|dx")),
        ("primary", Label(@"visit\s+date|date\s+given|date|given|administered|dose\s+date|on")),
    ];

    private static Regex Label(string words) =>
        new($@"(?<![A-Za-z])(?:{words})\s*(?:on|date)?\s*[:\-]?\s*$", RegexOptions.IgnoreCase);

    private static void SetDate(
        Dictionary<string, string?> values,
        List<ExtractionFlag> flags,
        string field,
        IEnumerable<DateHit> source,
        bool required,
        string label
    )
    {
        var hits = source.ToList();
        if (hits.Count == 0)
        {
            if (required)
                flags.Add(Missing(field, label));
            return;
        }
        if (hits.Count == 1)
        {
            var one = hits[0].Parse;
            switch (one.Reading)
            {
                case DateReading.Valid:
                    values[field] = Iso(one.Date!.Value);
                    return;
                case DateReading.Ambiguous:
                    flags.Add(
                        Ambiguous(
                            field,
                            $"The {label} '{one.Text}' can be read two ways: {Iso(one.Date!.Value)} (month first) or {Iso(one.Alternate!.Value)} (day first). Supply {field} as yyyy-MM-dd in the corrections."
                        )
                    );
                    return;
                default:
                    flags.Add(
                        new ExtractionFlag(
                            "malformed",
                            field,
                            $"The {label} '{one.Text}' is not a date that can be read (a two-digit year or a day that does not exist). Supply {field} as yyyy-MM-dd in the corrections.",
                            true
                        )
                    );
                    return;
            }
        }
        var valid = hits.Where(h => h.Parse.Reading == DateReading.Valid)
            .Select(h => h.Parse.Date!.Value)
            .Distinct()
            .ToList();
        if (valid.Count == 1 && valid.Count == hits.Select(h => h.Parse.Text).Distinct().Count())
        {
            values[field] = Iso(valid[0]);
            return;
        }
        flags.Add(
            Ambiguous(
                field,
                $"The line shows more than one date ({string.Join(", ", hits.Select(h => h.Parse.Text))}), so it is unclear which is the {label}. Supply {field} as yyyy-MM-dd in the corrections."
            )
        );
    }

    private static string Iso(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // --== TEXT FIELDS ==-- //

    private static string TakeLot(string rest, Dictionary<string, string?> values) =>
        Take(LotNumber(), rest, values, "lotNumber");

    private static string TakeManufacturer(string rest, Dictionary<string, string?> values) =>
        Take(Manufacturer(), rest, values, "manufacturer");

    private static string Take(
        Regex pattern,
        string rest,
        Dictionary<string, string?> values,
        string field
    )
    {
        var match = pattern.Match(rest);
        if (!match.Success)
            return rest;
        values[field] = Clean(match.Groups["v"].Value);
        return rest.Remove(match.Index, match.Length).Insert(match.Index, "  ");
    }

    private static void SetText(
        string kind,
        Dictionary<string, string?> values,
        List<ExtractionFlag> flags,
        string field,
        string? text,
        string label
    )
    {
        if (string.IsNullOrEmpty(text))
        {
            if (PetCandidateSchema.Fields(kind).First(f => f.Name == field).Required)
                flags.Add(Missing(field, label));
            return;
        }
        var max = PetCandidateSchema.Fields(kind).First(f => f.Name == field).MaxLength;
        if (text.Length > max)
        {
            flags.Add(
                new ExtractionFlag(
                    "malformed",
                    field,
                    $"The {label} has {text.Length} characters and the most allowed is {max}. Supply a shortened {field} in the corrections.",
                    true
                )
            );
            return;
        }
        values[field] = text;
    }

    private static string? Clean(string text)
    {
        var cleaned = Collapse(text.Replace('|', ' ').Replace(';', ' '));
        cleaned = LeadingLabel().Replace(cleaned, "");
        cleaned = cleaned.Trim(' ', '-', ':', ',', '.', '(', ')');
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string Collapse(string text) => Whitespace().Replace(text, " ").Trim();

    private static ExtractionFlag Missing(string field, string label) =>
        new(
            "missing",
            field,
            $"No {label} was found on this line. Supply {field} in the corrections, or reject this candidate.",
            true
        );

    private static ExtractionFlag Ambiguous(string field, string message) =>
        new("ambiguous", field, message, true);

    // --== SECTIONS ==-- //

    private static string? SectionOf(string plain)
    {
        var name = Continued().Replace(plain, "").TrimEnd(':').Trim().ToLowerInvariant();
        return name switch
        {
            "vaccinations"
            or "vaccination"
            or "immunizations"
            or "immunization"
            or "vaccine history"
            or "vaccination history"
            or "immunization history"
            or "vaccines" => PetCandidateSchema.Vaccination,
            "weights" or "weight" or "weight history" or "weight log" =>
                PetCandidateSchema.Measurement,
            "visits"
            or "visit history"
            or "visit"
            or "encounters"
            or "appointments"
            or "exam history"
            or "visit summary" => PetCandidateSchema.Visit,
            "medications"
            or "medication"
            or "current medications"
            or "medication history"
            or "prescriptions"
            or "medication list" => PetCandidateSchema.Medication,
            "conditions"
            or "medical conditions"
            or "diagnoses"
            or "diagnosis"
            or "problem list"
            or "active problems"
            or "medical history" => PetCandidateSchema.Condition,
            _ => null,
        };
    }

    private static readonly HashSet<string> HeaderWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "date",
        "dates",
        "vaccine",
        "vaccination",
        "next",
        "due",
        "lot",
        "manufacturer",
        "mfr",
        "weight",
        "unit",
        "units",
        "reason",
        "visit",
        "medication",
        "name",
        "dose",
        "frequency",
        "route",
        "start",
        "started",
        "end",
        "ended",
        "status",
        "condition",
        "diagnosis",
        "onset",
        "resolved",
        "notes",
        "clinic",
        "given",
        "administered",
        "number",
        "no",
        "on",
    };

    private static bool IsColumnHeader(string plain)
    {
        var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0
            && words.All(w => HeaderWords.Contains(w.Trim('#', ':', '/', '|')))
            && !plain.Any(char.IsDigit);
    }

    [GeneratedRegex(@"^(?:page\s+\d+(?:\s+of\s+\d+)?|[-_=*.\s|]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseLine();

    [GeneratedRegex(
        @"^(?:patient|pet|animal)(?:\s+name)?\s*[:\-]\s*(?<n>.+?)(?:\s{2,}|\s*\||$)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex PatientLine();

    [GeneratedRegex(
        @"^(?:clinic|hospital|practice)(?:\s+name)?\s*[:\-]\s*(?<n>.+?)(?:\s{2,}|\s*\||$)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex ClinicLine();

    [GeneratedRegex(
        @"^(?:notes?|comments?|owner|owner information|client|client information|billing|invoice|signature|clinic information|patient information|summary|contact|address)\s*:?$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex TerminatorHeading();

    [GeneratedRegex(
        @"^(?:none|nil|n/?a|no\s+(?:known\s+)?\w+(?:\s+\w+){0,4}(?:\s+(?:on file|recorded|found|reported))?\.?)$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex NothingToReport();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    // A table that runs onto the next page often repeats its heading as "Vaccinations (continued)".
    [GeneratedRegex(@"\s*[\(\-]?\s*(?:cont(?:inued|\.)?)\)?\s*:?$", RegexOptions.IgnoreCase)]
    private static partial Regex Continued();

    [GeneratedRegex(
        @"^(?:vaccine|vaccination|name|medication|drug|reason|diagnosis|condition|problem|visit)\s*[:\-]\s*",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex LeadingLabel();

    [GeneratedRegex(
        @"(?<![A-Za-z])(?:lot|batch)\s*(?:no\.?|number|#)?\s*[:#]?\s*(?<v>[A-Za-z0-9][A-Za-z0-9\-]*)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex LotNumber();

    [GeneratedRegex(
        @"(?<![A-Za-z])(?:mfr|mfg|manufacturer)\.?\s*[:\-]?\s*(?<v>.+?)(?=\s{2,}|\s*\||\s+(?:lot|batch)\b|$)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex Manufacturer();

    [GeneratedRegex(
        @"(?<![A-Za-z])(?:for|reason\s*[:\-])\s*(?<v>[^,;|]+?)(?=\s{2,}|\s*\||$)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex MedicationFor();

    [GeneratedRegex(
        @"\b(?<v>\d+(?:\.\d+)?\s*(?:mg/kg|mg/ml|mcg|mg|ml|iu|units?|tablets?|tabs?|capsules?|caps?|drops?|g)\b)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex Dose();

    [GeneratedRegex(
        @"(?<![A-Za-z])(?<v>(?:once|twice|\d+\s*times?)\s+(?:a|per|every)\s+(?:day|week|month)|(?:once|twice)\s+(?:daily|weekly|monthly)|every\s+\d+\s+(?:hours?|days?|weeks?|months?)|daily|weekly|monthly|sid|bid|tid|qid|q\d+h|prn|as needed)\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex Frequency();

    [GeneratedRegex(
        @"(?<![A-Za-z])(?<v>by mouth|po|oral(?:ly)?|topical(?:ly)?|otic|ophthalmic|subcutaneous(?:ly)?|sq|transdermal)\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex Route();

    [GeneratedRegex(
        @"(?<![A-Za-z])status\s*[:\-]\s*(?<v>active|chronic|resolved|ongoing)\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex StatusLabel();

    [GeneratedRegex(
        @"(?:^|(?<=\s{2})|(?<=\|))(?<v>active|chronic|resolved|ongoing)(?=\s{2}|\||\s*$)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex StatusCell();

    [GeneratedRegex(
        @"(?<v>\d{1,4}(?:\.\d{1,3})?)\s*(?<u>kgs?|kilograms?|lbs?|pounds?|oz|ounces?|grams?|g)\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex WeightReading();

    [GeneratedRegex(@"(?<![\d.])\d{1,4}(?:\.\d{1,3})?(?![\d.])")]
    private static partial Regex BareNumber();
}
