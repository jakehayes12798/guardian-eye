namespace GuardianEye.Data;

/// <summary>
/// A phone call recording kept with the person or pet it concerns. The audio lives in the encrypted document store; this row holds
/// only the metadata and the path of that file. Access follows the linked subject, never household membership (ADR-0017).
/// </summary>
public sealed class CallRecording
{
    /// <summary>The call was received by the household.</summary>
    public const string Incoming = "incoming";

    /// <summary>The call was placed by the household.</summary>
    public const string Outgoing = "outgoing";

    /// <summary>The direction was not recorded.</summary>
    public const string UnknownDirection = "unknown";

    /// <summary>The directions a recording may carry.</summary>
    public static readonly IReadOnlyList<string> Directions =
    [
        Incoming,
        Outgoing,
        UnknownDirection,
    ];

    /// <summary>The phone's own call recording feature captured the call.</summary>
    public const string PhoneApp = "phone-app";

    /// <summary>Another app or a separate recorder captured the call.</summary>
    public const string OtherRecorder = "other-recorder";

    /// <summary>It is not known how the call was captured.</summary>
    public const string UnknownCapture = "unknown";

    /// <summary>The ways a call may have been captured.</summary>
    public static readonly IReadOnlyList<string> CaptureMethods =
    [
        PhoneApp,
        OtherRecorder,
        UnknownCapture,
    ];

    /// <summary>The consent note recorded when none was given. A consent note never blocks an import.</summary>
    public const string ConsentUnknown = "unknown";

    /// <summary>Gets or sets the stable recording identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the owning household identifier.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>Gets or sets the person or pet the call concerns.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>Gets or sets the original file name.</summary>
    public string FileName { get; set; } = "";

    /// <summary>Gets or sets the audio content type detected from the file, such as <c>audio/mp4</c>.</summary>
    public string ContentType { get; set; } = "";

    /// <summary>Gets or sets the lower-case SHA-256 of the original audio bytes, used to refuse a second copy.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>Gets or sets the size of the original audio in bytes.</summary>
    public long SizeBytes { get; set; }

    /// <summary>Gets or sets the duration in whole seconds, read from the file header, or null when the header does not state one.</summary>
    public int? DurationSeconds { get; set; }

    /// <summary>Gets or sets the path of the stored audio relative to the document store root.</summary>
    public string StoragePath { get; set; } = "";

    /// <summary>Gets or sets who or what was on the other end of the call, such as a clinic name.</summary>
    public string? Counterparty { get; set; }

    /// <summary>Gets or sets when the call took place, if known.</summary>
    public DateTimeOffset? CalledAt { get; set; }

    /// <summary>Gets or sets the call direction: incoming, outgoing or unknown.</summary>
    public string Direction { get; set; } = UnknownDirection;

    /// <summary>Gets or sets how the call was captured: phone-app, other-recorder or unknown.</summary>
    public string CapturedHow { get; set; } = UnknownCapture;

    /// <summary>Gets or sets where the file came from, for example a phone share or a manual copy to the host.</summary>
    public string? Source { get; set; }

    /// <summary>Gets or sets what is known about whether the other party was told the call was recorded.</summary>
    public string ConsentNote { get; set; } = ConsentUnknown;

    /// <summary>Gets or sets free-text notes about the call.</summary>
    public string? Notes { get; set; }

    /// <summary>Gets or sets the date after which the recording is due for deletion, or null to keep it until deleted.</summary>
    public DateOnly? ExpiresOn { get; set; }

    /// <summary>Gets or sets when the recording was imported.</summary>
    public DateTimeOffset ImportedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Gets or sets the login that imported the recording.</summary>
    public string ImportedBy { get; set; } = "";
}

/// <summary>
/// An append-only record that a call recording was imported or deleted. It deliberately holds no counterparty, notes or audio, so
/// the history survives a deletion without keeping what was said or who was called.
/// </summary>
public sealed class CallRecordingAuditEntry
{
    /// <summary>The recording was imported.</summary>
    public const string Imported = "imported";

    /// <summary>The recording and its file were deleted.</summary>
    public const string Deleted = "deleted";

    /// <summary>Gets or sets the unique entry identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets when the action happened.</summary>
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Gets or sets the owning household identifier.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>Gets or sets the recording the action was about. It is not a foreign key, because the recording may be deleted.</summary>
    public Guid RecordingId { get; set; }

    /// <summary>Gets or sets the person or pet the recording concerned.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>Gets or sets the action: imported or deleted.</summary>
    public string Action { get; set; } = "";

    /// <summary>Gets or sets the SHA-256 of the audio, which identifies the file without revealing its content.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>Gets or sets the size of the audio in bytes.</summary>
    public long SizeBytes { get; set; }

    /// <summary>Gets or sets the person who made the change, when the login is linked to one.</summary>
    public Guid? CallerPersonId { get; set; }

    /// <summary>Gets or sets the login that made the change.</summary>
    public string Actor { get; set; } = "";

    /// <summary>Gets or sets where the call came from, such as <c>local</c> or <c>remote</c>.</summary>
    public string Origin { get; set; } = "";

    /// <summary>Gets or sets the request identifier that ties this entry to a log line.</summary>
    public string RequestId { get; set; } = "";
}
