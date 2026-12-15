using GuardianEye.Core.Auditing;
using GuardianEye.Core.Import;
using GuardianEye.Core.Tools;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GuardianEye.Data;

/// <summary>What a caller supplies to import one call recording from the host Pending folder.</summary>
/// <param name="Subject">The person or pet the call concerns, by name. Blank or <c>me</c> means the calling person.</param>
/// <param name="FileName">A file name directly inside the Pending folder.</param>
/// <param name="Counterparty">Who was on the other end of the call, such as a clinic name.</param>
/// <param name="CalledAt">When the call took place, if known.</param>
/// <param name="Direction">incoming, outgoing or unknown.</param>
/// <param name="CapturedHow">phone-app, other-recorder or unknown.</param>
/// <param name="Source">Where the file came from, for example a phone share.</param>
/// <param name="ConsentNote">What is known about whether the other party was told the call was recorded.</param>
/// <param name="Notes">Free-text notes about the call.</param>
/// <param name="ExpiresOn">A date after which the recording is due for deletion, or null to keep it until deleted.</param>
public sealed record RecordingImport(
    string? Subject,
    string FileName,
    string? Counterparty,
    DateTimeOffset? CalledAt,
    string? Direction,
    string? CapturedHow,
    string? Source,
    string? ConsentNote,
    string? Notes,
    DateOnly? ExpiresOn
);

/// <summary>The metadata of one stored call recording. It never carries the audio or its storage path.</summary>
/// <param name="Id">The recording identifier used to delete it.</param>
/// <param name="SubjectId">The person or pet the call concerns.</param>
/// <param name="Subject">The display name of that person or pet.</param>
/// <param name="FileName">The original file name.</param>
/// <param name="ContentType">The detected audio content type.</param>
/// <param name="SizeBytes">The size of the audio.</param>
/// <param name="DurationSeconds">The duration from the file header, or null when it states none.</param>
/// <param name="Counterparty">Who was on the other end of the call.</param>
/// <param name="CalledAt">When the call took place, if known.</param>
/// <param name="Direction">incoming, outgoing or unknown.</param>
/// <param name="CapturedHow">phone-app, other-recorder or unknown.</param>
/// <param name="Source">Where the file came from.</param>
/// <param name="ConsentNote">What is known about whether the other party was told the call was recorded.</param>
/// <param name="Notes">Free-text notes.</param>
/// <param name="ExpiresOn">The date the recording is due for deletion, if one was set.</param>
/// <param name="Expired">True when that date has passed, so the recording is waiting to be deleted.</param>
/// <param name="ImportedAt">When the recording was imported.</param>
public sealed record RecordingSummary(
    Guid Id,
    Guid SubjectId,
    string Subject,
    string FileName,
    string ContentType,
    long SizeBytes,
    int? DurationSeconds,
    string? Counterparty,
    DateTimeOffset? CalledAt,
    string Direction,
    string CapturedHow,
    string? Source,
    string ConsentNote,
    string? Notes,
    DateOnly? ExpiresOn,
    bool Expired,
    DateTimeOffset ImportedAt
);

/// <summary>The outcome of an import.</summary>
/// <param name="Recording">The stored recording.</param>
/// <param name="AlreadyImported">True when this exact file was already stored for the same subject, so nothing was added.</param>
/// <param name="ConsentReminder">A short reminder about recording consent, shown on every import. It never blocks one.</param>
public sealed record RecordingImportResult(
    RecordingSummary Recording,
    bool AlreadyImported,
    string ConsentReminder
);

/// <summary>Filters for listing call recordings.</summary>
/// <param name="Subject">Limit to one person or pet by name, or null for every subject the caller may see.</param>
/// <param name="Text">Text to find in the counterparty, notes or file name.</param>
/// <param name="From">Only recordings of calls on or after this time. Recordings with no call time use their import time.</param>
/// <param name="To">Only recordings of calls before this time.</param>
/// <param name="Limit">The most recordings to return, from 1 to <see cref="CallRecordingService.MaxListed">MaxListed</see>.</param>
public sealed record RecordingQuery(
    string? Subject,
    string? Text,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Limit = 50
);

/// <summary>
/// Imports, lists and deletes call recordings for every Lens. The audio is kept only in the encrypted document store; the database
/// row holds metadata. Access follows the linked subject: a person's recordings belong to that person and their active guardians,
/// a pet's to the household, and nothing is implied by a health share, because recordings are their own access domain.
/// </summary>
/// <param name="coreFactory">Creates the core database context.</param>
/// <param name="documentRoot">The document store root, which holds the <c>Pending</c> folder and the stored files.</param>
/// <param name="documentFiles">Reads and writes stored files and says whether encryption is configured.</param>
public sealed class CallRecordingService(
    IDbContextFactory<CoreDbContext> coreFactory,
    string documentRoot,
    DocumentFiles documentFiles
)
{
    /// <summary>The access domain recordings are shared under. It is separate from <c>health</c> on purpose.</summary>
    public const string Domain = "recordings";

    /// <summary>The most recordings a list call returns.</summary>
    public const int MaxListed = 100;

    /// <summary>The reminder shown after every import. Its wording needs human or legal review before it is relied on.</summary>
    public const string ConsentReminder =
        "Draft reminder, wording pending human or legal review: confirm the other party knew the call was being recorded where the law where you live requires it. The consent note is stored but never blocks an import.";

    private const int MaxText = 200;
    private const int MaxNotes = 2000;
    private const int MaxConsent = 500;
    private const string ImportTool = "import_call_recording";
    private const string ListTool = "list_call_recordings";
    private const string DeleteTool = "delete_call_recording";

    /// <summary>Imports one recording from the Pending folder into the encrypted store and links it to a person or pet.</summary>
    /// <param name="request">The file and its metadata.</param>
    /// <returns>The stored recording, and whether this exact file was already stored.</returns>
    /// <exception cref="ToolException">Encryption is not configured, a value is invalid, the caller may not manage the subject, the file is missing, too large or not valid audio, or the same file belongs to another subject.</exception>
    public async Task<RecordingImportResult> ImportAsync(RecordingImport request)
    {
        if (!documentFiles.EncryptionEnabled)
            throw new ToolException(
                "Call recordings are not imported because document encryption is not configured. Set GuardianEye:Documents:EncryptionKeySecretId to the Secrets Manager id of the document key and restart the Gateway; docs/document-encryption.md lists the steps."
            );
        var meta = Validate(request);

        await using var core = await coreFactory.CreateDbContextAsync();
        var (caller, subject) = await ResolveSubjectAsync(
            core,
            request.Subject,
            ImportTool,
            manage: true
        );
        var file = await ReadPendingAsync(request.FileName);
        var audio = AudioProbe.Inspect(file.Bytes, file.Extension);

        var existing = await core.CallRecordings.FirstOrDefaultAsync(r => r.Sha256 == file.Sha256);
        if (existing is not null)
            return await DuplicateAsync(existing, subject, file);

        var relative = $"recordings/{file.Sha256[..2]}/{file.Sha256}{audio.Extension}";
        var path = DocumentFiles.ResolveStoredPath(documentRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var createdFile = !File.Exists(path);
        await documentFiles.WriteAsync(path, file.Bytes, file.Sha256);

        var recording = new CallRecording
        {
            HouseholdId = subject.HouseholdId,
            SubjectId = subject.Id,
            FileName = file.FileName,
            ContentType = audio.ContentType,
            Sha256 = file.Sha256,
            SizeBytes = file.Bytes.LongLength,
            DurationSeconds = audio.DurationSeconds,
            StoragePath = relative,
            Counterparty = meta.Counterparty,
            CalledAt = request.CalledAt,
            Direction = meta.Direction,
            CapturedHow = meta.CapturedHow,
            Source = meta.Source,
            ConsentNote = meta.ConsentNote,
            Notes = meta.Notes,
            ExpiresOn = request.ExpiresOn,
            ImportedBy = caller.Login,
        };
        core.CallRecordings.Add(recording);
        core.CallRecordingAudit.Add(
            AuditEntry(recording, caller, CallRecordingAuditEntry.Imported)
        );
        try
        {
            await core.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
            )
        {
            // Another import of the same file won the race; keep its stored file and report a duplicate.
            core.ChangeTracker.Clear();
            var winner = await core.CallRecordings.FirstAsync(r => r.Sha256 == file.Sha256);
            return await DuplicateAsync(winner, subject, file);
        }
        catch
        {
            // Nothing was recorded, so a file this call created must not be left behind without a row.
            if (createdFile)
                TryDelete(path);
            throw;
        }

        RemovePending(file);
        return new RecordingImportResult(
            Summarize(recording, subject.DisplayName),
            AlreadyImported: false,
            ConsentReminder
        );
    }

    /// <summary>Lists the recordings the caller may see, newest call first.</summary>
    /// <param name="query">Optional filters.</param>
    /// <returns>Matching recording metadata. Audio is never returned.</returns>
    /// <exception cref="ToolException">The named subject is not available to the caller.</exception>
    public async Task<IReadOnlyList<RecordingSummary>> ListAsync(RecordingQuery query)
    {
        await using var core = await coreFactory.CreateDbContextAsync();
        var caller = await HouseholdAccess.ResolveCallerAsync(core);
        List<DataSubject> subjects;
        if (!string.IsNullOrWhiteSpace(query.Subject))
            subjects =
            [
                (await ResolveSubjectAsync(core, query.Subject, ListTool, manage: false)).Subject,
            ];
        else
            subjects = await VisibleSubjectsAsync(core, caller);

        var ids = subjects.Select(s => s.Id).ToList();
        var rows = core.CallRecordings.AsNoTracking().Where(r => ids.Contains(r.SubjectId));
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            var pattern =
                $"%{query.Text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            rows = rows.Where(r =>
                (r.Counterparty != null && EF.Functions.ILike(r.Counterparty, pattern))
                || (r.Notes != null && EF.Functions.ILike(r.Notes, pattern))
                || EF.Functions.ILike(r.FileName, pattern)
            );
        }
        if (query.From is { } from)
            rows = rows.Where(r => (r.CalledAt ?? r.ImportedAt) >= from);
        if (query.To is { } to)
            rows = rows.Where(r => (r.CalledAt ?? r.ImportedAt) < to);

        var limit = Math.Clamp(query.Limit, 1, MaxListed);
        var found = await rows.OrderByDescending(r => r.CalledAt ?? r.ImportedAt)
            .Take(limit)
            .ToListAsync();
        var names = subjects.ToDictionary(s => s.Id, s => s.DisplayName);
        foreach (var group in found.GroupBy(r => r.SubjectId))
            if (
                subjects.First(s => s.Id == group.Key).Kind == DataSubjectKind.Person
                && group.Key != caller.PersonId
            )
                await LogAsync(caller, group.Key, ListTool, "allowed", group.Count());
        return found.Select(r => Summarize(r, names[r.SubjectId])).ToList();
    }

    /// <summary>Deletes a recording: removes its audio file and metadata and records an audit entry that holds no content.</summary>
    /// <param name="recordingId">The identifier from <see cref="ListAsync">ListAsync</see>.</param>
    /// <returns>The metadata of the recording that was deleted.</returns>
    /// <exception cref="ToolException">No such recording exists that the caller may delete.</exception>
    public async Task<RecordingSummary> DeleteAsync(Guid recordingId)
    {
        await using var core = await coreFactory.CreateDbContextAsync();
        var caller = await HouseholdAccess.ResolveCallerAsync(core);
        var recording = await core.CallRecordings.FirstOrDefaultAsync(r => r.Id == recordingId);
        var subject = recording is null
            ? null
            : await core.DataSubjects.FirstOrDefaultAsync(s => s.Id == recording.SubjectId);
        if (recording is null || subject is null || !await CanManageAsync(core, caller, subject))
        {
            if (subject is { Kind: DataSubjectKind.Person })
                await LogAsync(caller, subject.Id, DeleteTool, "denied", 0);
            throw new ToolException(
                "No call recording with that id exists that you may delete. Call list_call_recordings to see the recordings you can delete and copy an id from the result."
            );
        }

        var summary = Summarize(recording, subject.DisplayName);
        // Remove the file first. A failure here changes nothing, and if the database step then fails the call can simply be repeated.
        var path = DocumentFiles.ResolveStoredPath(documentRoot, recording.StoragePath);
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ToolException(
                $"The recording was not deleted because its audio file could not be removed ({ex.Message}). Close anything using the file under the document store's recordings folder and try again."
            );
        }
        core.CallRecordings.Remove(recording);
        core.CallRecordingAudit.Add(AuditEntry(recording, caller, CallRecordingAuditEntry.Deleted));
        await core.SaveChangesAsync();
        return summary;
    }

    private async Task<RecordingImportResult> DuplicateAsync(
        CallRecording existing,
        DataSubject subject,
        PendingFolder.Pending file
    )
    {
        if (existing.SubjectId != subject.Id)
            throw new ToolException(
                "This exact file is already stored as a call recording for a different person or pet, so nothing was imported. If it was imported by mistake, delete that recording first with delete_call_recording and import it again."
            );
        await documentFiles.VerifyOrRestoreAsync(
            documentRoot,
            existing.StoragePath,
            file.Bytes,
            file.Sha256
        );
        RemovePending(file);
        return new RecordingImportResult(
            Summarize(existing, subject.DisplayName),
            AlreadyImported: true,
            ConsentReminder
        );
    }

    private static void RemovePending(PendingFolder.Pending file)
    {
        try
        {
            File.Delete(file.SourcePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ToolException(
                $"The recording was imported, but the original in the Pending folder could not be removed ({ex.Message}). Delete '{file.FileName}' from the Pending folder by hand; importing it again changes nothing."
            );
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The caller is already failing; the orphaned file is found by the document store verification.
        }
    }

    private async Task<PendingFolder.Pending> ReadPendingAsync(string fileName)
    {
        try
        {
            return await PendingFolder.ReadAsync(documentRoot, fileName, AudioProbe.AllowedTypes);
        }
        catch (FileNotFoundException)
        {
            throw new ToolException(
                $"No file named '{fileName}' is in the Pending folder. Copy the recording into the Pending folder on the host and try again."
            );
        }
        catch (InvalidOperationException ex)
        {
            throw new ToolException(
                $"{ex.Message} Check the file in the Pending folder and try again."
            );
        }
    }

    private static (
        string Direction,
        string CapturedHow,
        string ConsentNote,
        string? Counterparty,
        string? Source,
        string? Notes
    ) Validate(RecordingImport r)
    {
        if (r.ExpiresOn is { } expires && expires <= DateOnly.FromDateTime(DateTime.UtcNow))
            throw new ToolException(
                $"The expiry date {expires:yyyy-MM-dd} is not in the future. Choose a later date, or leave it out to keep the recording until you delete it."
            );
        return (
            Pick(
                r.Direction,
                CallRecording.Directions,
                CallRecording.UnknownDirection,
                "direction"
            ),
            Pick(
                r.CapturedHow,
                CallRecording.CaptureMethods,
                CallRecording.UnknownCapture,
                "capturedHow"
            ),
            Text(r.ConsentNote, MaxConsent, "consentNote") ?? CallRecording.ConsentUnknown,
            Text(r.Counterparty, MaxText, "counterparty"),
            Text(r.Source, MaxText, "source"),
            Text(r.Notes, MaxNotes, "notes")
        );
    }

    private static string Pick(
        string? value,
        IReadOnlyList<string> allowed,
        string fallback,
        string name
    )
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var match = allowed.FirstOrDefault(a =>
            a.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)
        );
        return match
            ?? throw new ToolException(
                $"'{value}' is not a valid {name}. Use one of: {string.Join(", ", allowed)}, or leave it out."
            );
    }

    private static string? Text(string? value, int max, string name)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > max)
            throw new ToolException(
                $"{name} is {trimmed.Length} characters; the limit is {max}. Shorten it and try again."
            );
        return trimmed;
    }

    /// <summary>Finds the person or pet a call names and checks the caller may use them for this action.</summary>
    private async Task<(HouseholdCaller Caller, DataSubject Subject)> ResolveSubjectAsync(
        CoreDbContext core,
        string? subjectText,
        string tool,
        bool manage
    )
    {
        var caller = await HouseholdAccess.ResolveCallerAsync(core);
        var wanted = subjectText?.Trim();
        if (string.IsNullOrEmpty(wanted) || wanted.Equals("me", StringComparison.OrdinalIgnoreCase))
        {
            if (caller.PersonId is not { } me)
                throw new ToolException(
                    "This login is not linked to a person, so 'me' has no call recordings. Name a person or pet, or link the login to a household person first."
                );
            var self = await core.DataSubjects.FirstAsync(s => s.Id == me);
            return (caller, self);
        }

        var candidates = (
            await core
                .DataSubjects.AsNoTracking()
                .Where(s => s.Kind == DataSubjectKind.Person || s.Kind == DataSubjectKind.Pet)
                .ToListAsync()
        ).ToList();
        var match = candidates.FirstOrDefault(s =>
            s.DisplayName.Equals(wanted, StringComparison.OrdinalIgnoreCase)
        )
            ?? candidates.SingleOrDefault(s =>
                s.DisplayName.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
            );
        if (match is not null && await MayUseAsync(core, caller, match, manage))
            return (caller, match);

        await LogAsync(
            caller,
            match is { Kind: DataSubjectKind.Person } ? match.Id : null,
            tool,
            "denied",
            0
        );
        throw new ToolException(
            $"No person or pet named '{wanted}' is available to you for call recordings. Use list_health_people or list_pets to see names, and note that only a person and their guardians can use that person's recordings."
        );
    }

    private static async Task<bool> MayUseAsync(
        CoreDbContext core,
        HouseholdCaller caller,
        DataSubject subject,
        bool manage
    )
    {
        if (subject.Kind == DataSubjectKind.Pet)
            return true;
        if (caller.PersonId is not { } me)
            return false;
        if (await HouseholdAccess.CanManageAsync(core, me, subject.Id))
            return true;
        return !manage && await HasRecordingsGrantAsync(core, me, subject.Id);
    }

    private static async Task<bool> CanManageAsync(
        CoreDbContext core,
        HouseholdCaller caller,
        DataSubject subject
    ) => await MayUseAsync(core, caller, subject, manage: true);

    /// <summary>An active grant in the <c>recordings</c> domain, which a health grant never satisfies.</summary>
    private static async Task<bool> HasRecordingsGrantAsync(
        CoreDbContext core,
        Guid caller,
        Guid subject
    )
    {
        var now = DateTimeOffset.UtcNow;
        var grants = await core
            .AccessGrants.AsNoTracking()
            .Where(g => g.SubjectId == subject && g.GranteeId == caller && g.Domain == Domain)
            .ToListAsync();
        return grants.Any(g => g.IsActive(now));
    }

    private static async Task<List<DataSubject>> VisibleSubjectsAsync(
        CoreDbContext core,
        HouseholdCaller caller
    )
    {
        var subjects = await core
            .DataSubjects.AsNoTracking()
            .Where(s => s.Kind == DataSubjectKind.Person || s.Kind == DataSubjectKind.Pet)
            .ToListAsync();
        var visible = new List<DataSubject>();
        foreach (var subject in subjects)
            if (await MayUseAsync(core, caller, subject, manage: false))
                visible.Add(subject);
        return visible;
    }

    private async Task LogAsync(
        HouseholdCaller caller,
        Guid? subjectId,
        string tool,
        string outcome,
        int count
    )
    {
        await using var logDb = await coreFactory.CreateDbContextAsync();
        await HouseholdAccess.WriteAccessLogAsync(
            logDb,
            caller,
            subjectId,
            Domain,
            tool,
            outcome,
            count
        );
    }

    private static CallRecordingAuditEntry AuditEntry(
        CallRecording recording,
        HouseholdCaller caller,
        string action
    )
    {
        var identity = AuditContext.Current;
        return new CallRecordingAuditEntry
        {
            HouseholdId = recording.HouseholdId,
            RecordingId = recording.Id,
            SubjectId = recording.SubjectId,
            Action = action,
            Sha256 = recording.Sha256,
            SizeBytes = recording.SizeBytes,
            CallerPersonId = caller.PersonId,
            Actor = caller.Login,
            Origin = identity.Origin,
            RequestId = identity.RequestId,
        };
    }

    private static RecordingSummary Summarize(CallRecording r, string subjectName) =>
        new(
            r.Id,
            r.SubjectId,
            subjectName,
            r.FileName,
            r.ContentType,
            r.SizeBytes,
            r.DurationSeconds,
            r.Counterparty,
            r.CalledAt,
            r.Direction,
            r.CapturedHow,
            r.Source,
            r.ConsentNote,
            r.Notes,
            r.ExpiresOn,
            r.ExpiresOn is { } expires && expires < DateOnly.FromDateTime(DateTime.UtcNow),
            r.ImportedAt
        );
}
