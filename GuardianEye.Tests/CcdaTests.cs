using System.Text;
using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>ADR-0018: C-CDA to FHIR conversion. Fixtures are synthetic; no real record is used.</summary>
[Collection("db")]
public class CcdaTests(DbFixture fx)
{
    private const string Header =
        "<?xml version=\"1.0\"?><ClinicalDocument xmlns=\"urn:hl7-org:v3\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><component><structuredBody>";
    private const string Footer = "</structuredBody></component></ClinicalDocument>";

    private static string Section(string loinc, string entries) =>
        $"<component><section><code code=\"{loinc}\"/><text><paragraph ID=\"t1\">Take one tablet daily</paragraph></text>{entries}</section></component>";

    private static string Doc(string suffix, params string[] sections) =>
        Header + string.Concat(sections) + "<!-- " + suffix + " -->" + Footer;

    private static string Problem(string display, string icd, string id) =>
        $"<entry><act><statusCode code=\"active\"/><entryRelationship><observation><id root=\"1.2.3\" extension=\"{id}\"/><effectiveTime><low value=\"20240315\"/></effectiveTime>"
        + $"<value xsi:type=\"CD\" code=\"X1\" codeSystem=\"2.16.840.1.113883.6.96\" displayName=\"{display}\"><translation code=\"{icd}\" codeSystem=\"2.16.840.1.113883.6.90\" displayName=\"{display}\"/></value></observation></entryRelationship></act></entry>";

    private static string Lab(string id, string value, string? unit = "mg/dL") =>
        $"<entry><organizer><code code=\"24323-8\" codeSystem=\"2.16.840.1.113883.6.1\" displayName=\"Metabolic panel\"/><effectiveTime value=\"202403151030-0400\"/><component><observation><id root=\"1.2.3\" extension=\"{id}\"/>"
        + $"<code code=\"2345-7\" codeSystem=\"2.16.840.1.113883.6.1\" displayName=\"Glucose\"/><effectiveTime value=\"202403151030-0400\"/><value xsi:type=\"PQ\" value=\"{value}\"{(unit is null ? "" : $" unit=\"{unit}\"")}/></observation></component></organizer></entry>";

    private static string Med(string id) =>
        $"<entry><substanceAdministration moodCode=\"EVN\"><id root=\"1.2.3\" extension=\"{id}\"/><text><reference value=\"#t1\"/></text><statusCode code=\"active\"/><effectiveTime xsi:type=\"IVL_TS\"><low value=\"20240101\"/></effectiveTime>"
        + "<consumable><manufacturedProduct><manufacturedMaterial><code code=\"197361\" codeSystem=\"2.16.840.1.113883.6.88\" displayName=\"Amlodipine 5 MG\"/></manufacturedMaterial></manufacturedProduct></consumable></substanceAdministration></entry>";

    [Fact]
    public void Problems_labs_and_medications_become_fhir_resources()
    {
        var xml = Doc(
            "a",
            Section("11450-4", Problem("Hypertension", "I10", "p1")),
            Section("30954-2", Lab("l1", "95")),
            Section("10160-0", Med("m1"))
        );
        var result = CcdaConverter.Convert(Encoding.UTF8.GetBytes(xml));
        Assert.Equal(
            new[] { "Condition", "DiagnosticReport", "MedicationStatement", "Observation" },
            result.Resources.Select(r => r.Type).Distinct().Order()
        );
        var cond = JsonDocument
            .Parse(result.Resources.Single(r => r.Type == "Condition").Json)
            .RootElement;
        Assert.Equal("2024-03-15", cond.GetProperty("onsetDateTime").GetString());
        Assert.Equal(
            "http://hl7.org/fhir/sid/icd-10-cm",
            cond.GetProperty("code").GetProperty("coding")[0].GetProperty("system").GetString()
        ); // ICD-10 first
        var obs = JsonDocument
            .Parse(result.Resources.Single(r => r.Type == "Observation").Json)
            .RootElement;
        Assert.Equal(95m, obs.GetProperty("valueQuantity").GetProperty("value").GetDecimal());
        var quantity = obs.GetProperty("valueQuantity");
        Assert.Equal("mg/dL", quantity.GetProperty("unit").GetString());
        Assert.Equal("http://unitsofmeasure.org", quantity.GetProperty("system").GetString());
        Assert.Equal("mg/dL", quantity.GetProperty("code").GetString());
        var sourceCoding = obs.GetProperty("code").GetProperty("coding")[0];
        Assert.Equal("http://loinc.org", sourceCoding.GetProperty("system").GetString());
        Assert.Equal("2345-7", sourceCoding.GetProperty("code").GetString());
        Assert.Equal("Glucose", sourceCoding.GetProperty("display").GetString());
        Assert.Equal("2024-03-15T10:30:00-04:00", obs.GetProperty("effectiveDateTime").GetString());
        var med = JsonDocument
            .Parse(result.Resources.Single(r => r.Type == "MedicationStatement").Json)
            .RootElement;
        Assert.Equal(
            "Take one tablet daily",
            med.GetProperty("dosage")[0].GetProperty("text").GetString()
        ); // narrative reference resolved
    }

    /// <summary>Verifies that a quantity without a source unit receives no invented UCUM values.</summary>
    [Fact]
    public void Ccda_quantity_without_a_unit_does_not_invent_ucum_values()
    {
        var result = CcdaConverter.Convert(
            Encoding.UTF8.GetBytes(
                Doc("no-unit", Section("30954-2", Lab("no-unit-lab", "95", unit: null)))
            )
        );

        var observation = JsonDocument
            .Parse(result.Resources.Single(r => r.Type == "Observation").Json)
            .RootElement;
        var quantity = observation.GetProperty("valueQuantity");
        Assert.False(quantity.TryGetProperty("unit", out _));
        Assert.False(quantity.TryGetProperty("system", out _));
        Assert.False(quantity.TryGetProperty("code", out _));
    }

    /// <summary>Retains unverified source text without adding a UCUM coding.</summary>
    [Theory]
    [InlineData("widgets")]
    [InlineData("mmHg")]
    [InlineData("mg OR mL")]
    [InlineData("mg//dL")]
    [InlineData("mg/")]
    [InlineData("m99999999999999999999")]
    public void Ccda_unverified_units_remain_source_text(string sourceUnit)
    {
        var result = CcdaConverter.Convert(
            Encoding.UTF8.GetBytes(
                Doc("source-unit", Section("30954-2", Lab("source-unit", "95", sourceUnit)))
            )
        );
        using var observation = JsonDocument.Parse(
            Assert.Single(result.Resources, resource => resource.Type == "Observation").Json
        );
        var quantity = observation.RootElement.GetProperty("valueQuantity");

        Assert.Equal(sourceUnit, quantity.GetProperty("unit").GetString());
        Assert.False(quantity.TryGetProperty("system", out _));
        Assert.False(quantity.TryGetProperty("code", out _));
    }

    /// <summary>Keeps the original display and exact code for valid UCUM terms.</summary>
    [Theory]
    [InlineData("mm[Hg]")]
    [InlineData("Cel")]
    [InlineData("10*3/uL")]
    [InlineData("mg/{dose}")]
    public void Ccda_verified_units_retain_original_text_and_coding(string sourceUnit)
    {
        var result = CcdaConverter.Convert(
            Encoding.UTF8.GetBytes(
                Doc("verified-unit", Section("30954-2", Lab("verified-unit", "95", sourceUnit)))
            )
        );
        using var observation = JsonDocument.Parse(
            Assert.Single(result.Resources, resource => resource.Type == "Observation").Json
        );
        var quantity = observation.RootElement.GetProperty("valueQuantity");

        Assert.Equal(sourceUnit, quantity.GetProperty("unit").GetString());
        Assert.Equal("http://unitsofmeasure.org", quantity.GetProperty("system").GetString());
        Assert.Equal(sourceUnit, quantity.GetProperty("code").GetString());
    }

    /// <summary>Checks that both the original unit and its verified coding are retrievable after import.</summary>
    [DbFact]
    public async Task Imported_observations_preserve_source_text_and_only_verified_unit_codes()
    {
        var owner = fx.NewPerson("CcdaUnits");
        var provider = fx.NewHealthProvider("CcdaUnits");
        await using (var setup = fx.Health())
        {
            setup.Providers.Add(provider);
            await setup.SaveChangesAsync();
        }

        var tag = Guid.NewGuid().ToString("N");
        var file = $"units-{tag}.xml";
        var known = Lab("known-" + tag, "95", "mg/dL");
        var unknown = Lab("unknown-" + tag, "96", "synthetic local unit")
            .Replace("202403151030-0400", "202403151130-0400", StringComparison.Ordinal);
        await File.WriteAllTextAsync(
            Path.Combine(fx.DocumentRoot, "Pending", file),
            Doc(tag, Section("30954-2", known + unknown))
        );
        await fx.Get<HealthImporter>()
            .ImportAsync(fx.HouseholdId, owner.Id, provider, "standard", file, null);

        await using var health = fx.Health();
        var observations = await health
            .Resources.Where(record =>
                record.SubjectId == owner.Id && record.ResourceType == "Observation"
            )
            .ToListAsync();
        Assert.Equal(2, observations.Count);

        using var identity = DbFixture.As(owner.Login);
        var tools = fx.Get<GuardianEye.Lens.Health.Tools.HealthTools>();
        var quantities = new Dictionary<decimal, JsonElement>();
        foreach (var observed in observations)
        {
            using var response = JsonDocument.Parse(
                await tools.GetHealthRecord(observed.Id.ToString())
            );
            var resource = response.RootElement.GetProperty("resource");
            var sourceCode = resource.GetProperty("code").GetProperty("coding")[0];
            Assert.Equal("2345-7", sourceCode.GetProperty("code").GetString());
            Assert.Equal("Glucose", sourceCode.GetProperty("display").GetString());

            var quantity = resource.GetProperty("valueQuantity");
            quantities.Add(quantity.GetProperty("value").GetDecimal(), quantity.Clone());
        }

        Assert.Equal("mg/dL", quantities[95].GetProperty("unit").GetString());
        Assert.Equal("http://unitsofmeasure.org", quantities[95].GetProperty("system").GetString());
        Assert.Equal("mg/dL", quantities[95].GetProperty("code").GetString());
        Assert.Equal("synthetic local unit", quantities[96].GetProperty("unit").GetString());
        Assert.False(quantities[96].TryGetProperty("system", out _));
        Assert.False(quantities[96].TryGetProperty("code", out _));
    }

    [Fact]
    public void Ccda_mapped_condition_lab_and_medication_resources_pass_R4_validation()
    {
        var xml = Doc(
            "mapping-validation",
            Section("11450-4", Problem("Synthetic hypertension", "I10", "map-p1")),
            Section("30954-2", Lab("map-l1", "95")),
            Section("10160-0", Med("map-m1"))
        );
        var result = CcdaConverter.Convert(Encoding.UTF8.GetBytes(xml));

        Assert.Equal(4, result.Resources.Count);
        foreach (var mapped in result.Resources)
        {
            var resource = FhirR4.Parse(mapped.Json);
            FhirR4.AssignSubjectIfMissing(resource, "synthetic-person");
            var outcome = FhirR4.Validate(resource);
            Assert.True(
                outcome.Success,
                $"{mapped.Type}: {string.Join("; ", outcome.Issue.Select(i => $"{i.Severity}/{i.Code}/{string.Join(",", i.Location)}: {i.Diagnostics} {i.Details?.Text}"))}"
            );
        }
    }

    [Fact]
    public void Mental_health_content_is_flagged_sensitive_and_ids_are_stable()
    {
        var xml = Doc(
            "b",
            Section(
                "11450-4",
                Problem("Major depressive disorder", "F32.9", "p2")
                    + Problem("Hypertension", "I10", "p3")
            )
        );
        var first = CcdaConverter.Convert(Encoding.UTF8.GetBytes(xml));
        Assert.Contains(first.Resources, r => r.Sensitive && r.Json.Contains("F32.9"));
        Assert.Contains(first.Resources, r => !r.Sensitive && r.Json.Contains("I10"));
        var again = CcdaConverter.Convert(
            Encoding.UTF8.GetBytes(
                Doc(
                    "different document, same facts",
                    Section(
                        "11450-4",
                        Problem("Major depressive disorder", "F32.9", "p2")
                            + Problem("Hypertension", "I10", "p3")
                    )
                )
            )
        );
        Assert.Equal(first.Resources.Select(r => r.Json), again.Resources.Select(r => r.Json)); // identical, so they deduplicate on import
    }

    [Fact]
    public void Unrecognised_entries_and_sections_are_counted_not_invented()
    {
        var xml = Doc(
            "c",
            Section("48768-6", "<entry><act><code code=\"x\"/></act></entry>"),
            Section(
                "11450-4",
                "<entry><act><entryRelationship><observation><value xsi:type=\"CD\" nullFlavor=\"NI\"/></observation></entryRelationship></act></entry>"
            )
        );
        var result = CcdaConverter.Convert(Encoding.UTF8.GetBytes(xml));
        Assert.Empty(result.Resources);
        Assert.Equal(2, result.SkippedEntries);
    }

    [Fact]
    public void Doctype_is_refused()
    {
        var evil =
            "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><ClinicalDocument xmlns=\"urn:hl7-org:v3\">&e;</ClinicalDocument>";
        Assert.False(CcdaConverter.IsClinicalDocument(Encoding.UTF8.GetBytes(evil)));
    }

    [DbFact]
    public async Task Importing_a_ccda_stores_resources_once_and_keeps_the_document()
    {
        var owner = fx.NewPerson();
        Provider prov;
        await using (var db = fx.Health())
        {
            prov = new Provider
            {
                HouseholdId = fx.HouseholdId,
                Name = "CcdaProv-" + Guid.NewGuid().ToString("N")[..8],
                DefaultSensitivity = Sensitivity.Standard,
            };
            db.Providers.Add(prov);
            await db.SaveChangesAsync();
        }
        var id = Guid.NewGuid().ToString("N")[..10];
        void Put(string name, string content) =>
            File.WriteAllText(Path.Combine(fx.DocumentRoot, "Pending", name), content);
        Put(
            "c1.xml",
            Doc(
                "one " + id,
                Section(
                    "11450-4",
                    Problem("Major depressive disorder", "F32.9", "p-" + id)
                        + Problem("Hypertension", "I10", "q-" + id)
                )
            )
        );
        var importer = fx.Get<HealthImporter>();
        var first = await importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            "c1.xml",
            null
        );
        Assert.Equal(5, first.Added); // two conditions, their Provenance records, and the DocumentReference
        // A second document repeating the same facts adds only its own DocumentReference.
        Put(
            "c2.xml",
            Doc(
                "two " + id,
                Section(
                    "11450-4",
                    Problem("Major depressive disorder", "F32.9", "p-" + id)
                        + Problem("Hypertension", "I10", "q-" + id)
                )
            )
        );
        var second = await importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            "c2.xml",
            null
        );
        Assert.Equal(1, second.Added);
        Assert.Equal(2, second.Skipped);
        await using var check = fx.Health();
        var rows = await check
            .Resources.Where(r => r.SubjectId == owner.Id && r.ResourceType == "Condition")
            .ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(Sensitivity.Sensitive, rows.Single(r => r.Code == "F32.9").Sensitivity);
        Assert.Equal(Sensitivity.Standard, rows.Single(r => r.Code == "I10").Sensitivity);
    }
}

public class MedicationFlagTests
{
    [Theory]
    [InlineData("MedicationStatement", "escitalopram (Lexapro) 5 MG tablet", true)]
    [InlineData("MedicationRequest", "AMPHETAMINE-DEXTROAMPHETAMINE 15 MG", true)]
    [InlineData("MedicationStatement", "melatonin 10 MG tablet", false)]
    [InlineData("Condition", "escitalopram", false)]
    [InlineData("MedicationStatement", null, false)]
    public void Psychiatric_medications_are_recognised_by_name(
        string type,
        string? display,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            GuardianEye.Lens.Health.Services.FhirFields.LooksSensitiveMedication(type, display)
        );
}

public class SnapshotTests
{
    [Fact]
    public void A_dated_document_produces_a_snapshot_list_of_what_it_called_current()
    {
        var xml =
            "<?xml version=\"1.0\"?><ClinicalDocument xmlns=\"urn:hl7-org:v3\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><id root=\"9.9\" extension=\"d1\"/><effectiveTime value=\"20240601120000-0400\"/><componentOf><encompassingEncounter><effectiveTime><low value=\"20240301090000-0500\"/></effectiveTime></encompassingEncounter></componentOf><component><structuredBody>"
            + "<component><section><code code=\"10160-0\"/><entry><substanceAdministration moodCode=\"EVN\"><id root=\"1.2.3\" extension=\"m1\"/><statusCode code=\"active\"/><effectiveTime xsi:type=\"IVL_TS\"><low value=\"20240101\"/></effectiveTime>"
            + "<consumable><manufacturedProduct><manufacturedMaterial><code code=\"197361\" codeSystem=\"2.16.840.1.113883.6.88\" displayName=\"Amlodipine 5 MG\"/></manufacturedMaterial></manufacturedProduct></consumable></substanceAdministration></entry></section></component>"
            + "</structuredBody></component></ClinicalDocument>";
        var result = GuardianEye.Lens.Health.Services.CcdaConverter.Convert(
            System.Text.Encoding.UTF8.GetBytes(xml)
        );
        var list = System
            .Text.Json.JsonDocument.Parse(result.Resources.Single(r => r.Type == "List").Json)
            .RootElement;
        Assert.Equal("2024-03-01T09:00:00-05:00", list.GetProperty("date").GetString());
        var med = System
            .Text.Json.JsonDocument.Parse(
                result.Resources.Single(r => r.Type == "MedicationStatement").Json
            )
            .RootElement.GetProperty("id")
            .GetString();
        Assert.Equal(
            "MedicationStatement/" + med,
            list.GetProperty("entry")[0].GetProperty("item").GetProperty("reference").GetString()
        );
    }
}

public class PkceTests
{
    [Fact]
    public void Challenge_matches_the_RFC_7636_example() =>
        Assert.Equal(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            GuardianEye.Lens.Health.Services.Pkce.Challenge(
                "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"
            )
        );

    [Fact]
    public void Verifiers_are_long_unique_and_url_safe()
    {
        var a = GuardianEye.Lens.Health.Services.Pkce.NewVerifier();
        var b = GuardianEye.Lens.Health.Services.Pkce.NewVerifier();
        Assert.NotEqual(a, b);
        Assert.InRange(a.Length, 43, 128);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
    }
}
