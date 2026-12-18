using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Fhir.Metrics;
using GuardianEye.Core.Tools;

namespace GuardianEye.Lens.Health.Services;

/// <summary>One FHIR R4 resource produced from a C-CDA entry. Sensitive is a hint from the content (ICD-10 chapter F, mental status).</summary>
public sealed record CcdaResource(string Type, string Json, bool Sensitive);

public sealed record CcdaResult(
    IReadOnlyList<CcdaResource> Resources,
    int SkippedEntries,
    IReadOnlyList<string> Warnings
);

/// <summary>
/// Converts a C-CDA ClinicalDocument (the XML that patient portals export) into FHIR R4 resources, structurally and
/// conservatively: only entries with a recognizable code are converted, nothing is inferred, and narrative-only sections
/// (notes, instructions, care team, insurance, plan of treatment) stay in the source document. Ids are derived from the
/// entry's own identifier, so the same fact repeated in many documents produces identical resources that deduplicate.
/// </summary>
public static class CcdaConverter
{
    private static readonly XNamespace H = "urn:hl7-org:v3";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private static readonly Lazy<SystemOfUnits> Ucum = new(UCUM.Load);

    // Firely can parse a valid prefix and ignore a malformed separator or suffix.
    // Check the complete expression before asking Firely to resolve its unit terms.
    private static readonly Regex CompleteUcumExpression = new(
        @"\A/?(?:[^\s./{}]+|\{[^{}]*\})+(?:[./](?:[^\s./{}]+|\{[^{}]*\})+)*\z",
        RegexOptions.NonBacktracking
    );

    private static readonly Dictionary<string, string> Systems = new()
    {
        ["2.16.840.1.113883.6.1"] = "http://loinc.org",
        ["2.16.840.1.113883.6.96"] = "http://snomed.info/sct",
        ["2.16.840.1.113883.6.88"] = "http://www.nlm.nih.gov/research/umls/rxnorm",
        ["2.16.840.1.113883.6.90"] = "http://hl7.org/fhir/sid/icd-10-cm",
        ["2.16.840.1.113883.6.3"] = "http://hl7.org/fhir/sid/icd-10",
        ["2.16.840.1.113883.6.103"] = "http://hl7.org/fhir/sid/icd-9-cm",
        ["2.16.840.1.113883.6.12"] = "http://www.ama-assn.org/go/cpt",
        ["2.16.840.1.113883.6.69"] = "http://hl7.org/fhir/sid/ndc",
        ["2.16.840.1.113883.12.292"] = "http://hl7.org/fhir/sid/cvx",
    };

    private static bool IsVerifiedUcumUnit(string unit)
    {
        if (!CompleteUcumExpression.IsMatch(unit))
            return false;

        try
        {
            Ucum.Value.Metric(unit);
            return true;
        }
        catch (Exception error)
            when (error is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    public static bool IsClinicalDocument(byte[] xml)
    {
        try
        {
            return Load(xml).Root?.Name == H + "ClinicalDocument";
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static XDocument Load(byte[] xml)
    {
        using var ms = new MemoryStream(xml);
        using var reader = XmlReader.Create(
            ms,
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }
        );
        return XDocument.Load(reader);
    }

    public static CcdaResult Convert(byte[] xml)
    {
        var doc = Load(xml);
        var warnings = new List<string>();
        if (doc.Root?.Name != H + "ClinicalDocument")
            throw new ToolException(
                "The file is XML but not a C-CDA ClinicalDocument, so nothing was imported. Export the record as a C-CDA or FHIR file from the health system's portal and retry."
            );
        var ctx = new Ctx(doc);

        foreach (var section in doc.Descendants(H + "section"))
        {
            var code = (string?)section.Element(H + "code")?.Attribute("code");
            var entries = section.Elements(H + "entry").ToList();
            ctx.SectionRefs.Clear();
            foreach (var entry in entries)
            {
                var main = entry.Elements().FirstOrDefault();
                if (main is null)
                    continue;
                var before = ctx.Out.Count;
                switch (code)
                {
                    case "11450-4":
                        Problem(ctx, main);
                        break;
                    case "48765-2":
                        Allergy(ctx, main);
                        break;
                    case "10160-0":
                    case "10183-2":
                        Medication(ctx, main, "MedicationStatement");
                        break;
                    case "29549-3":
                        Medication(ctx, main, "MedicationAdministration");
                        break;
                    case "66149-6":
                        Medication(ctx, main, "MedicationRequest");
                        break;
                    case "30954-2":
                        Observations(ctx, main, "laboratory", false, report: true);
                        break;
                    case "8716-3":
                        Observations(ctx, main, "vital-signs", false, report: false);
                        break;
                    case "29762-2":
                        Observations(ctx, main, "social-history", false, report: false);
                        break;
                    case "47420-5":
                        Observations(ctx, main, "survey", false, report: false);
                        break;
                    case "10190-7":
                        Observations(ctx, main, "exam", true, report: false);
                        break;
                    case "11369-6":
                        Immunization(ctx, main);
                        break;
                    case "47519-4":
                        Procedure(ctx, main);
                        break;
                    case "46240-8":
                        Encounter(ctx, main);
                        break;
                    default:
                        break;
                }
                if (ctx.Out.Count == before)
                    ctx.Skipped++;
            }
            // A snapshot of what this document listed as current in the section. Documents repeat history, so "what is
            // current" is only knowable from the newest document's list, never from the individual resources.
            if (code is "10160-0" or "11450-4" or "48765-2" && ctx.SectionRefs.Count > 0)
                ctx.AddSnapshot(doc, code, ctx.SectionRefs.Distinct().ToList());
        }
        return new CcdaResult(ctx.Out, ctx.Skipped, warnings);
    }

    // --== Sections ==-- //

    private static void Problem(Ctx c, XElement act)
    {
        var obs = act.Elements(H + "entryRelationship").Elements(H + "observation").FirstOrDefault()
            ?? (act.Name == H + "observation" ? act : null);
        if (obs is null || (string?)obs.Attribute("negationInd") == "true")
            return;
        var (concept, sensitive) = c.Concept(obs.Element(H + "value"));
        if (concept is null)
            return;
        var status = (string?)act.Element(H + "statusCode")?.Attribute("code");
        var (low, high) = Period(obs.Element(H + "effectiveTime"));
        var clinical =
            high is not null || status == "completed" ? "resolved"
            : status is "suspended" or "aborted" ? "inactive"
            : "active";
        var o = new Obj
        {
            ["resourceType"] = "Condition",
            ["id"] = c.Id(obs, concept.Text + low),
            ["clinicalStatus"] = Coding(
                "http://terminology.hl7.org/CodeSystem/condition-clinical",
                clinical
            ),
        };
        o.Set("code", concept.Json);
        o.Set("onsetDateTime", low);
        o.Set("abatementDateTime", high);
        c.Add("Condition", o, sensitive);
    }

    private static void Allergy(Ctx c, XElement act)
    {
        var obs = act.Elements(H + "entryRelationship")
            .Elements(H + "observation")
            .FirstOrDefault();
        if (obs is null)
            return;
        var (concept, sensitive) = c.Concept(
            obs.Descendants(H + "playingEntity").Elements(H + "code").FirstOrDefault()
                ?? obs.Element(H + "value")
        );
        if (concept is null)
            return;
        var status = (string?)act.Element(H + "statusCode")?.Attribute("code");
        var (low, _) = Period(obs.Element(H + "effectiveTime"));
        var o = new Obj
        {
            ["resourceType"] = "AllergyIntolerance",
            ["id"] = c.Id(obs, concept.Text + low),
            ["clinicalStatus"] = Coding(
                "http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical",
                status == "completed" ? "resolved"
                    : status is "suspended" or "aborted" ? "inactive"
                    : "active"
            ),
        };
        o.Set("code", concept.Json);
        o.Set("onsetDateTime", low);
        var reactions = new List<object>();
        foreach (var r in obs.Elements(H + "entryRelationship").Elements(H + "observation"))
        {
            var (m, _) = c.Concept(r.Element(H + "value"));
            if (m is not null && r != obs)
                reactions.Add(new Obj { ["manifestation"] = new[] { m.Json } });
        }
        if (reactions.Count > 0)
            o["reaction"] = reactions;
        c.Add("AllergyIntolerance", o, sensitive);
    }

    private static void Medication(Ctx c, XElement sa, string type)
    {
        if (sa.Name != H + "substanceAdministration")
            return;
        var product = sa.Element(H + "consumable")
            ?.Element(H + "manufacturedProduct")
            ?.Element(H + "manufacturedMaterial")
            ?.Element(H + "code");
        var (concept, sensitive) = c.Concept(product);
        if (concept is null)
            return;
        var status = (string?)sa.Element(H + "statusCode")?.Attribute("code");
        var effective = sa.Elements(H + "effectiveTime")
            .FirstOrDefault(e =>
                (string?)e.Attribute(Xsi + "type") == "IVL_TS" || e.Element(H + "low") != null
            )
            ?? sa.Element(H + "effectiveTime");
        var (low, high) = Period(effective);
        var o = new Obj { ["resourceType"] = type, ["id"] = c.Id(sa, concept.Text + low + high) };
        o["medicationCodeableConcept"] = concept.Json;
        var sig = c.NarrativeText(sa.Element(H + "text"));
        var dosage = new List<object>();
        if (sig is not null)
            dosage.Add(new Obj { ["text"] = sig });
        switch (type)
        {
            case "MedicationStatement":
                o["status"] = status switch
                {
                    "completed" => "completed",
                    "aborted" => "stopped",
                    "suspended" => "on-hold",
                    "cancelled" => "not-taken",
                    "active" => "active",
                    _ => high is not null ? "completed" : "active",
                };
                o["subject"] = new Obj { ["display"] = "patient" };
                if (low is not null || high is not null)
                {
                    var p = new Obj();
                    p.Set("start", low);
                    p.Set("end", high);
                    o["effectivePeriod"] = p;
                }
                if (dosage.Count > 0)
                    o["dosage"] = dosage;
                break;
            case "MedicationAdministration":
                o["status"] = "completed";
                o["subject"] = new Obj { ["display"] = "patient" };
                o.Set("effectiveDateTime", low ?? high);
                if (sig is not null)
                    o["dosage"] = new Obj { ["text"] = sig };
                break;
            default: // MedicationRequest
                o["status"] =
                    status is "completed" ? "completed"
                    : status is "aborted" or "cancelled" ? "stopped"
                    : "active";
                o["intent"] = "order";
                o["subject"] = new Obj { ["display"] = "patient" };
                o.Set("authoredOn", low);
                if (dosage.Count > 0)
                    o["dosageInstruction"] = dosage;
                break;
        }
        c.Add(type, o, sensitive);
    }

    private static void Observations(
        Ctx c,
        XElement main,
        string category,
        bool sensitive,
        bool report
    )
    {
        if (main.Name == H + "observation")
        {
            Observation(c, main, category, sensitive);
            return;
        }
        if (main.Name != H + "organizer")
            return;
        var ids = new List<string>();
        foreach (var comp in main.Elements(H + "component").Elements(H + "observation"))
            if (Observation(c, comp, category, sensitive) is { } id)
                ids.Add(id);
        if (!report || ids.Count == 0)
            return;
        var (panel, panelSensitive) = c.Concept(main.Element(H + "code"));
        if (panel is null)
            return;
        var (low, high) = Period(main.Element(H + "effectiveTime"));
        var o = new Obj
        {
            ["resourceType"] = "DiagnosticReport",
            ["id"] = c.Id(main, panel.Text + low + string.Join(",", ids)),
            ["status"] = "final",
            ["category"] = new[]
            {
                new Obj
                {
                    ["coding"] = new[]
                    {
                        new Obj
                        {
                            ["system"] = "http://terminology.hl7.org/CodeSystem/v2-0074",
                            ["code"] = "LAB",
                        },
                    },
                },
            },
            ["code"] = panel.Json,
            ["result"] = ids.Select(i => new Obj { ["reference"] = "Observation/" + i }).ToList(),
        };
        o.Set("effectiveDateTime", low ?? high);
        c.Add("DiagnosticReport", o, sensitive || panelSensitive);
    }

    private static string? Observation(Ctx c, XElement obs, string category, bool sensitive)
    {
        var (concept, codeSensitive) = c.Concept(obs.Element(H + "code"));
        if (concept is null)
            return null;
        var (low, high) = Period(obs.Element(H + "effectiveTime"));
        var value = obs.Element(H + "value");
        var o = new Obj { ["resourceType"] = "Observation", ["status"] = "final" };
        o["category"] = new[]
        {
            new Obj
            {
                ["coding"] = new[]
                {
                    new Obj
                    {
                        ["system"] = "http://terminology.hl7.org/CodeSystem/observation-category",
                        ["code"] = category,
                    },
                },
            },
        };
        o["code"] = concept.Json;
        o.Set("effectiveDateTime", low ?? high);
        var valueText = "";
        if (value is not null)
        {
            var type = (string?)value.Attribute(Xsi + "type");
            switch (type)
            {
                case "PQ"
                    when decimal.TryParse(
                        (string?)value.Attribute("value"),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var n
                    ):
                    var q = new Obj { ["value"] = n };
                    var unit = (string?)value.Attribute("unit");
                    if (!string.IsNullOrWhiteSpace(unit))
                    {
                        q["unit"] = unit;
                        if (IsVerifiedUcumUnit(unit))
                        {
                            q["system"] = "http://unitsofmeasure.org";
                            q["code"] = unit;
                        }
                    }
                    o["valueQuantity"] = q;
                    valueText = n.ToString(CultureInfo.InvariantCulture);
                    break;
                case "INT" when long.TryParse((string?)value.Attribute("value"), out var i):
                    o["valueInteger"] = i;
                    valueText = i.ToString(CultureInfo.InvariantCulture);
                    break;
                case "CD" or "CE" or "CV":
                    var (vc, vs) = c.Concept(value);
                    if (vc is not null)
                    {
                        o["valueCodeableConcept"] = vc.Json;
                        valueText = vc.Text;
                        codeSensitive |= vs;
                    }
                    break;
                default:
                    var text = c.NarrativeText(value) ?? (string?)value.Attribute("value");
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        o["valueString"] = text;
                        valueText = text;
                    }
                    break;
            }
        }
        var (interp, _) = c.Concept(obs.Element(H + "interpretationCode"));
        if (interp is not null)
            o["interpretation"] = new[] { interp.Json };
        var range = c.NarrativeText(
            obs.Element(H + "referenceRange")?.Element(H + "observationRange")?.Element(H + "text")
        );
        if (range is not null)
            o["referenceRange"] = new[] { new Obj { ["text"] = range } };
        if (valueText.Length == 0 && low is null && high is null)
            return null; // a code with no value and no date carries no fact
        var id = c.Id(obs, concept.Text + low + valueText);
        o["id"] = id;
        c.Add("Observation", o, sensitive || codeSensitive);
        return id;
    }

    private static void Immunization(Ctx c, XElement sa)
    {
        if (
            sa.Name != H + "substanceAdministration"
            || (string?)sa.Attribute("negationInd") == "true"
        )
            return;
        var (concept, sensitive) = c.Concept(
            sa.Element(H + "consumable")
                ?.Element(H + "manufacturedProduct")
                ?.Element(H + "manufacturedMaterial")
                ?.Element(H + "code")
        );
        var (low, _) = Period(sa.Element(H + "effectiveTime"));
        if (concept is null || low is null)
            return;
        c.Add(
            "Immunization",
            new Obj
            {
                ["resourceType"] = "Immunization",
                ["id"] = c.Id(sa, concept.Text + low),
                ["status"] = "completed",
                ["vaccineCode"] = concept.Json,
                ["occurrenceDateTime"] = low,
                ["patient"] = new Obj { ["display"] = "patient" },
            },
            sensitive
        );
    }

    private static void Procedure(Ctx c, XElement p)
    {
        var (concept, sensitive) = c.Concept(p.Element(H + "code"));
        if (concept is null)
            return;
        var (low, high) = Period(p.Element(H + "effectiveTime"));
        var o = new Obj
        {
            ["resourceType"] = "Procedure",
            ["id"] = c.Id(p, concept.Text + low),
            ["status"] = "completed",
            ["code"] = concept.Json,
        };
        o["subject"] = new Obj { ["display"] = "patient" };
        if (high is null)
            o.Set("performedDateTime", low);
        else
        {
            var per = new Obj();
            per.Set("start", low);
            per.Set("end", high);
            o["performedPeriod"] = per;
        }
        c.Add("Procedure", o, sensitive);
    }

    private static void Encounter(Ctx c, XElement e)
    {
        var enc = e.Name == H + "encounter" ? e : e.Descendants(H + "encounter").FirstOrDefault();
        if (enc is null)
            return;
        var (concept, sensitive) = c.Concept(enc.Element(H + "code"));
        var (low, high) = Period(enc.Element(H + "effectiveTime"));
        if (concept is null && low is null)
            return;
        var o = new Obj
        {
            ["resourceType"] = "Encounter",
            ["id"] = c.Id(enc, (concept?.Text ?? "") + low),
            ["status"] = "finished",
        };
        o["class"] = new Obj
        {
            ["system"] = "http://terminology.hl7.org/CodeSystem/v3-ActCode",
            ["code"] = "AMB",
        };
        if (concept is not null)
            o["type"] = new[] { concept.Json };
        if (low is not null || high is not null)
        {
            var per = new Obj();
            per.Set("start", low);
            per.Set("end", high);
            o["period"] = per;
        }
        c.Add("Encounter", o, sensitive);
    }

    // --== Helpers ==-- //

    private static Obj Coding(string system, string code) =>
        new()
        {
            ["coding"] = new[]
            {
                new Obj { ["system"] = system, ["code"] = code },
            },
        };

    /// <summary>HL7 TS (yyyyMMdd[HHmm[ss]][+zzzz]) to a FHIR date or dateTime.</summary>
    internal static string? Time(string? ts)
    {
        if (string.IsNullOrWhiteSpace(ts))
            return null;
        var m = System.Text.RegularExpressions.Regex.Match(
            ts.Trim(),
            @"^(\d{4})(\d{2})?(\d{2})?(\d{2})?(\d{2})?(\d{2})?(?:\.\d+)?([+-]\d{4})?$"
        );
        if (!m.Success)
            return null;
        var y = m.Groups[1].Value;
        if (!m.Groups[2].Success)
            return y;
        if (!m.Groups[3].Success)
            return $"{y}-{m.Groups[2].Value}";
        var date = $"{y}-{m.Groups[2].Value}-{m.Groups[3].Value}";
        if (!m.Groups[4].Success || !m.Groups[5].Success)
            return date;
        var sec = m.Groups[6].Success ? m.Groups[6].Value : "00";
        var tz = m.Groups[7].Success ? m.Groups[7].Value.Insert(3, ":") : "Z";
        return $"{date}T{m.Groups[4].Value}:{m.Groups[5].Value}:{sec}{tz}";
    }

    private static (string? Low, string? High) Period(XElement? et)
    {
        if (et is null)
            return (null, null);
        var single = Time((string?)et.Attribute("value"));
        if (single is not null)
            return (single, null);
        return (
            Time((string?)et.Element(H + "low")?.Attribute("value")),
            Time((string?)et.Element(H + "high")?.Attribute("value"))
        );
    }

    private sealed record Coded(Obj Json, string Text);

    private sealed class Obj : Dictionary<string, object?>
    {
        public void Set(string key, object? value)
        {
            if (value is not null)
                this[key] = value;
        }
    }

    private sealed class Ctx
    {
        private readonly Dictionary<string, XElement> _byId = new();
        public readonly List<CcdaResource> Out = [];
        public int Skipped;

        public Ctx(XDocument doc)
        {
            foreach (var e in doc.Descendants())
                if ((string?)e.Attribute("ID") is { Length: > 0 } id)
                    _byId.TryAdd(id, e);
        }

        public readonly List<string> SectionRefs = [];

        public void Add(string type, Obj o, bool sensitive)
        {
            Out.Add(new CcdaResource(type, JsonSerializer.Serialize(o), sensitive));
            if (
                o.TryGetValue("id", out var id)
                && id is string s
                && type is "Condition" or "AllergyIntolerance" or "MedicationStatement"
            )
                SectionRefs.Add($"{type}/{s}");
        }

        public void AddSnapshot(XDocument doc, string section, List<string> refs)
        {
            var root = doc.Root!;
            var docId = root.Element(H + "id");
            // Portals stamp every export with the moment it was generated, so a per-visit document is dated by its visit
            // (a list from that visit), while a whole-record summary has no visit and keeps the export time (a list as of now).
            var visit = root.Element(H + "componentOf")
                ?.Element(H + "encompassingEncounter")
                ?.Element(H + "effectiveTime");
            var date = Time(
                (string?)visit?.Attribute("value")
                    ?? (string?)visit?.Element(H + "low")?.Attribute("value")
                    ?? (string?)root.Element(H + "effectiveTime")?.Attribute("value")
            );
            if (date is null)
                return; // without a date it cannot be ranked against other snapshots
            var title = section switch
            {
                "10160-0" => "Medications",
                "11450-4" => "Problems",
                _ => "Allergies",
            };
            var basis =
                $"snapshot|{(string?)docId?.Attribute("root")}|{(string?)docId?.Attribute("extension")}|{section}";
            var o = new Obj
            {
                ["resourceType"] = "List",
                ["id"] =
                    "c-"
                    + System
                        .Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis)))
                        .ToLowerInvariant()[..24],
                ["status"] = "current",
                ["mode"] = "snapshot",
                ["title"] = title + " listed in a document",
                ["code"] = new Obj
                {
                    ["coding"] = new[]
                    {
                        new Obj { ["system"] = "http://loinc.org", ["code"] = section },
                    },
                },
                ["date"] = date,
                ["entry"] = refs.Select(r => new Obj { ["item"] = new Obj { ["reference"] = r } })
                    .ToList(),
            };
            Out.Add(new CcdaResource("List", JsonSerializer.Serialize(o), false));
        }

        /// <summary>Stable id from the entry's own identifier; falls back to a hash of the given content.</summary>
        public string Id(XElement entry, string fallback)
        {
            var id = entry.Elements(H + "id").FirstOrDefault(i => i.Attribute("root") != null);
            var basis = id is not null
                ? $"{(string?)id.Attribute("root")}|{(string?)id.Attribute("extension")}"
                : "content|" + entry.Name.LocalName + "|" + fallback;
            return "c-"
                + System
                    .Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis)))
                    .ToLowerInvariant()[..24];
        }

        /// <summary>Text of a narrative reference (#id) or inline text/value, whitespace-normalized.</summary>
        public string? NarrativeText(XElement? e)
        {
            if (e is null)
                return null;
            var reference = (string?)e.Element(H + "reference")?.Attribute("value");
            string? text = null;
            if (
                reference is { Length: > 1 }
                && reference[0] == '#'
                && _byId.TryGetValue(reference[1..], out var target)
            )
                text = target.Value;
            else if (!e.HasElements)
                text = e.Value;
            if (text is null)
                return null;
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
            return text.Length == 0 ? null
                : text.Length > 500 ? text[..500]
                : text;
        }

        /// <summary>A CodeableConcept from a CD/CE element and its translations. ICD-10 codings come first so sensitivity is recognised.</summary>
        public (Coded? Concept, bool Sensitive) Concept(XElement? e)
        {
            if (
                e is null
                || (string?)e.Attribute("nullFlavor") is not null
                    && e.Attribute("code") is null
                    && !e.Elements(H + "translation").Any()
            )
                return (null, false);
            var codings = new List<Obj>();
            string? first = null;
            foreach (var el in new[] { e }.Concat(e.Elements(H + "translation")))
            {
                var code = (string?)el.Attribute("code");
                if (string.IsNullOrWhiteSpace(code))
                    continue;
                var oid = (string?)el.Attribute("codeSystem");
                var co = new Obj { ["code"] = code };
                co.Set(
                    "system",
                    oid is not null && Systems.TryGetValue(oid, out var s) ? s
                        : oid is null ? null
                        : "urn:oid:" + oid
                );
                var display = (string?)el.Attribute("displayName");
                co.Set("display", display);
                first ??= display;
                codings.Add(co);
            }
            var text = (string?)e.Attribute("displayName")
                ?? NarrativeText(e.Element(H + "originalText"))
                ?? first;
            if (codings.Count == 0 && text is null)
                return (null, false);
            codings = codings
                .OrderBy(c =>
                    c.TryGetValue("system", out var s)
                    && s as string == "http://hl7.org/fhir/sid/icd-10-cm"
                        ? 0
                        : 1
                )
                .ToList();
            var sensitive = codings.Any(c =>
                FhirFields.LooksSensitive(
                    c.GetValueOrDefault("system") as string,
                    c.GetValueOrDefault("code") as string
                )
            );
            var json = new Obj();
            if (codings.Count > 0)
                json["coding"] = codings;
            json.Set("text", text);
            return (
                new Coded(
                    json,
                    text ?? (codings.FirstOrDefault()?.GetValueOrDefault("code") as string) ?? ""
                ),
                sensitive
            );
        }
    }
}
