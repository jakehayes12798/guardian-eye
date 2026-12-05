# Household media library and sharing

**Status:** Proposed  
**Scope:** Photos, videos, and other household-owned media  
**Related architecture:** `CONTEXT.md`, [home-node deployment](home-node-deployment.md), ADR-0007 (identity and authorization), ADR-0009 (ingestion provenance and sync history), ADR-0013 (availability and recovery), ADR-0016 (Gateway hosting)

## 1. Goal

Explore a private, self-hosted way for household members to back up, browse, organize, and selectively share photos and videos through GuardianEye.

The goal is not to turn the MCP Gateway into a public file server. GuardianEye should own the media library and its permissions; a purpose-built media web/mobile experience should handle browsing and playback, while MCP exposes carefully scoped discovery and metadata operations to AI assistants.

This is a proposal, not an implementation commitment. Validate storage, mobile upload, playback, and sharing requirements before choosing libraries or building a UI.

## 2. Product capabilities to consider

### Personal and household libraries

- Each media item belongs to a household and has an explicit owner/uploader.
- Support private-by-default personal libraries and intentionally shared household albums.
- Albums, folders/collections, favorites, captions, tags, and dates.
- Preserve the original file unchanged. Generate separate thumbnails, previews, and streaming renditions.
- Keep the original filename, media type, byte size, checksum, capture date (when available), import date, and source/device provenance.
- Allow download of the original and convenient viewing of optimized derivatives.
- Support common image and video formats first; treat RAW, HEIC, Live Photos, and unusual codecs as explicit compatibility decisions.

### Import and backup

Potential import paths:

1. Mobile browser upload over the authenticated GuardianEye HTTPS endpoint.
2. A future lightweight phone app with background/camera-roll upload.
3. Desktop folder import or a watched import directory.
4. Manual upload through the household media UI.

Uploads should be resumable for large videos, retry safely, and report progress. A checksum-based deduplication pass should identify identical content without silently merging distinct user records. Import should never delete the source from a phone or computer as a side effect.

A future phone app could offer configurable upload rules (Wi-Fi only, charging only, selected albums, videos disabled, etc.). Do not assume unrestricted camera-roll access or background execution will be reliable on every mobile platform.

## 3. Suggested architecture

Keep media bytes out of PostgreSQL. PostgreSQL stores ownership, metadata, permissions, album membership, processing state, and references to files. Store originals and generated derivatives in a dedicated media directory on the household node, outside the repository and outside the database data directory.

Conceptual components:

- **Media Lens / application service:** owns media metadata, ingestion, album operations, and authorization-aware queries.
- **Media storage service:** reads/writes original and derivative files through opaque storage keys. It must not expose arbitrary filesystem paths.
- **Media web UI:** authenticated browser experience for upload, gallery browsing, album management, and playback.
- **Background processor:** generates thumbnails and video renditions, extracts safe metadata, and computes checksums. Processing should be bounded so a large video import cannot starve the PC.
- **MCP tools:** provide metadata search and explicitly authorized operations; do not use MCP as the primary transport for full-resolution media or long-running video streams.

A future external media server (for example, an established self-hosted photo/video application) could be evaluated as an alternative to building the gallery and transcoding stack. If adopted, GuardianEye should integrate through a supported API and preserve its own household identity/authorization model rather than treating the media server's login as the sole authority.

### Storage layout (illustrative)

```text
GuardianEye data root/
  media/
    originals/<opaque-id>
    derivatives/<opaque-id>/<profile>
    quarantine/<upload-id>
```

Use opaque identifiers, not user filenames, as storage paths. Keep filenames and relative storage keys in metadata. Never place media files in Git, application output directories, or a publicly served static directory.

## 4. Sharing and authorization model

Sharing should be explicit, revocable, and enforced by the household node on every request.

| Scope | Intended behavior |
|---|---|
| Private | Only the owner and specifically authorized administrators can access it. |
| Household | Shared with selected household users or a defined household group. |
| Album | Access granted to named users for one album, without granting access to the rest of the owner's library. |
| External guest | Optional, time-limited access to a specific album or selected items, with a revocation mechanism. |

Important rules:

- A household relationship must not automatically grant access to every adult's private media.
- Uploading an item does not imply consent to share it with the household.
- Album permissions must not be broader than the permissions of the underlying items.
- Removing a user or revoking a share must invalidate future access promptly.
- Log security-relevant actions such as share creation, permission changes, downloads, and revocations.
- Do not expose sequential IDs, filesystem paths, or permanent bearer URLs.
- Guest links, if implemented, should be disabled by default, individually revocable, optionally password-protected, and expire. Use short-lived, narrowly scoped download/playback grants rather than public permanent URLs.
- Decide explicitly whether guests can view, download originals, upload, or reshare; viewing should not silently imply those other permissions.

The node remains the authorization authority. A media UI or external media server may improve presentation, but it must not bypass GuardianEye's per-user and per-item access checks.

## 5. Remote access and delivery

Do not expose the media directory, storage service, PostgreSQL, or a media-server administration port directly to the internet.

The authenticated Gateway remains the only intended public entry point. A future media UI can be served behind the same authenticated edge or a separately reviewed HTTPS application route. Large media delivery may need a dedicated authorized streaming endpoint, but it must still validate the user and item permissions before serving content.

For browser playback and downloads:

- Use short-lived authorization grants bound to a specific media item and operation.
- Support HTTP range requests for seeking in videos and resuming downloads.
- Set safe content types and content-disposition behavior; do not trust uploaded MIME types.
- Apply upload size limits, rate limits, and quotas.
- Avoid buffering entire video files in application memory.
- Ensure reverse-proxy and CDN caching cannot leak one user's private media to another.
- Do not make Tailscale Funnel, an unguessable URL, or a signed URL a substitute for user authentication and authorization.

## 6. Privacy and AI boundaries

Media can contain highly sensitive information: faces, children, home interiors, documents, location metadata, and private moments.

- Keep originals and metadata on the household node by default.
- Strip or selectively disclose EXIF/GPS metadata when creating externally shared derivatives; preserve original metadata in the private original.
- Do not run face recognition, people identification, biometric grouping, or cloud AI analysis by default. Treat these as separate opt-in features requiring a privacy review.
- MCP search results should return minimal metadata (for example, title, date, album, media type, and an opaque item ID), not raw image/video bytes.
- If an AI assistant is asked to inspect a photo, the user should understand that the selected image may be sent to the AI provider. Local storage does not make cloud inference local.
- Never automatically send an entire album or camera roll to an AI service.
- Avoid logging image contents, guest tokens, credentials, or sensitive EXIF values.

## 7. Reliability, capacity, and backups

Photos and videos may become irreplaceable. The home PC is a single point of failure, so media import should not be advertised as a safe backup until recovery is implemented and tested.

- Include originals, derivatives, metadata, and permission records in the backup/restore plan.
- Encrypt off-host backups and keep at least one copy physically separate from the home PC.
- Verify backups and perform periodic restore tests.
- Monitor disk capacity and reserve space for temporary uploads and video transcoding.
- Define behavior for interrupted uploads, failed processing, corrupt files, and missing originals.
- Document retention and deletion semantics, including whether deleting an item also removes derivatives and how backup retention affects final erasure.

Do not promise phone-space savings or automatic deletion until backup completion and restore integrity can be verified.

## 8. Data model sketch

A first implementation could use tables/entities along these lines (names are illustrative):

- `MediaItem`: household, owner, uploader, opaque storage key, original filename, media type, size, checksum, capture/import timestamps, processing status.
- `MediaDerivative`: media item, derivative profile, storage key, dimensions/duration, size, checksum, processing version.
- `MediaAlbum`: household, owner, title, description, visibility.
- `MediaAlbumItem`: album, media item, sort order, caption.
- `MediaGrant`: resource scope, grantee user or guest, allowed operations, expiry, revocation timestamp.
- `MediaIngestJob`: source, state, progress, retry count, timestamps, error category.
- `MediaAuditEvent`: actor, action, resource, timestamp, outcome.

Every record should carry household scope and explicit ownership where applicable. Enforce authorization in application/domain services, not just in UI filtering. Avoid storing a permanent guest bearer token in plaintext; store a verifier/hash and only display the secret at creation time.

## 9. Possible MCP surface

Keep MCP tools metadata-oriented and narrow. Candidate tools:

- `search_media`: search only media visible to the authenticated caller; support filters such as album, date range, media type, and tags.
- `get_media_details`: return metadata and permission-aware availability for one item.
- `list_media_albums`: list albums visible to the caller.
- `create_media_album` / `add_media_to_album`: only if album management through an assistant is useful and authorization rules are clear.
- `create_media_share` / `revoke_media_share`: defer until guest identity, expiry, audit, and abuse controls are implemented.

Do not expose a generic `read_file(path)`, arbitrary filesystem access, or unrestricted album export tool. Media bytes should be fetched through a separate authenticated UI/streaming flow with explicit user intent.

## 10. Phased exploration

1. **Clarify use cases:** personal backup, shared household albums, remote viewing, external sharing, and/or AI-assisted search are distinct requirements.
2. **Prototype local library:** upload a small set of photos/videos, store originals outside PostgreSQL, generate thumbnails, and browse on the home network.
3. **Add identity and permissions:** integrate with the GuardianEye user/data-subject model; test private, household, and album-scoped access with multiple users.
4. **Add remote viewing:** authenticated access, range streaming, revocation, rate limits, and mobile-browser testing.
5. **Add phone ingestion:** resumable uploads and configurable camera-roll selection; validate platform background limitations.
6. **Add external sharing only if needed:** expiring guest access, audit, revocation, and abuse controls.
7. **Validate backup/restore before relying on it:** perform a full media-library recovery test.

## 11. Open questions

- Is the primary goal a private photo/video backup, a household gallery, sharing albums with friends/family, or all three?
- Should each adult have a private library by default, with selected household albums?
- Is mobile-browser upload sufficient initially, or is a native/background phone uploader important?
- Should external guests be able to download originals, or only view optimized versions?
- What approximate library size and growth rate should the first deployment support?
- Would integrating an existing self-hosted media application be preferable to building a custom gallery?
- Is AI-assisted natural-language search worth the added privacy and compute costs, and should it be strictly opt-in?

## 12. Non-goals for the first version

- Public, unauthenticated photo hosting.
- Replacing a full cloud photo ecosystem before backup and restore are proven.
- Automatic deletion from source devices.
- Default face recognition or cloud-based media analysis.
- Arbitrary file sharing or general-purpose public file hosting.
- Serving full-resolution media payloads through MCP tool responses.
