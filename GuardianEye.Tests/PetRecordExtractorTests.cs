using GuardianEye.Core.Tools;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;

namespace GuardianEye.Tests;

/// <summary>
/// The PDF reader and the rule-based extractor: they propose only what a line states, and flag anything missing, ambiguous or
/// malformed instead of guessing. Every document is a synthetic PDF built in memory, and no database is needed.
/// </summary>
public class PetRecordExtractorTests
{
    private static ExtractionOutcome Extract(string[] lines, params string[] names) =>
        PetRecordExtractor.Extract(
            PetPdfReader.Read(SyntheticPetPdf.Build(lines), "synthetic.pdf"),
            names.Length == 0 ? ["Pixel"] : names
        );

    private static ProposedCandidate One(ExtractionOutcome outcome, string kind) =>
        Assert.Single(outcome.Candidates, c => c.Kind == kind);

    [Fact]
    public void Clear_values_are_proposed_with_their_page_and_source_line()
    {
        var outcome = Extract(SyntheticPetPdf.ClearRecord());

        Assert.Equal(6, outcome.Candidates.Count);
        Assert.All(outcome.Candidates, c => Assert.Empty(c.Flags));

        var rabies = Assert.Single(outcome.Candidates, c =>
            c.Values.GetValueOrDefault("vaccine") == "Rabies"
        );
        Assert.Equal("2026-02-03", rabies.Values["administeredOn"]);
        Assert.Equal("2027-02-03", rabies.Values["nextDueOn"]);
        Assert.Equal("A1B2C3", rabies.Values["lotNumber"]);
        Assert.Equal(1, rabies.Page);
        Assert.Contains("Rabies", rabies.Excerpt);
        Assert.Contains("A1B2C3", rabies.Excerpt);

        var fvrcp = Assert.Single(outcome.Candidates, c =>
            c.Values.GetValueOrDefault("vaccine") == "FVRCP"
        );
        Assert.Equal("2026-02-03", fvrcp.Values["administeredOn"]);
        Assert.Null(fvrcp.Values["nextDueOn"]);

        var weight = One(outcome, "measurement");
        Assert.Equal("weight", weight.Values["kind"]);
        Assert.Equal("11.4", weight.Values["value"]);
        Assert.Equal("lb", weight.Values["unit"]);
        Assert.Equal("2026-02-03", weight.Values["observedOn"]);

        var visit = One(outcome, "visit");
        Assert.Equal("Annual exam and vaccines", visit.Values["reason"]);
        Assert.Equal("Example Animal Clinic", visit.Values["clinic"]);

        var medication = One(outcome, "medication");
        Assert.Equal("Gabapentin", medication.Values["name"]);
        Assert.Equal("100 mg", medication.Values["dose"]);
        Assert.Equal("twice daily", medication.Values["frequency"]);
        Assert.Equal("2026-01-10", medication.Values["startedOn"]);

        var condition = One(outcome, "condition");
        Assert.Equal("Chronic kidney disease", condition.Values["name"]);
        Assert.Equal("Chronic", condition.Values["status"]);
        Assert.Equal("2025-06-01", condition.Values["onsetOn"]);
    }

    [Fact]
    public void Page_numbers_follow_the_page_a_line_is_on()
    {
        var pdf = SyntheticPetPdf.Build(
            ["Vaccinations", "Rabies  2026-02-03"],
            ["Weights", "2026-03-04  12 lb"]
        );

        var outcome = PetRecordExtractor.Extract(
            PetPdfReader.Read(pdf, "synthetic.pdf"),
            ["Pixel"]
        );

        Assert.Equal(1, One(outcome, "vaccination").Page);
        Assert.Equal(2, One(outcome, "measurement").Page);
    }

    [Fact]
    public void A_date_that_reads_two_ways_is_left_empty_and_flagged_ambiguous()
    {
        var outcome = Extract(["Vaccinations", "Rabies  03/04/2026"]);

        var rabies = One(outcome, "vaccination");
        Assert.Equal("Rabies", rabies.Values["vaccine"]);
        Assert.Null(rabies.Values["administeredOn"]);
        var flag = Assert.Single(rabies.Flags);
        Assert.Equal(("ambiguous", "administeredOn", true), (flag.Code, flag.Field, flag.Blocking));
        Assert.Contains("2026-03-04", flag.Message);
        Assert.Contains("2026-04-03", flag.Message);
        Assert.Contains("administeredOn", flag.Message);
    }

    [Fact]
    public void A_numeric_date_with_a_day_above_twelve_has_one_meaning()
    {
        var outcome = Extract(["Vaccinations", "Rabies  02/13/2026", "Bordetella  13/02/2026"]);

        Assert.All(outcome.Candidates, c => Assert.Equal("2026-02-13", c.Values["administeredOn"]));
        Assert.All(outcome.Candidates, c => Assert.Empty(c.Flags));
    }

    [Fact]
    public void A_two_digit_year_is_malformed_not_guessed()
    {
        var outcome = Extract(["Vaccinations", "Rabies  02/03/26"]);

        var rabies = One(outcome, "vaccination");
        Assert.Null(rabies.Values["administeredOn"]);
        var flag = Assert.Single(rabies.Flags);
        Assert.Equal("malformed", flag.Code);
        Assert.Equal("administeredOn", flag.Field);
        Assert.Equal("Rabies", rabies.Values["vaccine"]);
    }

    [Fact]
    public void A_date_that_does_not_exist_is_malformed()
    {
        var outcome = Extract(["Visits", "2026-02-30  Recheck"]);

        var visit = One(outcome, "visit");
        Assert.Null(visit.Values["date"]);
        Assert.Equal("malformed", Assert.Single(visit.Flags).Code);
    }

    [Fact]
    public void Two_unlabelled_dates_are_ambiguous_because_the_roles_cannot_be_told_apart()
    {
        var outcome = Extract(["Vaccinations", "Rabies  2026-02-03  2027-02-03"]);

        var rabies = One(outcome, "vaccination");
        Assert.Null(rabies.Values["administeredOn"]);
        Assert.Null(rabies.Values["nextDueOn"]);
        var flag = Assert.Single(rabies.Flags);
        Assert.Equal(("ambiguous", "administeredOn"), (flag.Code, flag.Field));
        Assert.Contains("2026-02-03", flag.Message);
        Assert.Contains("2027-02-03", flag.Message);
    }

    [Fact]
    public void A_missing_date_or_name_is_flagged_missing_for_the_user_to_supply()
    {
        var outcome = Extract([
            "Vaccinations",
            "Rabies",
            "2026-02-03",
            "Weights",
            "Pixel was weighed",
        ]);

        var noDate = Assert.Single(outcome.Candidates, c =>
            c.Values.GetValueOrDefault("vaccine") == "Rabies"
        );
        Assert.Equal(("missing", "administeredOn"), (noDate.Flags[0].Code, noDate.Flags[0].Field));
        var noName = Assert.Single(outcome.Candidates, c =>
            c.Kind == "vaccination" && c.Values["vaccine"] is null
        );
        Assert.Equal("2026-02-03", noName.Values["administeredOn"]);
        Assert.Equal("missing", Assert.Single(noName.Flags).Code);
        Assert.Contains("vaccine", noName.Flags[0].Message);
        var noWeight = One(outcome, "measurement");
        Assert.Contains(noWeight.Flags, f => f is { Code: "missing", Field: "value" });
        Assert.Contains(noWeight.Flags, f => f is { Code: "missing", Field: "observedOn" });
    }

    [Fact]
    public void A_weight_without_a_unit_is_flagged_because_it_could_be_kg_or_lb()
    {
        var outcome = Extract(["Weights", "2026-02-03  11.4"]);

        var weight = One(outcome, "measurement");
        Assert.Equal("11.4", weight.Values["value"]);
        Assert.Null(weight.Values["unit"]);
        Assert.Contains(weight.Flags, f =>
            f is { Code: "ambiguous", Field: "unit", Blocking: true }
        );
    }

    [Fact]
    public void Two_different_weights_on_one_line_are_ambiguous_but_the_same_weight_in_two_units_is_not()
    {
        var outcome = Extract([
            "Weights",
            "2026-02-03  11.4 lb  14 kg",
            "2026-03-03  11.4 lb  5.17 kg",
        ]);

        var ambiguous = Assert.Single(outcome.Candidates, c =>
            c.Values["observedOn"] == "2026-02-03"
        );
        Assert.Null(ambiguous.Values["value"]);
        Assert.Contains(ambiguous.Flags, f => f is { Code: "ambiguous", Field: "value" });
        var fine = Assert.Single(outcome.Candidates, c => c.Values["observedOn"] == "2026-03-03");
        Assert.Equal("11.4", fine.Values["value"]);
        Assert.Empty(fine.Flags);
    }

    [Fact]
    public void A_line_under_another_patients_heading_is_flagged_for_confirmation()
    {
        var outcome = Extract([
            "Patient: Pixel",
            "Vaccinations",
            "Rabies  2026-02-03",
            "Patient: Someone Else",
            "Rabies  2026-02-04",
        ]);

        Assert.Empty(
            Assert.Single(outcome.Candidates, c => c.Values["administeredOn"] == "2026-02-03").Flags
        );
        var other = Assert.Single(outcome.Candidates, c =>
            c.Values["administeredOn"] == "2026-02-04"
        );
        var flag = Assert.Single(other.Flags);
        Assert.Equal(("patient-mismatch", false), (flag.Code, flag.Blocking));
        Assert.Contains("Someone Else", flag.Message);
    }

    [Fact]
    public void A_patient_heading_with_the_species_still_names_the_pet()
    {
        var outcome = Extract(
            ["Patient: Pixel (Feline, DSH)", "Weights", "2026-02-03  11.4 lb"],
            "Pixel"
        );

        Assert.Empty(One(outcome, "measurement").Flags);
    }

    [Fact]
    public void An_alias_counts_as_the_pet_name()
    {
        var outcome = Extract(["Patient: Pix", "Weights", "2026-02-03  11.4 lb"], "Pixel", "Pix");

        Assert.Empty(One(outcome, "measurement").Flags);
    }

    [Fact]
    public void A_line_repeated_on_every_page_is_proposed_once()
    {
        var pdf = SyntheticPetPdf.Build(
            ["Vaccinations", "Rabies  2026-02-03"],
            ["Vaccinations (continued)", "Vaccinations", "Rabies  2026-02-03"]
        );

        var outcome = PetRecordExtractor.Extract(
            PetPdfReader.Read(pdf, "synthetic.pdf"),
            ["Pixel"]
        );

        Assert.Single(outcome.Candidates);
        Assert.Equal(1, outcome.RepeatedLinesMerged);
    }

    [Fact]
    public void Empty_sections_and_lines_outside_sections_produce_nothing_and_are_only_counted()
    {
        var outcome = Extract([
            "Owner",
            "Synthetic Owner, 1 Example Street",
            "Vaccinations",
            "No vaccinations on file.",
            "Notes",
            "Unrelated free text 2026-02-03",
        ]);

        Assert.Empty(outcome.Candidates);
        Assert.Equal(1, outcome.SectionsFound);
        Assert.True(outcome.IgnoredLines >= 3);
    }

    [Fact]
    public void A_document_without_recognized_headings_proposes_nothing()
    {
        var outcome = Extract(["Pixel was seen on 2026-02-03 and weighed 11.4 lb."]);

        Assert.Empty(outcome.Candidates);
        Assert.Equal(0, outcome.SectionsFound);
    }

    [Fact]
    public void Owner_contact_lines_are_never_copied_into_an_excerpt()
    {
        var outcome = Extract([
            "Owner",
            "Synthetic Owner  555-0100",
            "Vaccinations",
            "Rabies  2026-02-03",
        ]);

        Assert.DoesNotContain(outcome.Candidates, c => c.Excerpt.Contains("555-0100"));
    }

    [Fact]
    public void A_medication_with_an_end_date_and_a_reason_is_split_into_fields()
    {
        var outcome = Extract([
            "Medications",
            "Amoxicillin 50 mg twice daily for ear infection  Started 2026-01-10  Ended 2026-01-24",
        ]);

        var medication = One(outcome, "medication");
        Assert.Equal("Amoxicillin", medication.Values["name"]);
        Assert.Equal("50 mg", medication.Values["dose"]);
        Assert.Equal("twice daily", medication.Values["frequency"]);
        Assert.Equal("ear infection", medication.Values["reason"]);
        Assert.Equal("2026-01-10", medication.Values["startedOn"]);
        Assert.Equal("2026-01-24", medication.Values["endedOn"]);
        Assert.Empty(medication.Flags);
    }

    [Theory]
    [InlineData("2026-02-03", "Valid", "2026-02-03")]
    [InlineData("Feb 3, 2026", "Valid", "2026-02-03")]
    [InlineData("3 February 2026", "Valid", "2026-02-03")]
    [InlineData("March 3rd, 2026", "Valid", "2026-03-03")]
    [InlineData("02/03/2026", "Ambiguous", "2026-02-03")]
    [InlineData("03/03/2026", "Valid", "2026-03-03")]
    [InlineData("25/12/2026", "Valid", "2026-12-25")]
    [InlineData("12/25/2026", "Valid", "2026-12-25")]
    [InlineData("02/30/2026", "Malformed", null)]
    [InlineData("02/03/26", "Malformed", null)]
    public void The_date_parser_only_accepts_a_date_with_one_meaning(
        string text,
        string reading,
        string? expected
    )
    {
        var parsed = PetDateParser.Parse(text);

        Assert.Equal(reading, parsed.Reading.ToString());
        Assert.Equal(expected, parsed.Date?.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void A_file_that_is_not_a_pdf_is_refused_with_a_next_step()
    {
        var ex = Assert.Throws<ToolException>(() =>
            PetPdfReader.Read("just text, no pdf header"u8.ToArray(), "notes.pdf")
        );

        Assert.Contains("not a PDF", ex.Message);
        Assert.Contains("notes.pdf", ex.Message);
        Assert.Contains("text-based PDF", ex.Message);
    }

    [Fact]
    public void A_pdf_with_no_selectable_text_is_refused_because_it_may_be_a_scan()
    {
        var ex = Assert.Throws<ToolException>(() =>
            PetPdfReader.Read(SyntheticPetPdf.BuildBlank(), "scan.pdf")
        );

        Assert.Contains("no selectable text", ex.Message);
        Assert.Contains("record_* tools", ex.Message);
    }

    [Fact]
    public void A_damaged_pdf_is_refused_with_the_cause_and_a_next_step()
    {
        var damaged = SyntheticPetPdf.Build(SyntheticPetPdf.ClearRecord());
        var broken = damaged[..(damaged.Length / 3)];

        var ex = Assert.Throws<ToolException>(() => PetPdfReader.Read(broken, "damaged.pdf"));

        Assert.Contains("damaged.pdf", ex.Message);
        Assert.Contains("could not read", ex.Message);
        Assert.Contains("print it to a new PDF", ex.Message);
    }

    [Fact]
    public void The_schema_rejects_unknown_fields_and_bad_values_with_the_field_named()
    {
        var (_, problems) = PetCandidateSchema.Normalize(
            "vaccination",
            new Dictionary<string, string?>
            {
                ["vaccine"] = "Rabies",
                ["administeredOn"] = "02/03/2026",
                ["colour"] = "blue",
            }
        );

        Assert.Contains(problems, p =>
            p.Contains("administeredOn '02/03/2026'") && p.Contains("yyyy-MM-dd")
        );
        Assert.Contains(problems, p => p.Contains("'colour' is not a field of a vaccination"));
    }

    [Fact]
    public void A_weight_needs_a_supported_unit_and_a_positive_value()
    {
        var (_, noUnit) = PetCandidateSchema.Normalize(
            "measurement",
            new Dictionary<string, string?>
            {
                ["kind"] = "weight",
                ["value"] = "11.4",
                ["observedOn"] = "2026-02-03",
            }
        );
        var (clean, none) = PetCandidateSchema.Normalize(
            "measurement",
            new Dictionary<string, string?>
            {
                ["kind"] = "weight",
                ["value"] = "11.4",
                ["unit"] = "lbs",
                ["observedOn"] = "2026-02-03",
            }
        );
        var (_, bad) = PetCandidateSchema.Normalize(
            "measurement",
            new Dictionary<string, string?>
            {
                ["kind"] = "weight",
                ["value"] = "-3",
                ["unit"] = "stone",
                ["observedOn"] = "2026-02-03",
            }
        );

        Assert.Contains(noUnit, p => p.Contains("unit is required"));
        Assert.Empty(none);
        Assert.Equal("[lb_av]", clean["unit"]);
        Assert.Contains(bad, p => p.Contains("not a number greater than 0"));
        Assert.Contains(bad, p => p.Contains("unit 'stone' is not a supported weight unit"));
    }
}
