# Call recordings

Draft design notes for storing phone call recordings (Issue #245). The consent wording below needs human or legal review.

## What is stored

| Item | Where |
|---|---|
| Audio | `<DocumentRoot>\recordings\<first 2 hash characters>\<sha256>.<ext>`, encrypted with the document key |
| Metadata | `core.call_recording`: subject (person or pet), file name, content type, SHA-256, size, duration, counterparty, call time, direction, how it was captured, source, consent note, notes, optional expiry date, who imported it and when |
| Audit | `core.call_recording_audit`: one `imported` or `deleted` row per action with the hash, size and who acted. No counterparty, notes or audio. Append-only, enforced by a trigger |

Both tables are household row-level-security tables. A given file is stored once per household: importing the same bytes
again adds nothing, and importing them for a second subject is refused without saying who already has them.

## Importing

1. Save the recording to `<DocumentRoot>\Pending` (`.m4a`, `.mp3` or `.wav`, at most 50 MB).
2. Ask the local Claude Code to run `import_call_recording` with the file name and the person or pet. Add the counterparty,
   call time, direction, how it was captured and a consent note when you know them.
3. The file is checked by its header. A renamed or corrupt file is refused with the cause. A successful import removes the
   file from `Pending`.

`import_call_recording` reads host files, so it is not offered through the remote gateway. `list_call_recordings` and
`delete_call_recording` are.

## Who can see a recording

- A person's recordings: that person, their active guardians, and anyone holding an active `recordings` access grant
  (read only). A grant in any other domain, including `health` with sensitive records, does not apply.
- A pet's recordings: any household member, because pets belong to the household (ADR-0017). The tools are in the Health Lens and the gateway, not the Pets Lens.
- Only the person or an active guardian can import or delete. Every refusal and every read of someone else's recordings is
  written to `core.access_log` under the `recordings` domain.
- There is no tool yet to create a `recordings` grant, so today no one but the person and their guardians can see a person's
  recordings. Sharing is tracked as its own follow-up Issue.

## Consent

Recording laws differ by place, and some require every party to agree. GuardianEye does not decide that for you. Each
recording carries a consent note, which is free text, and a recording without one is stored with the note `unknown`. A
missing or unclear note never blocks an import. Review the wording with a lawyer before relying on it.

## Retention and deletion

- A recording can carry an `ExpiresOn` date. Once it passes the recording is flagged `Expired` in the list. Nothing deletes it
  automatically yet; delete it with `delete_call_recording`.
- Deleting removes the audio file and the metadata row and leaves an audit row with only the hash and size.
- Backups keep older copies of the audio and the database until they rotate out, so a deleted recording can remain in backups for
  that long.

## Not built yet

- Sharing a person's recordings with another adult.
- Linking a recording to a visit or provider.
- Deleting expired recordings automatically.
- Playback or transcription on the phone.
