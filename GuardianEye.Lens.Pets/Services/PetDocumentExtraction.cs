using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>The part of a retained PDF a candidate was read from.</summary>
/// <param name="DocumentId">The retained original PDF.</param>
/// <param name="FileName">The PDF's file name.</param>
/// <param name="Page">The 1-based page.</param>
/// <param name="Excerpt">The line of text the values were read from.</param>
public sealed record CandidateSource(Guid DocumentId, string FileName, int Page, string Excerpt);

/// <summary>A staged candidate shown beside the line of the document it was read from.</summary>
/// <param name="Id">The candidate id for the approve and reject tools.</param>
/// <param name="Kind">visit, vaccination, medication, condition or measurement.</param>
/// <param name="Status">Pending, Approved, Rejected or Duplicate.</param>
/// <param name="Source">Where the values were read from: the page and the exact line.</param>
/// <param name="Proposed">The values the extractor proposed.</param>
/// <param name="Saved">The values saved on approval (the proposal plus corrections), when approved.</param>
/// <param name="Flags">What is missing, ambiguous, malformed or conflicting.</param>
/// <param name="MustCorrect">The fields that must be corrected before approval.</param>
/// <param name="NeedsConfirmation">True when approval also needs the user to confirm the non-blocking flags.</param>
/// <param name="RecordId">The domain record created on approval.</param>
/// <param name="MatchedRecordId">The existing record this duplicates or conflicts with.</param>
/// <param name="Decision">Who decided and when, once approved or rejected.</param>
public sealed record CandidateReview(
    Guid Id,
    string Kind,
    string Status,
    CandidateSource Source,
    IReadOnlyDictionary<string, string?> Proposed,
    IReadOnlyDictionary<string, string?>? Saved,
    IReadOnlyList<ExtractionFlag> Flags,
    IReadOnlyList<string> MustCorrect,
    bool NeedsConfirmation,
    Guid? RecordId,
    Guid? MatchedRecordId,
    string? Decision
);

/// <summary>The outcome of extracting a document: what was staged and what the user should review.</summary>
/// <param name="DocumentId">The retained original PDF.</param>
/// <param name="FileName">The PDF's file name.</param>
/// <param name="Pet">The pet the extraction is for.</param>
/// <param name="Pages">How many pages were read.</param>
/// <param name="NewCandidates">Candidates staged by this call.</param>
/// <param name="AlreadyStaged">Candidates from an earlier extraction of the same document, left as they were.</param>
/// <param name="RepeatedLinesMerged">Lines that repeated an earlier line exactly.</param>
/// <param name="IgnoredLines">Lines outside the recognized sections or with nothing to extract.</param>
/// <param name="Candidates">Every candidate for this document and pet, in reading order.</param>
public sealed record ExtractionResult(
    Guid DocumentId,
    string FileName,
    string Pet,
    int Pages,
    int NewCandidates,
    int AlreadyStaged,
    int RepeatedLinesMerged,
    int IgnoredLines,
    IReadOnlyList<CandidateReview> Candidates
);

/// <summary>The record created from an approved candidate, with the provenance that was kept.</summary>
/// <param name="CandidateId">The approved candidate.</param>
/// <param name="Kind">The kind of record created.</param>
/// <param name="RecordId">The new record's id.</param>
/// <param name="Saved">The values saved.</param>
/// <param name="CorrectedFields">The fields whose saved value differs from what the extractor proposed.</param>
/// <param name="Source">The PDF, page and line the record is traced to.</param>
/// <param name="AlreadyApproved">True when the candidate had already been approved and nothing new was saved.</param>
public sealed record ApprovalResult(
    Guid CandidateId,
    string Kind,
    Guid RecordId,
    IReadOnlyDictionary<string, string?> Saved,
    IReadOnlyList<string> CorrectedFields,
    CandidateSource Source,
    bool AlreadyApproved
);

/// <summary>
/// Stages medical facts read from a clinic PDF for human review, and saves only the ones the user approves. Extraction writes to
/// <c>pets.extraction_candidate</c> alone; a visit, vaccination, medication, condition or measurement exists only after
/// <see cref="ApproveAsync">ApproveAsync</see>, which creates it exactly as the <c>record_*</c> tools do, linked to the retained PDF and
/// asserted as a sourced fact claim (ADR-0015). The candidate keeps its page and excerpt as that record's provenance.
/// </summary>
public sealed class PetDocumentExtraction(
    IDbContextFactory<PetsDbContext> dbFactory,
    IDbContextFactory<CoreDbContext> coreFactory,
    DocumentStore documents
)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // --== EXTRACT ==-- //

    /// <summary>Reads a PDF clinic record and stages candidate facts for review. Nothing is saved as a pet record.</summary>
    /// <param name="pet">The pet's name or alias.</param>
    /// <param name="fileName">A PDF in the Pending folder to import first, or <see langword="null"/> when <paramref name="documentId">documentId</paramref> is given.</param>
    /// <param name="documentId">A PDF already imported (see <c>list_documents</c>), or <see langword="null"/> when <paramref name="fileName">fileName</paramref> is given.</param>
    /// <param name="notes">Optional notes kept on the source document when it is imported.</param>
    /// <returns>The staged candidates beside their source excerpts.</returns>
    /// <exception cref="ToolException">The input is not a readable PDF, nothing could be extracted, or the arguments are wrong; the message names the cause and next step.</exception>
    public async Task<ExtractionResult> ExtractAsync(
        string pet,
        string? fileName,
        string? documentId,
        string? notes
    )
    {
        if (string.IsNullOrWhiteSpace(fileName) == string.IsNullOrWhiteSpace(documentId))
            throw new ToolException(
                "Give exactly one of fileName (a PDF in the Pending folder) or documentId (a PDF already imported; see list_documents), then retry."
            );
        await using var db = await dbFactory.CreateDbContextAsync();
        var household = await PetLookup.HouseholdAsync(db);
        var petRow = await PetLookup.FindPetAsync(db, pet);
        var document = string.IsNullOrWhiteSpace(fileName)
            ? await FindDocumentAsync(db, petRow, documentId!)
            : await ImportPdfAsync(household.Id, petRow, fileName, notes);

        var pages = ReadPdf(await documents.ReadAsync(document), document);
        var names = petRow
            .Aliases.Select(a => a.Alias)
            .Append(petRow.Subject!.DisplayName)
            .ToList();
        var outcome = PetRecordExtractor.Extract(pages, names);
        if (outcome.Candidates.Count == 0)
            throw new ToolException(
                outcome.SectionsFound == 0
                    ? $"Read {pages.Count} page(s) of '{document.FileName}' but found no section titled Vaccinations, Weights, Visits, Medications or Conditions, so nothing was extracted (a scan or photo of a record has no text to read). The PDF is kept as source document {document.Id}. Next: enter the records with the record_* tools, or ask the clinic for a text-based record that lists them under those headings."
                    : $"Found {outcome.SectionsFound} recognized section heading(s) in '{document.FileName}' but no records beneath them (one record per line, each with its date), so nothing was extracted. The PDF is kept as source document {document.Id}. Next: enter the records with the record_* tools."
            );
        if (outcome.Candidates.Count > PetRecordExtractor.MaxCandidates)
            throw new ToolException(
                $"'{document.FileName}' holds {outcome.Candidates.Count} candidate records; the most staged from one PDF is {PetRecordExtractor.MaxCandidates}. Split the record into smaller PDFs and extract each. The PDF is kept as source document {document.Id}."
            );

        var existingKeys = (
            await db
                .ExtractionCandidates.Where(c =>
                    c.SourceDocumentId == document.Id && c.PetId == petRow.SubjectId
                )
                .Select(c => c.CandidateKey)
                .ToListAsync()
        ).ToHashSet(StringComparer.Ordinal);
        var records = await PetExistingRecords.LoadAsync(db, petRow.SubjectId);
        var staged = 0;
        var sequence = 0;
        foreach (var proposal in outcome.Candidates)
        {
            sequence++;
            var key = PetCandidateSchema.Key(proposal.Kind, proposal.Values);
            if (existingKeys.Contains(key))
                continue;
            var flags = proposal.Flags.ToList();
            flags.AddRange(InDocumentConflicts(proposal, outcome.Candidates));
            var status = ExtractionStatus.Pending;
            Guid? matched = null;
            if (!flags.Any(f => f.Blocking))
            {
                var (clean, problems) = PetCandidateSchema.Normalize(
                    proposal.Kind,
                    proposal.Values
                );
                if (problems.Count == 0 && records.Find(proposal.Kind, clean) is { } match)
                {
                    matched = match.RecordId;
                    if (match.IsDuplicate)
                        status = ExtractionStatus.Duplicate;
                    else
                        flags.Add(
                            new ExtractionFlag(
                                "conflict-existing",
                                null,
                                $"This pet already has {match.Description}, which disagrees with this line. Reject this candidate to keep the saved record, or confirm it to add this value as well (the disagreement is then listed by get_conflicts).",
                                false
                            )
                        );
                }
            }
            db.ExtractionCandidates.Add(
                new ExtractionCandidate
                {
                    PetId = petRow.SubjectId,
                    SourceDocumentId = document.Id,
                    Kind = proposal.Kind,
                    CandidateKey = key,
                    Page = proposal.Page,
                    Sequence = sequence,
                    Excerpt = proposal.Excerpt,
                    ProposedJson = JsonSerializer.Serialize(proposal.Values, Json),
                    FlagsJson = JsonSerializer.Serialize(flags, Json),
                    Status = status,
                    MatchedRecordId = matched,
                }
            );
            staged++;
        }
        PetAudit.Add(
            db,
            "extract",
            "extraction",
            document.Id,
            petRow.SubjectId,
            new { },
            new
            {
                document.FileName,
                staged,
                alreadyStaged = existingKeys.Count,
            }
        );
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
            )
        {
            throw new ToolException(
                "Another extraction of this document is running or just finished. Use list_pet_extraction_candidates with the document id to review its candidates.",
                ex
            );
        }

        return new ExtractionResult(
            document.Id,
            document.FileName,
            petRow.Subject!.DisplayName,
            pages.Count,
            staged,
            existingKeys.Count,
            outcome.RepeatedLinesMerged,
            outcome.IgnoredLines,
            await ReviewAsync(db, document.Id, petRow.SubjectId, null)
        );
    }

    private async Task<SourceDocument> ImportPdfAsync(
        Guid householdId,
        Pet pet,
        string fileName,
        string? notes
    )
    {
        if (!fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new ToolException(
                $"'{fileName}' is not a PDF. Extraction reads PDF clinic records only; use import_document to keep other file types, and the record_* tools to enter their contents."
            );
        try
        {
            var (document, _) = await documents.ImportAsync(
                householdId,
                pet.SubjectId,
                "pets",
                fileName,
                notes
            );
            EnsureUsableFor(document, pet);
            return document;
        }
        catch (FileNotFoundException)
        {
            throw new ToolException(
                $"No file named '{fileName}' is in the Pending folder. Copy the PDF into the Pending folder under the configured document root, then retry with just its file name."
            );
        }
    }

    private static async Task<SourceDocument> FindDocumentAsync(
        PetsDbContext db,
        Pet pet,
        string documentId
    )
    {
        var id = ParseId(documentId, "documentId");
        var document = await db.SourceDocuments.FirstOrDefaultAsync(d =>
            d.Id == id && d.Domain == "pets"
        )
            ?? throw new ToolException(
                $"No pet document with id {id}. Use list_documents to find the id, or pass fileName to import a new PDF."
            );
        EnsureUsableFor(document, pet);
        return document;
    }

    // A source document links to one subject, and a sourced claim must name a document linked to its own subject.
    private static void EnsureUsableFor(SourceDocument document, Pet pet)
    {
        if (document.SubjectId is { } owner && owner != pet.SubjectId)
            throw new ToolException(
                $"'{document.FileName}' (document {document.Id}) is already linked to a different pet, and a document can be linked to only one pet, so its records cannot be saved for {pet.Subject!.DisplayName}. If the PDF covers several pets, print each pet's pages to its own PDF (one PDF per pet) and extract each."
            );
        if (document.ContentType != "application/pdf")
            throw new ToolException(
                $"Document {document.Id} ('{document.FileName}') is {document.ContentType}, not a PDF. Extraction reads PDFs only; enter its contents with the record_* tools."
            );
    }

    private static IReadOnlyList<PdfPageLines> ReadPdf(byte[] bytes, SourceDocument document)
    {
        try
        {
            return PetPdfReader.Read(bytes, document.FileName);
        }
        catch (ToolException ex)
        {
            throw new ToolException(
                $"{ex.Message} The original file is kept as source document {document.Id}; nothing was extracted.",
                ex
            );
        }
    }

    // Two lines of one document that describe the same thing with different values cannot both be right.
    private static IEnumerable<ExtractionFlag> InDocumentConflicts(
        ProposedCandidate proposal,
        IReadOnlyList<ProposedCandidate> all
    )
    {
        var mine = IdentityOf(proposal);
        if (mine is null)
            yield break;
        foreach (
            var other in all.Where(o => !ReferenceEquals(o, proposal) && o.Kind == proposal.Kind)
        )
            if (IdentityOf(other) == mine)
                yield return new ExtractionFlag(
                    "conflict-in-document",
                    null,
                    $"Page {other.Page} of this document gives different values for the same {proposal.Kind} ('{other.Excerpt}'). Reject the line that is wrong, or confirm both if both are real.",
                    false
                );
    }

    private static string? IdentityOf(ProposedCandidate c)
    {
        string? V(string f) => c.Values.GetValueOrDefault(f)?.Trim().ToLowerInvariant();
        string?[] parts = c.Kind switch
        {
            PetCandidateSchema.Visit => [V("date")],
            PetCandidateSchema.Vaccination => [V("vaccine"), V("administeredOn")],
            PetCandidateSchema.Medication => [V("name"), V("startedOn")],
            PetCandidateSchema.Condition => [V("name")],
            _ => [V("kind"), V("observedOn")],
        };
        return parts.Any(string.IsNullOrEmpty) ? null : c.Kind + "|" + string.Join("|", parts);
    }

    // --== REVIEW ==-- //

    /// <summary>Lists staged candidates beside their source excerpts.</summary>
    /// <param name="pet">Only this pet's candidates, or <see langword="null"/> for the household's.</param>
    /// <param name="documentId">Only candidates read from this document, or <see langword="null"/>.</param>
    /// <param name="status">Only this status (Pending, Approved, Rejected or Duplicate), or <see langword="null"/> for pending ones when no document or record is given.</param>
    /// <param name="recordId">Only the candidate that became this saved record, which is the provenance of that record, or <see langword="null"/>.</param>
    /// <returns>Up to 200 candidates in reading order.</returns>
    /// <exception cref="ToolException">An id or status is not valid.</exception>
    public async Task<IReadOnlyList<CandidateReview>> ListAsync(
        string? pet,
        string? documentId,
        string? status,
        string? recordId
    )
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        Guid? petId = string.IsNullOrWhiteSpace(pet)
            ? null
            : (await PetLookup.FindPetAsync(db, pet)).SubjectId;
        Guid? docId = string.IsNullOrWhiteSpace(documentId)
            ? null
            : ParseId(documentId, "documentId");
        Guid? recId = string.IsNullOrWhiteSpace(recordId) ? null : ParseId(recordId, "recordId");
        string? wanted = null;
        if (!string.IsNullOrWhiteSpace(status))
            wanted = new[]
            {
                ExtractionStatus.Pending,
                ExtractionStatus.Approved,
                ExtractionStatus.Rejected,
                ExtractionStatus.Duplicate,
            }.FirstOrDefault(s => s.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ToolException(
                    $"status '{status}' is not one of Pending, Approved, Rejected or Duplicate."
                );
        else if (docId is null && recId is null)
            wanted = ExtractionStatus.Pending;
        return await ReviewAsync(db, docId, petId, wanted, recId);
    }

    private static async Task<IReadOnlyList<CandidateReview>> ReviewAsync(
        PetsDbContext db,
        Guid? documentId,
        Guid? petId,
        string? status,
        Guid? recordId = null
    )
    {
        var query = db.ExtractionCandidates.AsQueryable();
        if (documentId is { } d)
            query = query.Where(c => c.SourceDocumentId == d);
        if (petId is { } p)
            query = query.Where(c => c.PetId == p);
        if (status is not null)
            query = query.Where(c => c.Status == status);
        if (recordId is { } r)
            query = query.Where(c => c.RecordId == r);
        var rows = await query
            .OrderBy(c => c.SourceDocumentId)
            .ThenBy(c => c.Sequence)
            .Take(200)
            .ToListAsync();
        var ids = rows.Select(c => c.SourceDocumentId).Distinct().ToList();
        var names = await db
            .SourceDocuments.Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.FileName);
        return rows.Select(c => View(c, names.GetValueOrDefault(c.SourceDocumentId) ?? ""))
            .ToList();
    }

    private static CandidateReview View(ExtractionCandidate c, string fileName)
    {
        var flags = JsonSerializer.Deserialize<List<ExtractionFlag>>(c.FlagsJson, Json) ?? [];
        var decision = c.DecidedAt is null
            ? null
            : $"{c.Status} by {c.DecidedBy} at {c.DecidedAt:u}"
                + (string.IsNullOrWhiteSpace(c.DecisionNote) ? "" : $": {c.DecisionNote}");
        return new CandidateReview(
            c.Id,
            c.Kind,
            c.Status,
            new CandidateSource(c.SourceDocumentId, fileName, c.Page, c.Excerpt),
            Values(c.ProposedJson),
            c.ReviewedJson is null ? null : Values(c.ReviewedJson),
            flags,
            flags
                .Where(f => f is { Blocking: true, Field: not null })
                .Select(f => f.Field!)
                .Distinct()
                .ToList(),
            flags.Any(f => !f.Blocking),
            c.RecordId,
            c.MatchedRecordId,
            decision
        );
    }

    private static Dictionary<string, string?> Values(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string?>>(json, Json) ?? [];

    // --== DECIDE ==-- //

    /// <summary>Saves a reviewed candidate as a pet record, linked to the retained PDF, with the values the user approved.</summary>
    /// <param name="candidateId">The candidate to approve.</param>
    /// <param name="correctionsJson">A JSON object of field values that replace the proposal, or <see langword="null"/> to save it as proposed. Every field a blocking flag names must be supplied.</param>
    /// <param name="confirmFlags">True to confirm the non-blocking flags (a conflict or a different patient name) after reviewing them.</param>
    /// <returns>The saved record and its provenance.</returns>
    /// <exception cref="ToolException">The candidate cannot be saved yet, or was rejected; the message says which fields to correct or what to confirm.</exception>
    public async Task<ApprovalResult> ApproveAsync(
        string candidateId,
        string? correctionsJson,
        bool confirmFlags
    )
    {
        var id = ParseId(candidateId, "candidateId");
        await using var db = await dbFactory.CreateDbContextAsync();
        var candidate = await FindCandidateAsync(db, id);
        var document = await db.SourceDocuments.FirstAsync(d => d.Id == candidate.SourceDocumentId);
        var source = new CandidateSource(
            document.Id,
            document.FileName,
            candidate.Page,
            candidate.Excerpt
        );

        if (candidate.Status == ExtractionStatus.Approved)
            return await AlreadyApprovedAsync(db, candidate, document, source);
        if (candidate.Status == ExtractionStatus.Rejected)
            throw new ToolException(
                $"Candidate {id} was rejected, so it will not be saved. If it was rejected by mistake, enter the record with the matching record_* tool and pass sourceDocumentId {document.Id}."
            );
        if (candidate.Status == ExtractionStatus.Duplicate)
            throw new ToolException(
                $"Candidate {id} duplicates record {candidate.MatchedRecordId} that this pet already has, so nothing would be added. Reject the candidate to dismiss it."
            );

        var proposed = Values(candidate.ProposedJson);
        var flags = JsonSerializer.Deserialize<List<ExtractionFlag>>(candidate.FlagsJson, Json)
            ?? [];
        var corrections = ParseCorrections(correctionsJson);
        var merged = new Dictionary<string, string?>(proposed, StringComparer.Ordinal);
        foreach (var (field, value) in corrections)
            merged[field] = value;
        var (clean, schemaProblems) = PetCandidateSchema.Normalize(candidate.Kind, merged);
        var unresolved = flags
            .Where(f =>
                f is { Blocking: true, Field: not null } && !corrections.ContainsKey(f.Field!)
            )
            .ToList();
        var problems = unresolved
            .Select(f => f.Message)
            .Concat(
                schemaProblems.Where(p =>
                    !unresolved.Any(f =>
                        p.StartsWith(f.Field + " is required", StringComparison.Ordinal)
                    )
                )
            )
            .Distinct()
            .ToList();
        if (problems.Count > 0)
            throw new ToolException(
                $"Candidate {id} cannot be saved yet. {string.Join(" ", problems)} Nothing was saved. Pass the corrections as a JSON object such as {{\"{FirstField(candidate.Kind, flags)}\":\"...\"}}."
            );

        var pet = await PetLookup.FindPetByIdAsync(db, candidate.PetId);
        var match = (await PetExistingRecords.LoadAsync(db, candidate.PetId)).Find(
            candidate.Kind,
            clean
        );
        if (match is { IsDuplicate: true })
            throw new ToolException(
                $"This pet already has {match.Description} (record {match.RecordId}), so saving candidate {id} would add a second copy. Nothing was saved. Reject the candidate, or correct its values if they differ."
            );
        var confirmations = flags
            .Where(f => !f.Blocking && f.Code != "conflict-existing")
            .Select(f => f.Message)
            .ToList();
        if (match is not null)
            confirmations.Add(
                $"This pet already has {match.Description}, which disagrees with these values."
            );
        if (confirmations.Count > 0 && !confirmFlags)
            throw new ToolException(
                $"Candidate {id} needs your confirmation first: {string.Join(" ", confirmations)} Nothing was saved. Review this with the user, then call again with confirmFlags=true to save it, or reject the candidate."
            );

        var record = PetCandidateSchema.ToRecord(
            candidate.Kind,
            candidate.PetId,
            document.Id,
            clean
        );
        var recordId = IdOf(record);
        var actor = AuditContext.Current.Actor;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            // Flip Pending -> Approved atomically, so two approvals of one candidate cannot each save a record.
            var claimed = await db
                .ExtractionCandidates.Where(c => c.Id == id && c.Status == ExtractionStatus.Pending)
                .ExecuteUpdateAsync(u =>
                    u.SetProperty(c => c.Status, ExtractionStatus.Approved)
                        .SetProperty(c => c.DecidedAt, DateTimeOffset.UtcNow)
                        .SetProperty(c => c.DecidedBy, actor)
                );
            if (claimed == 0)
                throw new ToolException(
                    $"Candidate {id} was just decided by another call. Use list_pet_extraction_candidates to see its current state."
                );
            db.Add(record);
            PetAudit.Add(db, "create", candidate.Kind, recordId, candidate.PetId, new { }, record);
            PetAudit.Add(
                db,
                "approve",
                "extraction_candidate",
                id,
                candidate.PetId,
                new { proposed },
                new
                {
                    saved = clean,
                    recordId,
                    sourceDocumentId = document.Id,
                    candidate.Page,
                }
            );
            candidate.Status = ExtractionStatus.Approved;
            candidate.RecordId = recordId;
            candidate.MatchedRecordId = match?.RecordId;
            candidate.ReviewedJson = JsonSerializer.Serialize(clean, Json);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        await AssertClaimAsync(pet, recordId, record, document.Id);
        return new ApprovalResult(
            id,
            candidate.Kind,
            recordId,
            clean,
            CorrectedFields(candidate.Kind, clean, proposed),
            source,
            false
        );
    }

    private async Task<ApprovalResult> AlreadyApprovedAsync(
        PetsDbContext db,
        ExtractionCandidate candidate,
        SourceDocument document,
        CandidateSource source
    )
    {
        // A claim that failed after the record was saved is completed here: asserting the same claim again is a no-op when it exists.
        var recordId = candidate.RecordId!.Value;
        if (await FindRecordAsync(db, candidate.Kind, recordId) is { } record)
            await AssertClaimAsync(
                await PetLookup.FindPetByIdAsync(db, candidate.PetId),
                recordId,
                record,
                document.Id
            );
        var saved = Values(candidate.ReviewedJson ?? candidate.ProposedJson);
        return new ApprovalResult(
            candidate.Id,
            candidate.Kind,
            recordId,
            saved,
            CorrectedFields(candidate.Kind, saved, Values(candidate.ProposedJson)),
            source,
            true
        );
    }

    // The proposal is normalized the same way as the saved values (for example lb becomes its UCUM code), so only a change the user made counts as a correction.
    private static List<string> CorrectedFields(
        string kind,
        IReadOnlyDictionary<string, string?> saved,
        IReadOnlyDictionary<string, string?> proposed
    )
    {
        var baseline = PetCandidateSchema.Normalize(kind, proposed).Clean;
        return saved
            .Where(kv =>
                !string.Equals(
                    kv.Value,
                    baseline.GetValueOrDefault(kv.Key),
                    StringComparison.Ordinal
                )
            )
            .Select(kv => kv.Key)
            .ToList();
    }

    private static Guid IdOf(object record) =>
        record switch
        {
            Visit v => v.Id,
            Vaccination v => v.Id,
            Medication m => m.Id,
            Condition c => c.Id,
            Measurement m => m.Id,
            _ => throw new ArgumentException(
                $"{record.GetType().Name} is not a pet record kind.",
                nameof(record)
            ),
        };

    private static async Task<object?> FindRecordAsync(PetsDbContext db, string kind, Guid id) =>
        kind switch
        {
            PetCandidateSchema.Visit => await db.Visits.FindAsync(id),
            PetCandidateSchema.Vaccination => await db.Vaccinations.FindAsync(id),
            PetCandidateSchema.Medication => await db.Medications.FindAsync(id),
            PetCandidateSchema.Condition => await db.Conditions.FindAsync(id),
            _ => await db.Measurements.FindAsync(id),
        };

    private async Task AssertClaimAsync(Pet pet, Guid recordId, object record, Guid documentId)
    {
        try
        {
            await using var core = await coreFactory.CreateDbContextAsync();
            var subject = await core.DataSubjects.FirstAsync(s => s.Id == pet.SubjectId);
            await PetFactClaims.AssertAsync(
                core,
                subject.HouseholdId,
                pet.SubjectId,
                recordId,
                record,
                documentId
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ToolException(
                $"The record {recordId} was saved, but its sourced fact claim could not be recorded ({ex.Message}). Approve the same candidate again to finish recording it.",
                ex
            );
        }
    }

    /// <summary>Rejects a candidate. No pet record is created and the candidate is kept as a record of the decision.</summary>
    /// <param name="candidateId">The candidate to reject.</param>
    /// <param name="reason">Why it was rejected, kept with the decision; optional.</param>
    /// <returns>The rejected candidate.</returns>
    /// <exception cref="ToolException">The candidate does not exist or was already approved.</exception>
    public async Task<CandidateReview> RejectAsync(string candidateId, string? reason)
    {
        var id = ParseId(candidateId, "candidateId");
        if (reason is { Length: > 500 })
            throw new ToolException(
                $"The reason has {reason.Length} characters and the most allowed is 500. Shorten it and retry."
            );
        await using var db = await dbFactory.CreateDbContextAsync();
        var candidate = await FindCandidateAsync(db, id);
        if (candidate.Status == ExtractionStatus.Approved)
            throw new ToolException(
                $"Candidate {id} was already approved and saved as record {candidate.RecordId}, so it cannot be rejected. To remove the record, use the matching delete_* tool."
            );
        if (candidate.Status != ExtractionStatus.Rejected)
        {
            var before = candidate.Status;
            candidate.Status = ExtractionStatus.Rejected;
            candidate.DecidedAt = DateTimeOffset.UtcNow;
            candidate.DecidedBy = AuditContext.Current.Actor;
            candidate.DecisionNote = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            PetAudit.Add(
                db,
                "reject",
                "extraction_candidate",
                id,
                candidate.PetId,
                new { status = before },
                new { status = candidate.Status, candidate.DecisionNote }
            );
            await db.SaveChangesAsync();
        }
        var fileName = await db
            .SourceDocuments.Where(d => d.Id == candidate.SourceDocumentId)
            .Select(d => d.FileName)
            .FirstAsync();
        return View(candidate, fileName);
    }

    // --== HELPERS ==-- //

    private static async Task<ExtractionCandidate> FindCandidateAsync(PetsDbContext db, Guid id) =>
        await db.ExtractionCandidates.FirstOrDefaultAsync(c => c.Id == id)
        ?? throw new ToolException(
            $"No extraction candidate with id {id}. Use list_pet_extraction_candidates to see the candidates."
        );

    private static Dictionary<string, string?> ParseCorrections(string? json)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
            return result;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new ToolException(
                    "corrections must be a JSON object of field values, for example {\"administeredOn\":\"2026-02-03\"}. Nothing was saved."
                );
            foreach (var property in doc.RootElement.EnumerateObject())
                result[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    _ => throw new ToolException(
                        $"corrections.{property.Name} must be text, a number or null. Nothing was saved."
                    ),
                };
        }
        catch (JsonException ex)
        {
            throw new ToolException(
                $"corrections is not valid JSON ({ex.Message}). Pass a JSON object such as {{\"administeredOn\":\"2026-02-03\"}}. Nothing was saved.",
                ex
            );
        }
        return result;
    }

    private static string FirstField(string kind, IEnumerable<ExtractionFlag> flags) =>
        flags.FirstOrDefault(f => f is { Blocking: true, Field: not null })?.Field
        ?? PetCandidateSchema.Fields(kind)[0].Name;

    private static Guid ParseId(string value, string argument) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new ToolException(
                $"{argument} '{value}' is not a valid id. Copy the id exactly as returned by the extraction tools."
            );
}
