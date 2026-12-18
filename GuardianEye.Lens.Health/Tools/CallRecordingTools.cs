using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Health.Tools;

/// <summary>
/// Tools for phone call recordings kept with a person or pet. They import a file from the host's Pending folder, list recording
/// metadata and delete a recording. They live in the Health Lens because that is where a local Claude Code reaches the host over stdio, but the
/// recordings themselves may belong to a person or a pet. No tool returns audio: playback belongs to the mobile app, and the audio never enters a chat.
/// </summary>
/// <param name="recordings">The shared recording service.</param>
[McpServerToolType]
public sealed class CallRecordingTools(CallRecordingService recordings)
{
    /// <summary>Imports one recording from the host's Pending folder and links it to a person or pet.</summary>
    /// <param name="fileName">The file name directly inside the Pending folder.</param>
    /// <param name="subject">The person or pet the call concerns, or blank for the calling person.</param>
    /// <param name="counterparty">Who was on the other end of the call.</param>
    /// <param name="calledAt">When the call took place, as yyyy-MM-dd or an ISO 8601 date and time.</param>
    /// <param name="direction">incoming, outgoing or unknown.</param>
    /// <param name="capturedHow">phone-app, other-recorder or unknown.</param>
    /// <param name="source">Where the file came from, such as a phone share.</param>
    /// <param name="consentNote">What is known about whether the other party was told the call was recorded.</param>
    /// <param name="notes">Free-text notes about the call.</param>
    /// <param name="expiresOn">A date as yyyy-MM-dd after which the recording is due for deletion.</param>
    /// <returns>The stored recording's metadata, whether it was already stored, and a consent reminder.</returns>
    [
        McpServerTool(Name = "import_call_recording"),
        Description(
            "Imports a phone call recording from the host's Pending folder and links it to a person or a pet. Supports mp3, m4a and wav up to 50 MB, checks the file's content and reads its duration from the header, and requires document encryption. The audio is stored encrypted and is never played or sent into chat. Importing the same file again adds nothing. Only the person and their guardians can import a person's recording. After importing, tell the user the consent reminder in the result."
        )
    ]
    public Task<string> ImportAsync(
        [Description("A file name directly inside the host's Pending folder, such as call.m4a.")]
            string fileName,
        [Description(
            "The person or pet the call concerns, by name. Leave blank for the calling person."
        )]
            string? subject = null,
        [Description("Who was on the other end of the call, such as a clinic name.")]
            string? counterparty = null,
        [Description("When the call took place, as yyyy-MM-dd or an ISO 8601 date and time.")]
            string? calledAt = null,
        [Description("incoming, outgoing or unknown.")] string? direction = null,
        [Description("How it was captured: phone-app, other-recorder or unknown.")]
            string? capturedHow = null,
        [Description("Where the file came from, for example a phone share.")] string? source = null,
        [Description(
            "What is known about whether the other party was told the call was recorded, for example announced by phone app. Defaults to unknown and never blocks the import."
        )]
            string? consentNote = null,
        [Description("Free-text notes about the call.")] string? notes = null,
        [Description(
            "A date as yyyy-MM-dd after which the recording is due for deletion. Leave out to keep it until deleted."
        )]
            string? expiresOn = null
    ) => ToolErrors.RunAsync("import_call_recording", async () =>
        {
            var result = await recordings.ImportAsync(
                new RecordingImport(
                    subject,
                    fileName,
                    counterparty,
                    ParseTime(calledAt, nameof(calledAt)),
                    direction,
                    capturedHow,
                    source,
                    consentNote,
                    notes,
                    ParseDay(expiresOn, nameof(expiresOn))
                )
            );
            return JsonSerializer.Serialize(
                new
                {
                    recording = result.Recording,
                    alreadyImported = result.AlreadyImported,
                    consentReminder = result.ConsentReminder,
                }
            );
        });

    /// <summary>Lists recording metadata the caller may see.</summary>
    /// <param name="subject">Limit to one person or pet by name.</param>
    /// <param name="text">Text to find in the counterparty, notes or file name.</param>
    /// <param name="from">Only calls on or after this date.</param>
    /// <param name="to">Only calls before this date.</param>
    /// <param name="limit">The most recordings to return.</param>
    /// <returns>The recordings, newest call first. No audio.</returns>
    [
        McpServerTool(Name = "list_call_recordings", ReadOnly = true),
        Description(
            "Lists phone call recordings the caller may see, newest call first: subject, counterparty, call time, direction, duration, how it was captured, consent note, notes and any expiry date. Returns metadata only; audio is never returned and cannot be played here. A person's recordings are visible to them, their active guardians and recipients of a recording share; pet recordings are visible to the household."
        )
    ]
    public Task<string> ListAsync(
        [Description("Limit to one person or pet by name. Leave blank for everyone you may see.")]
            string? subject = null,
        [Description("Text to find in the counterparty, notes or file name.")] string? text = null,
        [Description(
            "Only calls on or after this date, as yyyy-MM-dd or an ISO 8601 date and time."
        )]
            string? from = null,
        [Description("Only calls before this date, as yyyy-MM-dd or an ISO 8601 date and time.")]
            string? to = null,
        [Description("The most recordings to return, 1 to 100. Defaults to 50.")] int limit = 50
    ) => ToolErrors.RunAsync("list_call_recordings", async () =>
        {
            var found = await recordings.ListAsync(
                new RecordingQuery(
                    subject,
                    text,
                    ParseTime(from, nameof(from)),
                    ParseTime(to, nameof(to)),
                    limit
                )
            );
            return JsonSerializer.Serialize(new { count = found.Count, recordings = found });
        });

    /// <summary>Deletes one recording and its audio file.</summary>
    /// <param name="recordingId">The id from list_call_recordings.</param>
    /// <returns>The metadata of the recording that was deleted.</returns>
    [
        McpServerTool(Name = "delete_call_recording", Destructive = true),
        Description(
            "Permanently deletes one call recording: its encrypted audio file and its metadata. An audit entry records that it was deleted, without the counterparty, notes or audio. Only the person and their guardians can delete a person's recording. Older copies may remain in backups until those rotate. Confirm with the user before calling."
        )
    ]
    public Task<string> DeleteAsync(
        [Description("The recording id from list_call_recordings.")] string recordingId
    ) => ToolErrors.RunAsync("delete_call_recording", async () =>
        {
            if (!Guid.TryParse(recordingId, out var id))
                throw new ToolException(
                    $"'{recordingId}' is not a recording id. Call list_call_recordings and copy the id from the result."
                );
            var deleted = await recordings.DeleteAsync(id);
            return JsonSerializer.Serialize(
                new
                {
                    deleted = deleted,
                    note = "The audio file and metadata are gone. Older copies may remain in backups until they rotate.",
                }
            );
        });

    private static DateTimeOffset? ParseTime(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (
            DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var parsed
            )
        )
            return parsed;
        throw new ToolException(
            $"'{value}' is not a valid {name}. Use yyyy-MM-dd or an ISO 8601 date and time such as 2026-12-14T15:30:00Z."
        );
    }

    private static DateOnly? ParseDay(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (
            DateOnly.TryParseExact(
                value.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed
            )
        )
            return parsed;
        throw new ToolException(
            $"'{value}' is not a valid {name}. Use the format yyyy-MM-dd, for example 2027-06-30."
        );
    }
}
