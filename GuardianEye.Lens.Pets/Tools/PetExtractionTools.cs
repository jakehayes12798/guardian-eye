using System.ComponentModel;
using GuardianEye.Core.Tools;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Pets.Tools;

/// <summary>
/// Assisted extraction of pet medical records from clinic PDFs, with human review. These tools run only on the local (stdio) Lens: the
/// remote gateway's allow-list does not include them, because extraction reads a file from the host's Pending folder and approval writes
/// medical records. Nothing is saved as a pet record until the user approves a candidate.
/// </summary>
public partial class PetsTools
{
    [
        McpServerTool(Name = "extract_pet_pdf_records"),
        Description(
            "Reads a clinic-record PDF for one pet and stages candidate vaccinations, weights, visits, medications and conditions for the user to review. NOTHING is saved as a pet record by this tool. Give either fileName (a PDF in the configured Pending folder, imported and kept as the original) or documentId (a PDF already imported). Returns each candidate beside the page and exact line it was read from, with flags for missing, ambiguous, malformed or conflicting values. Show the user every candidate next to its source excerpt and page; never approve one yourself or fill in a flagged value from your own reading of the PDF."
        )
    ]
    /// <summary>Stages candidate facts from a PDF clinic record for review; saves no pet record.</summary>
    /// <param name="pet">The pet's name or alias.</param>
    /// <param name="fileName">A PDF in the Pending folder to import and read.</param>
    /// <param name="documentId">The id of a PDF already imported, from <c>list_documents</c>.</param>
    /// <param name="notes">Optional notes kept on the source document when it is imported.</param>
    /// <returns>JSON with the staged candidates, each with its source page and excerpt.</returns>
    public Task<string> ExtractPetPdfRecords(
        [Description("The pet the record is about")] string pet,
        [Description("PDF file name directly inside the Pending folder; paths are not accepted")]
            string? fileName = null,
        [Description("Id of a PDF already imported (see list_documents); use instead of fileName")]
            string? documentId = null,
        string? notes = null
    ) => ToolErrors.RunAsync("extract_pet_pdf_records", async () =>
        {
            var result = await extraction.ExtractAsync(pet, fileName, documentId, notes);
            return Ser(result);
        });

    [
        McpServerTool(Name = "list_pet_extraction_candidates", ReadOnly = true),
        Description(
            "Lists candidates staged from PDFs, each beside its source page and excerpt. By default only Pending ones are listed; pass documentId or pet to narrow, status (Pending, Approved, Rejected, Duplicate) to see others, or recordId to see which PDF, page and line a saved record came from."
        )
    ]
    /// <summary>Lists staged extraction candidates or the provenance of a saved record.</summary>
    /// <param name="pet">Only this pet's candidates.</param>
    /// <param name="documentId">Only candidates read from this PDF.</param>
    /// <param name="status">Pending, Approved, Rejected or Duplicate.</param>
    /// <param name="recordId">The id of a saved record, to find the PDF, page and line it came from.</param>
    /// <returns>JSON array of candidates.</returns>
    public Task<string> ListPetExtractionCandidates(
        string? pet = null,
        string? documentId = null,
        string? status = null,
        [Description("Id of a saved pet record; returns the candidate it came from")]
            string? recordId = null
    ) =>
        ToolErrors.RunAsync("list_pet_extraction_candidates", async () =>
            Ser(await extraction.ListAsync(pet, documentId, status, recordId))
        );

    [
        McpServerTool(Name = "approve_pet_extraction_candidate"),
        Description(
            "Saves ONE reviewed candidate as a pet record, linked to its source PDF. Call it only after the user has seen the candidate beside its source excerpt and said to save it. To fix a value, pass correctionsJson, a JSON object of field values such as {\"administeredOn\":\"2026-02-03\"}; only the corrected values the user gave are saved. Every field a blocking flag names must be corrected first. If the candidate has non-blocking flags (a conflict with a saved record, or a different patient name), explain them to the user and pass confirmFlags=true only when they say to save it anyway."
        )
    ]
    /// <summary>Saves one reviewed candidate as a pet record with provenance to its PDF, page and excerpt.</summary>
    /// <param name="candidateId">The candidate id from the review.</param>
    /// <param name="correctionsJson">A JSON object of field values that replace the proposal.</param>
    /// <param name="confirmFlags">True after the user confirmed the non-blocking flags.</param>
    /// <returns>JSON with the new record id, the values saved, the fields that were corrected and the source.</returns>
    public Task<string> ApprovePetExtractionCandidate(
        [Description("Candidate id from extract_pet_pdf_records or list_pet_extraction_candidates")]
            string candidateId,
        [Description(
            "JSON object of corrected field values, e.g. {\"administeredOn\":\"2026-02-03\",\"unit\":\"lb\"}; dates are yyyy-MM-dd"
        )]
            string? correctionsJson = null,
        [Description("Set true only after the user confirmed the candidate's non-blocking flags")]
            bool confirmFlags = false
    ) => ToolErrors.RunAsync("approve_pet_extraction_candidate", async () =>
        {
            var result = await extraction.ApproveAsync(candidateId, correctionsJson, confirmFlags);
            return Ser(result);
        });

    [
        McpServerTool(Name = "reject_pet_extraction_candidate"),
        Description(
            "Rejects ONE staged candidate: no pet record is created, and the candidate is kept only as a record of the decision. Use it when the user says a candidate is wrong or does not belong to the pet."
        )
    ]
    /// <summary>Rejects one staged candidate without creating any pet record.</summary>
    /// <param name="candidateId">The candidate id from the review.</param>
    /// <param name="reason">Optional reason, kept with the decision.</param>
    /// <returns>JSON of the rejected candidate.</returns>
    public Task<string> RejectPetExtractionCandidate(
        [Description("Candidate id from extract_pet_pdf_records or list_pet_extraction_candidates")]
            string candidateId,
        [Description("Why it was rejected (optional, up to 500 characters)")] string? reason = null
    ) => ToolErrors.RunAsync("reject_pet_extraction_candidate", async () =>
        {
            var result = await extraction.RejectAsync(candidateId, reason);
            return Ser(result);
        });
}
