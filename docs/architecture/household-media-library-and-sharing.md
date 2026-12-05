# Household media library and sharing

**Status:** Proposed; a first read-only Gateway integration (`GuardianEye.Lens.Media`) exists and is off unless Immich is configured.
**Scope:** Photos, videos, and other household-owned media
**Related architecture:** `CONTEXT.md`, [home-node deployment](home-node-deployment.md), [gateway](gateway.md), ADR-0007 (identity and authorization), ADR-0009 (ingestion provenance), ADR-0013 (availability and recovery), ADR-0016 (Gateway hosting)

## 1. Decision direction

Use **Immich** as the media library, and do not build a gallery, uploader or transcoder inside GuardianEye. Immich is open source (AGPL-3.0) and self-hosted, so there is no license fee. Its project site links to a purchase page; what that buys is not verified here, so confirm it is optional before relying on it.

GuardianEye's role is narrower: household identity, authorization, and an AI-facing search surface. Immich holds the bytes and does browsing, playback, phone upload and sharing. A small **Media Lens** sits between an assistant and Immich and exposes metadata search plus a way to hand the user a link to the item.

This is a proposal, not a commitment. Prototype on a small set of photos before migrating anything.

## 2. What Immich provides (from its documentation, read 2026-12-04)

- Mobile apps with backup of selected albums, including background backup.
- Albums shared with other users as viewers or editors, and public links with expiry, a password and limits on allowed actions.
- Partner sharing of an entire library with a chosen user.
- Search, including a machine-learning "smart search" (CLIP) powered by a Postgres extension, and face grouping.
- External libraries: index files already on disk without copying them. Mounted read-only, Immich cannot delete or write metadata to them.
- An OpenAPI-described REST API and API keys. The exact endpoints and key scopes were not confirmed and must be checked at api.immich.app before design work.
- Its docs recommend a 3-2-1 backup plan and state that Immich does not back up the filesystem for you. Database dumps hold metadata only, not photos.

## 3. Hosting on the home PC

- Immich runs under Docker Compose. On Windows that means Docker Desktop with WSL.
- Per its requirements page: 8 GB RAM recommended (6 GB minimum), 4 CPU cores recommended, Postgres on local SSD, and the Postgres data folder cannot live on NTFS, so use a Docker volume. Thumbnails and transcodes add roughly 10 to 20 percent to storage.
- This PC also hosts GuardianEye's Postgres and gateway. Measure memory and disk use during the prototype. If the PC struggles, Immich is the component to move to separate hardware.
- Immich uses its own Postgres. Do not share GuardianEye's database or its credentials with it.
- Keep originals on a dedicated drive or folder outside the repository and outside both Postgres data directories.
- Do not expose Immich ports directly. Public access goes through a single reviewed HTTPS route (see section 5). Check Tailscale's current documentation for which ports and bandwidth Funnel allows before planning remote video playback through it.

## 4. Identity and sharing

Immich keeps its own accounts, so there are two identity systems. Immich supports OIDC for interactive sign-in. The Media Lens currently maps each GuardianEye issuer-qualified login to that person's own Immich API key; this lets Immich enforce its own library and sharing permissions for every search. It does not use an administrator key or assume that matching email addresses grant access.

For the prototype, configure the same OIDC provider for the human's Immich web/mobile sign-in and GuardianEye, then create a dedicated Immich API key with only `asset.read` for each user and map `{issuer}|{subject}` to that user's key in protected service configuration. OIDC sign-in in Immich is a separate login flow; it does not make GuardianEye API requests inherit the user's Immich browser session.

Rules that hold either way:

- Uploading does not imply sharing. Libraries are private by default; household albums are an explicit choice.
- Household membership never grants access to another adult's private library. Partner sharing is a per-person opt-in.
- Guest access uses Immich's expiring, password-protected links, disabled unless needed, with downloads off by default.
- The Media Lens acts as the user, never as an all-seeing admin. Whatever Immich would show that person is the most the assistant can see.

## 5. Bridging "the AI found it" to "I can watch it"

An assistant cannot play a video inside a text tool result, and large media should never travel through MCP. The Media Lens returns a **pointer**, and the user opens it in a proper viewer.

Search flow:

1. The user asks: "find the video of Whisper from the Fourth of July."
2. The assistant calls `search_media` with the query and filters. The Lens searches Immich as that user and returns small records: opaque item id, title or filename, date, type, album, and a short caption. No bytes.
3. The assistant calls `get_media_link(id)`. The Lens returns a URL.
4. The user taps the link on their phone and the item opens in the Immich web viewer or app, which handles range requests, seeking and playback.

Link options, in order of preference:

- **Deep link to the item in Immich.** The user is already signed in to Immich, or signs in through Auth0. Nothing new is exposed and nothing expires. Best for the household.
- **Expiring Immich shared link,** created through its API on request, for sending to someone without an account. Short expiry, optional password, revocable. The Lens logs who created it.
- **Inline thumbnail,** only if a client renders MCP image content and only for one explicit item. The image is then sent to the AI provider, so it is opt-in per request and never automatic for a whole album.

The Lens must not return permanent public URLs, filesystem paths, or sequential ids.

## 6. Candidate MCP tools

Keep these narrow and read-oriented first:

- `search_media`: filters for text, date range, type, album and person-free tags. Returns metadata only.
- `get_media_details`: metadata for one item the caller can see.
- `list_media_albums`: albums visible to the caller.
- `get_media_link`: deep link to one item.
- `create_media_share` and `revoke_media_share`: later, after audit, expiry and abuse controls exist.

Do not expose a generic file-read tool, bulk export, or album download. Media tools join the gateway allow-list only after review, read tools first.

## 7. Privacy and AI boundaries

Media contains faces, children, home interiors and location data.

- Originals and metadata stay on the home node.
- Immich's face grouping and smart search run on the node. Their models are downloaded on first use, and whether they can be switched off individually should be confirmed. Treat both as opt-in features and review them before enabling for children's photos.
- Strip GPS and other EXIF data from anything shared outside the household. Keep it in the private original.
- Search results and logs contain no image contents, link secrets or sensitive EXIF values.
- Asking an assistant to look at a photo sends that photo to the AI provider. Local storage does not make cloud analysis local. Never send a whole album or camera roll automatically.

## 8. Backups and capacity

Photos and videos are the data you cannot recreate. Do not tell anyone the library is backed up until a restore has been tested.

- Back up originals, Immich's database dump (it creates dumps daily by default) and its settings. Back up the database before the files, or stop the server while copying, as its documentation advises.
- Media grows faster than the pet data. The first off-site backup plan covers GuardianEye's own data only; the cloud tier planned for it (a 100 GB Google One plan) will not hold a real photo library. Choose a media backup target and budget before importing the whole camera roll.
- Encrypt anything copied off the PC. Keep one copy physically separate from it.
- Monitor free disk space and reserve room for uploads and transcoding.
- Do not delete anything from a phone on the strength of this system until a restore has been verified.

## 9. Phases

1. **Prototype:** Docker Desktop and Immich on the PC, with a few hundred photos and a few videos. Measure RAM, CPU and disk.
2. **Identity:** decide Auth0 sign-in versus separate accounts; create accounts; test private, household album and partner sharing with two people.
3. **Phone upload:** install the mobile app for you and Bunny, with selected albums and Wi-Fi-only upload to start.
4. **Remote viewing:** a reviewed HTTPS route, with bandwidth and port limits checked first.
5. **Media Lens:** `GuardianEye.Lens.Media` adds read-only `search_media` and `get_media_link` to the authenticated Gateway when Immich configuration is present. It calls Immich's smart-search API with the caller's own read-only API key and returns compact metadata and a signed-in viewer URL; no image bytes or public links pass through MCP. `get_media_details`, album browsing and tested user-specific sharing remain follow-up work.
6. **Backups:** extend the backup job to originals and database dumps with a media-sized target, then run a full restore test.
7. **Sharing links:** `create_media_share` only if a real need appears.

## 10. Open questions

- Does Immich support signing in through Auth0 (OIDC) in its current version?
- Does the configured Immich release support the smart-search filter fields used by this prototype, and what timeout is acceptable on the host?
- Can face recognition and smart search be disabled individually?
- Is the PC strong enough to run Immich beside the gateway and Postgres?
- What is the target library size and yearly growth, and where does the media backup go?
- Does Funnel allow video playback at acceptable bandwidth, or should remote viewing use Tailscale directly?

## 11. Non-goals for the first version

- Building a custom gallery, uploader or transcoder.
- Public, unauthenticated photo hosting.
- Face recognition or cloud AI analysis by default.
- Serving media bytes through MCP tool responses.
- Automatic deletion from phones or computers.
