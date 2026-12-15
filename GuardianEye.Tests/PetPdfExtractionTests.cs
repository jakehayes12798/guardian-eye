using System.Security.Cryptography;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;
using GuardianEye.Lens.Pets.Tools;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace GuardianEye.Tests;

/// <summary>
/// Reviewed extraction of pet records from clinic PDFs: nothing is saved until the user approves a candidate, a correction is saved in
/// place of the proposal, a rejection saves nothing, and every approved record traces back to its PDF, page and line. Every PDF is
/// synthetic. Runs against the scratch database.
/// </summary>
[Collection("db")]
public class PetPdfExtractionTests(DbFixture fx)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private PetDocumentExtraction Extraction => fx.Get<PetDocumentExtraction>();

    private async Task<(string Pet, Guid PetId, IDisposable Scope)> NewPet()
    {
        var scope = DbFixture.As("https://test.example/|test|pdf-" + Tag());
        var name = "Pdf-" + Tag();
        await fx.Get<PetsTools>().AddPet(name, "Cat");
        await using var db = fx.Pets();
        var pet = await db
            .Pets.Include(p => p.Subject)
            .SingleAsync(p => p.Subject!.DisplayName == name);
        return (name, pet.SubjectId, scope);
    }

    /// <summary>Places a PDF in the Pending folder under a unique name and returns the name.</summary>
    private string Pending(byte[] pdf, string extension = ".pdf")
    {
        var name = "record-" + Tag() + extension;
        File.WriteAllBytes(Path.Combine(fx.DocumentRoot, "Pending", name), pdf);
        return name;
    }

    private Task<ExtractionResult> Extract(string pet, params string[] lines) =>
        Extraction.ExtractAsync(pet, Pending(SyntheticPetPdf.Build(lines)), null, null);

    private static CandidateReview Candidate(
        ExtractionResult result,
        string kind,
        string? contains = null
    ) =>
        Assert.Single(result.Candidates, c =>
            c.Kind == kind && (contains is null || c.Source.Excerpt.Contains(contains))
        );

    private async Task<int> RecordCount(Guid petId)
    {
        await using var db = fx.Pets();
        return await db.Visits.CountAsync(x => x.PetId == petId)
            + await db.Vaccinations.CountAsync(x => x.PetId == petId)
            + await db.Medications.CountAsync(x => x.PetId == petId)
            + await db.Conditions.CountAsync(x => x.PetId == petId)
            + await db.Measurements.CountAsync(x => x.PetId == petId);
    }

    /// <summary>Runs an action that must fail the way a tool fails: a service throws a ToolException, the tool layer turns it into an McpException with the same message.</summary>
    private static async Task<string> FailureOf(Func<Task> action)
    {
        var failure = await Record.ExceptionAsync(action);
        Assert.True(
            failure is ToolException or McpException,
            $"Expected a ToolException or McpException but got {failure?.GetType().Name ?? "no exception"}."
        );
        return failure!.Message;
    }

    // --== STAGING ==-- //

    [DbFact]
    public async Task Extraction_stages_each_candidate_beside_its_source_and_saves_no_pet_record()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var pdf = SyntheticPetPdf.Build(SyntheticPetPdf.ClearRecord(pet));
        var fileName = Pending(pdf);

        var result = await Extraction.ExtractAsync(pet, fileName, null, "Synthetic test record.");

        Assert.Equal(6, result.NewCandidates);
        Assert.Equal(6, result.Candidates.Count);
        Assert.All(result.Candidates, c => Assert.Equal(ExtractionStatus.Pending, c.Status));
        Assert.All(result.Candidates, c =>
            Assert.True(c.Source.Page >= 1 && c.Source.Excerpt.Length > 0)
        );
        Assert.All(result.Candidates, c => Assert.Equal(fileName, c.Source.FileName));
        var rabies = Candidate(result, "vaccination", "Rabies");
        Assert.Equal("Rabies", rabies.Proposed["vaccine"]);
        Assert.Contains("Lot: A1B2C3", rabies.Source.Excerpt);
        Assert.Equal(0, await RecordCount(petId));
        await using var db = fx.Pets();
        Assert.Equal(0, await db.Visits.CountAsync(x => x.PetId == petId));
    }

    [DbFact]
    public async Task The_original_pdf_is_kept_in_the_private_store_and_moved_out_of_pending()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var pdf = SyntheticPetPdf.Build(SyntheticPetPdf.ClearRecord(pet));
        var fileName = Pending(pdf);

        var result = await Extraction.ExtractAsync(pet, fileName, null, null);

        await using var db = fx.Pets();
        var document = await db.SourceDocuments.SingleAsync(d => d.Id == result.DocumentId);
        Assert.Equal("application/pdf", document.ContentType);
        Assert.Equal(petId, document.SubjectId);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(pdf)).ToLowerInvariant(), document.Sha256);
        Assert.Equal(
            pdf,
            await File.ReadAllBytesAsync(Path.Combine(fx.DocumentRoot, document.StoragePath))
        );
        Assert.False(File.Exists(Path.Combine(fx.DocumentRoot, "Pending", fileName)));
    }

    [DbFact]
    public async Task Extracting_the_same_document_again_stages_nothing_twice_and_keeps_earlier_decisions()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var pdf = SyntheticPetPdf.Build(SyntheticPetPdf.ClearRecord(pet));
        var first = await Extraction.ExtractAsync(pet, Pending(pdf), null, null);
        var rejected = Candidate(first, "visit");
        await Extraction.RejectAsync(rejected.Id.ToString(), "Not needed.");
        await Extraction.ApproveAsync(Candidate(first, "measurement").Id.ToString(), null, false);

        var again = await Extraction.ExtractAsync(pet, Pending(pdf), null, null);
        var byDocument = await Extraction.ExtractAsync(
            pet,
            null,
            first.DocumentId.ToString(),
            null
        );

        Assert.Equal(first.DocumentId, again.DocumentId);
        Assert.All([again, byDocument], r => Assert.Equal(0, r.NewCandidates));
        Assert.All([again, byDocument], r => Assert.Equal(6, r.AlreadyStaged));
        Assert.Equal(6, again.Candidates.Count);
        Assert.Equal(ExtractionStatus.Rejected, Candidate(again, "visit").Status);
        Assert.Equal(ExtractionStatus.Approved, Candidate(again, "measurement").Status);
        Assert.Equal(1, await RecordCount(petId));
    }

    [DbFact]
    public async Task Pending_candidates_are_listed_by_default_and_other_states_on_request()
    {
        var (pet, _, scope) = await NewPet();
        using var _s = scope;
        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));
        await Extraction.RejectAsync(Candidate(result, "visit").Id.ToString(), null);

        var pending = await Extraction.ListAsync(pet, null, null, null);
        var rejected = await Extraction.ListAsync(pet, null, "rejected", null);

        Assert.Equal(5, pending.Count);
        Assert.DoesNotContain(pending, c => c.Kind == "visit");
        Assert.Equal("visit", Assert.Single(rejected).Kind);
        Assert.Contains(
            "status 'maybe' is not one of",
            await FailureOf(() => Extraction.ListAsync(pet, null, "maybe", null))
        );
    }

    // --== APPROVAL ==-- //

    [DbFact]
    public async Task An_approved_candidate_becomes_a_record_linked_to_its_pdf_page_and_line()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));
        var rabies = Candidate(result, "vaccination", "Rabies");

        var approved = await Extraction.ApproveAsync(rabies.Id.ToString(), null, false);

        Assert.False(approved.AlreadyApproved);
        Assert.Empty(approved.CorrectedFields);
        await using var db = fx.Pets();
        var vaccination = await db.Vaccinations.SingleAsync(v => v.Id == approved.RecordId);
        Assert.Equal(petId, vaccination.PetId);
        Assert.Equal("Rabies", vaccination.Vaccine);
        Assert.Equal(new DateOnly(2026, 2, 3), vaccination.AdministeredOn);
        Assert.Equal(new DateOnly(2027, 2, 3), vaccination.NextDueOn);
        Assert.Equal("A1B2C3", vaccination.LotNumber);
        Assert.Equal(result.DocumentId, vaccination.SourceDocumentId);
        // Only the approved candidate was saved: the other five are still waiting for the user.
        Assert.Equal(1, await RecordCount(petId));
        Assert.Equal(5, (await Extraction.ListAsync(pet, null, null, null)).Count);

        await using var core = fx.Core();
        var claim = await core.FactClaims.SingleAsync(c =>
            c.SubjectId == petId && c.Lens == "pets" && c.SourceDocumentId == result.DocumentId
        );
        Assert.True(claim.IsEffective);
        Assert.Equal("document", claim.SourceKind);
        Assert.StartsWith("vaccination:rabies:2026-02-03", claim.FactKey);

        var provenance = Assert.Single(
            await Extraction.ListAsync(null, null, null, approved.RecordId.ToString())
        );
        Assert.Equal(ExtractionStatus.Approved, provenance.Status);
        Assert.Equal(approved.RecordId, provenance.RecordId);
        Assert.Equal(rabies.Source.Page, provenance.Source.Page);
        Assert.Equal(rabies.Source.Excerpt, provenance.Source.Excerpt);
        Assert.Equal(result.DocumentId, provenance.Source.DocumentId);

        Assert.True(
            await db.ChangeLog.AnyAsync(c =>
                c.RecordId == approved.RecordId && c.Action == "create"
            )
        );
        Assert.True(
            await db.ChangeLog.AnyAsync(c => c.RecordId == rabies.Id && c.Action == "approve")
        );
    }

    [DbFact]
    public async Task Every_kind_of_candidate_can_be_approved_into_its_own_record_type()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));

        foreach (var candidate in result.Candidates)
            await Extraction.ApproveAsync(candidate.Id.ToString(), null, false);

        await using var db = fx.Pets();
        Assert.Equal(2, await db.Vaccinations.CountAsync(x => x.PetId == petId));
        var weight = await db.Measurements.SingleAsync(x => x.PetId == petId);
        Assert.Equal((11.4m, "[lb_av]", "weight"), (weight.Value, weight.Unit, weight.Kind));
        var visit = await db.Visits.SingleAsync(x => x.PetId == petId);
        Assert.Equal("Example Animal Clinic", visit.Clinic);
        var medication = await db.Medications.SingleAsync(x => x.PetId == petId);
        Assert.Equal(
            ("Gabapentin", "100 mg", "twice daily"),
            (medication.Name, medication.Dose, medication.Frequency)
        );
        var condition = await db.Conditions.SingleAsync(x => x.PetId == petId);
        Assert.Equal(("Chronic kidney disease", "Chronic"), (condition.Name, condition.Status));
        Assert.All(
            [
                visit.SourceDocumentId,
                weight.SourceDocumentId,
                medication.SourceDocumentId,
                condition.SourceDocumentId,
            ],
            id => Assert.Equal(result.DocumentId, id)
        );
        await using var core = fx.Core();
        Assert.Equal(
            6,
            await core.FactClaims.CountAsync(c =>
                c.SubjectId == petId && c.SourceDocumentId == result.DocumentId
            )
        );
    }

    [DbFact]
    public async Task Approving_twice_saves_one_record()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));
        var id = Candidate(result, "measurement").Id.ToString();

        var first = await Extraction.ApproveAsync(id, null, false);
        var second = await Extraction.ApproveAsync(id, null, false);

        Assert.False(first.AlreadyApproved);
        Assert.True(second.AlreadyApproved);
        Assert.Equal(first.RecordId, second.RecordId);
        Assert.Equal(1, await RecordCount(petId));
    }

    // --== CORRECTION ==-- //

    [DbFact]
    public async Task An_ambiguous_date_cannot_be_approved_until_the_user_corrects_it()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(pet, "Patient: " + pet, "Vaccinations", "Rabies  03/04/2026");
        var rabies = Candidate(result, "vaccination");
        Assert.Null(rabies.Proposed["administeredOn"]);
        Assert.Equal(["administeredOn"], rabies.MustCorrect);

        var message = await FailureOf(() =>
            Extraction.ApproveAsync(rabies.Id.ToString(), null, false)
        );

        Assert.Contains("2026-03-04", message);
        Assert.Contains("2026-04-03", message);
        Assert.Contains("Nothing was saved", message);
        Assert.Contains("administeredOn", message);
        Assert.Equal(0, await RecordCount(petId));
    }

    [DbFact]
    public async Task A_corrected_candidate_saves_the_reviewed_value_and_keeps_the_proposal_for_audit()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(pet, "Patient: " + pet, "Vaccinations", "Rabies  03/04/2026");
        var rabies = Candidate(result, "vaccination");

        var approved = await Extraction.ApproveAsync(
            rabies.Id.ToString(),
            """{"administeredOn":"2026-04-03","lotNumber":"Z9"}""",
            false
        );

        Assert.Equal(["administeredOn", "lotNumber"], approved.CorrectedFields.Order());
        await using var db = fx.Pets();
        var saved = await db.Vaccinations.SingleAsync(v => v.PetId == petId);
        Assert.Equal(new DateOnly(2026, 4, 3), saved.AdministeredOn);
        Assert.Equal("Z9", saved.LotNumber);
        var candidate = Assert.Single(await Extraction.ListAsync(pet, null, "Approved", null));
        Assert.Null(candidate.Proposed["administeredOn"]);
        Assert.Equal("2026-04-03", candidate.Saved!["administeredOn"]);
        await using var core = fx.Core();
        Assert.Contains(
            "2026-04-03",
            (
                await core.FactClaims.SingleAsync(c =>
                    c.SubjectId == petId && c.SourceDocumentId == result.DocumentId
                )
            ).Value
        );
    }

    [DbFact]
    public async Task A_correction_to_a_clear_value_also_overrides_the_proposal()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(pet, "Patient: " + pet, "Weights", "2026-02-03  11.4 lb");

        var approved = await Extraction.ApproveAsync(
            Candidate(result, "measurement").Id.ToString(),
            """{"value":11.8}""",
            false
        );

        Assert.Equal(["value"], approved.CorrectedFields);
        await using var db = fx.Pets();
        Assert.Equal(11.8m, (await db.Measurements.SingleAsync(m => m.PetId == petId)).Value);
    }

    [DbFact]
    public async Task Missing_values_and_bad_corrections_are_refused_with_the_field_and_the_fix_and_save_nothing()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(
            pet,
            "Patient: " + pet,
            "Vaccinations",
            "Rabies",
            "Weights",
            "2026-02-03  11.4"
        );
        var noDate = Candidate(result, "vaccination");
        var noUnit = Candidate(result, "measurement");
        Assert.Contains(noDate.Flags, f => f is { Code: "missing", Field: "administeredOn" });

        var cases = new (string Id, string? Corrections, string Expected)[]
        {
            (noDate.Id.ToString(), null, "No date given was found"),
            (
                noDate.Id.ToString(),
                """{"administeredOn":"02/03/2026"}""",
                "not a valid yyyy-MM-dd date"
            ),
            (
                noDate.Id.ToString(),
                """{"administeredOn":"2026-02-03","colour":"red"}""",
                "'colour' is not a field of a vaccination"
            ),
            (noDate.Id.ToString(), """{"administeredOn":""}""", "administeredOn is required"),
            (noDate.Id.ToString(), "not json", "not valid JSON"),
            (noDate.Id.ToString(), "[1]", "must be a JSON object"),
            (noDate.Id.ToString(), """{"administeredOn":true}""", "must be text, a number or null"),
            (noUnit.Id.ToString(), null, "no unit"),
            (noUnit.Id.ToString(), """{"unit":"stone"}""", "not a supported weight unit"),
        };
        foreach (var (id, corrections, expected) in cases)
            Assert.Contains(
                expected,
                await FailureOf(() => Extraction.ApproveAsync(id, corrections, false))
            );

        Assert.Equal(0, await RecordCount(petId));
        Assert.Equal(2, (await Extraction.ListAsync(pet, null, "Pending", null)).Count);
    }

    // --== REJECTION ==-- //

    [DbFact]
    public async Task A_rejected_candidate_creates_no_record_and_cannot_be_approved_later()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));
        var weight = Candidate(result, "measurement");

        var rejected = await Extraction.RejectAsync(weight.Id.ToString(), "Wrong animal.");
        var again = await Extraction.RejectAsync(weight.Id.ToString(), null);

        Assert.Equal(ExtractionStatus.Rejected, rejected.Status);
        Assert.Contains("Wrong animal.", rejected.Decision);
        Assert.Equal(ExtractionStatus.Rejected, again.Status);
        Assert.Equal(0, await RecordCount(petId));
        await using var core = fx.Core();
        Assert.Equal(
            0,
            await core.FactClaims.CountAsync(c =>
                c.SubjectId == petId && c.SourceDocumentId == result.DocumentId
            )
        );
        var message = await FailureOf(() =>
            Extraction.ApproveAsync(weight.Id.ToString(), null, false)
        );
        Assert.Contains("was rejected", message);
        Assert.Contains("record_* tool", message);
        Assert.Equal(0, await RecordCount(petId));
    }

    [DbFact]
    public async Task An_approved_candidate_cannot_be_rejected_and_the_message_points_to_the_record()
    {
        var (pet, _, scope) = await NewPet();
        using var _s = scope;
        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));
        var approved = await Extraction.ApproveAsync(
            Candidate(result, "visit").Id.ToString(),
            null,
            false
        );

        var message = await FailureOf(() =>
            Extraction.RejectAsync(Candidate(result, "visit").Id.ToString(), null)
        );

        Assert.Contains(approved.RecordId.ToString(), message);
        Assert.Contains("delete_", message);
    }

    // --== DUPLICATES AND CONFLICTS ==-- //

    [DbFact]
    public async Task A_record_the_household_entered_by_hand_is_not_duplicated_whatever_its_casing_units_or_blanks()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var tools = fx.Get<PetsTools>();
        await tools.RecordMeasurement(pet, "Weight", 5.17m, "2026-02-03", unit: "kg");
        await tools.RecordVaccination(pet, "rabies", "2026-02-03");
        await tools.RecordVisit(pet, "2026-02-03");
        var before = await RecordCount(petId);

        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));

        foreach (var kind in new[] { "measurement", "visit" })
        {
            var duplicate = Candidate(result, kind);
            Assert.Equal(ExtractionStatus.Duplicate, duplicate.Status);
            Assert.NotNull(duplicate.MatchedRecordId);
            Assert.Contains(
                "duplicates record",
                await FailureOf(() => Extraction.ApproveAsync(duplicate.Id.ToString(), null, false))
            );
        }
        Assert.Equal(ExtractionStatus.Duplicate, Candidate(result, "vaccination", "Rabies").Status);
        Assert.Equal(ExtractionStatus.Pending, Candidate(result, "vaccination", "FVRCP").Status);
        Assert.Equal(before, await RecordCount(petId));
    }

    [DbFact]
    public async Task A_value_that_disagrees_with_a_saved_record_needs_confirmation_and_is_then_listed_as_a_conflict()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        await fx.Get<PetsTools>().RecordMeasurement(pet, "weight", 9m, "2026-02-03", unit: "kg");
        var result = await Extract(pet, "Patient: " + pet, "Weights", "2026-02-03  11.4 lb");
        var weight = Candidate(result, "measurement");
        Assert.Contains(weight.Flags, f => f is { Code: "conflict-existing", Blocking: false });
        Assert.True(weight.NeedsConfirmation);

        var message = await FailureOf(() =>
            Extraction.ApproveAsync(weight.Id.ToString(), null, false)
        );
        Assert.Contains("needs your confirmation", message);
        Assert.Contains("already has", message);
        Assert.Equal(1, await RecordCount(petId));

        var approved = await Extraction.ApproveAsync(weight.Id.ToString(), null, true);

        Assert.Equal(2, await RecordCount(petId));
        await using var core = fx.Core();
        Assert.True(
            await core.FactConflicts.AnyAsync(c =>
                c.SubjectId == petId && c.Lens == "pets" && c.ResolvedAt == null
            ),
            $"Approving record {approved.RecordId} should have left the disagreement open for get_conflicts."
        );
    }

    [DbFact]
    public async Task Different_values_for_the_same_thing_in_one_document_are_flagged_on_both_lines()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(
            pet,
            "Patient: " + pet,
            "Weights",
            "2026-02-03  11.4 lb",
            "2026-02-03  14.2 lb"
        );

        Assert.All(result.Candidates, c =>
            Assert.Contains(c.Flags, f => f.Code == "conflict-in-document")
        );
        var wrong = Candidate(result, "measurement", "14.2");
        var right = Candidate(result, "measurement", "11.4");
        Assert.Contains(
            "needs your confirmation",
            await FailureOf(() => Extraction.ApproveAsync(right.Id.ToString(), null, false))
        );

        await Extraction.RejectAsync(wrong.Id.ToString(), "Typo in the record.");
        await Extraction.ApproveAsync(right.Id.ToString(), null, true);

        await using var db = fx.Pets();
        Assert.Equal(11.4m, (await db.Measurements.SingleAsync(m => m.PetId == petId)).Value);
    }

    [DbFact]
    public async Task A_line_under_another_patients_heading_needs_confirmation_before_it_is_saved()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var result = await Extract(
            pet,
            "Patient: Someone Else",
            "Vaccinations",
            "Rabies  2026-02-03"
        );
        var rabies = Candidate(result, "vaccination");

        var message = await FailureOf(() =>
            Extraction.ApproveAsync(rabies.Id.ToString(), null, false)
        );

        Assert.Contains("Someone Else", message);
        Assert.Contains("confirmFlags=true", message);
        Assert.Equal(0, await RecordCount(petId));
        await Extraction.ApproveAsync(rabies.Id.ToString(), null, true);
        Assert.Equal(1, await RecordCount(petId));
    }

    // --== FAILURE PATHS ==-- //

    [DbFact]
    public async Task Unsupported_missing_and_unreadable_input_is_explained_and_stages_nothing()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var tools = fx.Get<PetsTools>();

        var text = Pending("Vaccinations\nRabies 2026-02-03"u8.ToArray(), ".txt");
        Assert.Contains(
            "is not a PDF",
            await FailureOf(() => tools.ExtractPetPdfRecords(pet, text))
        );
        Assert.Contains(
            "No file named 'missing.pdf'",
            await FailureOf(() => tools.ExtractPetPdfRecords(pet, "missing.pdf"))
        );
        Assert.Contains(
            "Give exactly one of",
            await FailureOf(() => tools.ExtractPetPdfRecords(pet))
        );
        Assert.Contains(
            "Give exactly one of",
            await FailureOf(() =>
                tools.ExtractPetPdfRecords(pet, "a.pdf", Guid.NewGuid().ToString())
            )
        );
        Assert.Contains(
            "No pet named 'Nobody'",
            await FailureOf(() => tools.ExtractPetPdfRecords("Nobody", "a.pdf"))
        );
        Assert.Contains(
            "not a valid id",
            await FailureOf(() => tools.ExtractPetPdfRecords(pet, null, "abc"))
        );
        Assert.Contains(
            "No pet document with id",
            await FailureOf(() => tools.ExtractPetPdfRecords(pet, null, Guid.NewGuid().ToString()))
        );
        Assert.Contains(
            "not a valid id",
            await FailureOf(() => tools.ApprovePetExtractionCandidate("abc"))
        );
        Assert.Contains(
            "No extraction candidate with id",
            await FailureOf(() => tools.RejectPetExtractionCandidate(Guid.NewGuid().ToString()))
        );

        await using var db = fx.Pets();
        Assert.Equal(0, await db.ExtractionCandidates.CountAsync(c => c.PetId == petId));
    }

    [DbFact]
    public async Task A_pdf_that_cannot_be_read_is_kept_and_the_message_names_the_document_and_the_next_step()
    {
        var (pet, petId, scope) = await NewPet();
        using var _ = scope;
        var tools = fx.Get<PetsTools>();
        var cases = new (byte[] Bytes, string Expected)[]
        {
            (
                System
                    .Text.Encoding.ASCII.GetBytes("not a pdf at all, ")
                    .Concat(Guid.NewGuid().ToByteArray())
                    .ToArray(),
                "is not a PDF"
            ),
            (
                SyntheticPetPdf.BuildBlank().Concat(Guid.NewGuid().ToByteArray()).ToArray(),
                "no selectable text"
            ),
            (
                SyntheticPetPdf.Build(["Pixel was seen on 2026-02-03 and weighed 11.4 lb.", Tag()]),
                "found no section titled"
            ),
            (
                SyntheticPetPdf.Build(["Vaccinations", "No vaccinations on file.", "Notes", Tag()]),
                "no records beneath them"
            ),
        };

        foreach (var (bytes, expected) in cases)
        {
            var message = await FailureOf(() => tools.ExtractPetPdfRecords(pet, Pending(bytes)));
            Assert.Contains(expected, message);
            Assert.Contains("kept as source document", message);
        }

        await using var db = fx.Pets();
        Assert.Equal(0, await db.ExtractionCandidates.CountAsync(c => c.PetId == petId));
        Assert.Equal(4, await db.SourceDocuments.CountAsync(d => d.SubjectId == petId));
        Assert.Equal(0, await RecordCount(petId));
    }

    [DbFact]
    public async Task A_stored_copy_that_no_longer_matches_its_hash_is_refused()
    {
        var (pet, _, scope) = await NewPet();
        using var _s = scope;
        var result = await Extract(pet, SyntheticPetPdf.ClearRecord(pet));
        await using (var db = fx.Pets())
        {
            var document = await db.SourceDocuments.SingleAsync(d => d.Id == result.DocumentId);
            await File.WriteAllBytesAsync(
                Path.Combine(fx.DocumentRoot, document.StoragePath),
                [1, 2, 3]
            );
        }

        var message = await FailureOf(() =>
            Extraction.ExtractAsync(pet, null, result.DocumentId.ToString(), null)
        );

        Assert.Contains("could not be read from the private document store", message);
        Assert.Contains("import the original file again", message);
    }

    [DbFact]
    public async Task A_document_of_another_pet_or_another_type_is_not_extracted_for_this_pet()
    {
        var (pet, _, scope) = await NewPet();
        using var _s = scope;
        var tools = fx.Get<PetsTools>();
        var other = "Pdf-" + Tag();
        await tools.AddPet(other, "Dog");
        var pdf = SyntheticPetPdf.Build(SyntheticPetPdf.ClearRecord(other));
        var result = await Extraction.ExtractAsync(other, Pending(pdf), null, null);
        var note = JsonDocument
            .Parse(
                await tools.ImportDocument(
                    Pending(
                        System.Text.Encoding.UTF8.GetBytes("Synthetic note " + Tag() + "."),
                        ".txt"
                    ),
                    pet
                )
            )
            .RootElement.GetProperty("Id")
            .GetString()!;

        var owned = await FailureOf(() =>
            tools.ExtractPetPdfRecords(pet, null, result.DocumentId.ToString())
        );
        var sameBytes = await FailureOf(() => tools.ExtractPetPdfRecords(pet, Pending(pdf)));
        var notPdf = await FailureOf(() => tools.ExtractPetPdfRecords(pet, null, note));

        Assert.Contains("already linked to a different pet", owned);
        Assert.Contains("one PDF per pet", owned);
        Assert.Contains("already linked to a different pet", sameBytes);
        Assert.Contains("not a PDF", notPdf);
    }

    [DbFact]
    public async Task The_tools_return_each_candidate_with_its_page_and_excerpt_as_json()
    {
        var (pet, _, scope) = await NewPet();
        using var _s = scope;
        var tools = fx.Get<PetsTools>();

        var staged = JsonDocument
            .Parse(
                await tools.ExtractPetPdfRecords(
                    pet,
                    Pending(SyntheticPetPdf.Build(SyntheticPetPdf.ClearRecord(pet)))
                )
            )
            .RootElement;

        Assert.Equal(6, staged.GetProperty("Candidates").GetArrayLength());
        var first = staged.GetProperty("Candidates")[0];
        Assert.True(first.GetProperty("Source").GetProperty("Page").GetInt32() >= 1);
        Assert.False(
            string.IsNullOrWhiteSpace(
                first.GetProperty("Source").GetProperty("Excerpt").GetString()
            )
        );
        Assert.Equal("Pending", first.GetProperty("Status").GetString());

        var id = first.GetProperty("Id").GetString()!;
        var approved = JsonDocument
            .Parse(await tools.ApprovePetExtractionCandidate(id))
            .RootElement;
        Assert.NotEqual(Guid.Empty, approved.GetProperty("RecordId").GetGuid());
        var listed = JsonDocument
            .Parse(await tools.ListPetExtractionCandidates(pet, status: "Approved"))
            .RootElement;
        Assert.Equal(1, listed.GetArrayLength());
    }
}
