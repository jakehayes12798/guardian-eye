# Android Health Connect collection: use an existing app or build into ours

- Status: Accepted by the owner on 2026-12-15. The collector is tracked in #261 and gateway delivery in #310.
- Date: 2026-12-15
- Builds on: ADR-0009 (ingestion provenance), ADR-0017 (accounts, guardianship, grants), ADR-0018 (Health Lens data model), ADR-0020 (mobile tracker summaries), ADR-0024 (mobile client)
- Related: #134 (evaluation, folded into #261), #159 (mobile app), #261 (Android-native capabilities), #61 (mobile tracker import)
- Evidence: [Android Health Connect to GuardianEye: app evaluation](../architecture/health-connect-app-evaluation.md)

## Context

Health Connect has no cloud API. Only an app on the phone, with the person's per-type permission, can read it. Issue #134 asked whether an existing app could read Health Connect and send it to the gateway, and to build a companion app only if none fits. Since then the GuardianEye mobile app (#159) was chosen as a primary client, and the owner moved this work into it (#261, M6). So the real choice is between adding a collector to the app we are already building and asking each household member to install and configure a separate third-party sender beside it.

The evaluation found several maintained, open-source senders (Life Dashboard Companion, HC Webhook) that post to a web address on a schedule. All are small and single-maintainer, none was installed or tested here, and none can show GuardianEye's household sharing, status or notification screens. The evidence and everything it could not confirm are in the linked evaluation.

## Decision

**Build the collector into the GuardianEye mobile app, and keep a ready-made sender as a stop-gap only.** The owner accepted this on 2026-12-15. Reasons:

1. **One identity on the phone.** The app already signs in with Auth0 and registers a native session (ADR-0024, #250). A collector inside it sends the person's own access token, so the gateway knows who is uploading and can reject a revoked session. The ready-made senders authenticate with a header or key typed into the app, which is a second long-lived credential on the phone that the gateway can only tie to a person by convention. #159 rules out a second identity system and a second token store.
2. **Data minimization matches ADR-0020.** ADR-0020 keeps four summaries (steps, sleep, heart rate, workouts) and stores no raw samples. The senders posted raw records across 31 to 41 data types (each app's own README or manifest). The gateway would receive far more than it may keep, and the person would grant far more than the feature needs. An in-app collector requests only the four read permissions plus background access, aggregates on the phone, and uploads only summaries. Google's Play policy also asks for the minimum permissions (policy pages read only through a summary; see the evaluation).
3. **Little extra cost.** The app and its Health Connect client dependency already exist (`device-capabilities` uses `androidx.health.connect:connect-client:1.1.0`), and ADR-0024 already says collectors are local Expo modules with platform implementations. What is new is the permission flow, a scheduled read, a changes-token store, an upload queue, and a gateway endpoint. The endpoint is needed under either choice, because the senders post their own formats.
4. **Least work for iPhone.** A platform-neutral summary payload with a collector interface lets a HealthKit implementation replace the Android one later. The ready-made apps are separate Android and iOS products with their own settings.
5. **Trust.** A household-owned app avoids depending on a young single-author project, and its AGPL or store-redistribution terms (HC Webhook), for health data.

**Costs and risks of this choice.** We own the background-sync reliability work: WorkManager timing is not exact, a force stop halts it, and a Health Connect changes token expires after 30 days unused (then the app re-reads recent data and relies on deduplication). Library fit needs checking at implementation: the matinzd library's README says Expo SDK 58 / React Native 0.88 stays on 5.x, while the repository's own Kotlin module is another option. Not verified: whether Play's health policies or declaration apply to our distribution channel, and whether a build that skips the Play declaration can obtain Health Connect permissions at all. #261 must settle this on a real phone before relying on it.

**Fallback.** If the collector slips and the household needs data sooner, Life Dashboard Companion (MIT, signed webhook, record ids, outbox) is the closest ready-made match, with HC Webhook as a second. Both would need a receiver that maps their raw payload to the four summaries, so use a fallback only after the owner has judged the app's trust and permissions, and expect to retire it.

## Gateway import endpoint

Send JSON to `POST /health/connect/import` with a native bearer token that permits writes. Use `sourceSystem: "health_connect"`, `collectorVersion`, a UUID `batchId`, and the `items` array. Set `subjectId` only when uploading for an active ward. Keep the batch ID and item contents unchanged on retries.

An item uses `kind`, `sourceKey`, `dataOrigin`, `start`, and `end`. Supply ISO 8601 timestamps with offsets. Measurements are objects with `value` and `unit` fields. Use `total` with `steps` for step totals and `s`, `min`, or `h` for sleep and workout durations. Heart-rate summaries accept `minimum`, `mean`, `maximum`, and `resting` in `bpm`. Workouts also require `activity` with `system` and `code` and optional `display`, and accept `distance` in `m` or `km` and `energy` in `kcal` or `kJ`. Send 1–500 items per batch.

**Route.** An authenticated HTTPS `POST` on the gateway for the mobile client (not an MCP tool: it is a bulk upload from a background job). It is rate limited under its own policy, with a body size cap that matches the 10 MiB per-person yearly limit in ADR-0020, and a batch limit.

**Authentication and access.** The caller presents the Auth0 access token used for MCP. The gateway applies the same checks as `/mcp`: known user, mapped person account, and a non-revoked native session (`MobileSession.CheckAsync`). The subject defaults to the caller's own person. A different subject is accepted only if the caller is that person's active guardian (`AccessService.CanManageAsync`); a grant never allows writing. Reads use the existing Health Lens access service unchanged, so by default only the owner and guardians can read tracker data, and anyone else only through an explicit share grant they were given. Denials are written to the access log.

**Payload.** One batch of already summarized observations, per ADR-0020:

- `sourceSystem` (`health_connect` now, `healthkit` later), `collectorVersion`, and the client's `batchId`.
- Per item: `kind` (steps, sleep, heart_rate, workout), the source interval with its zone offset, original units and values (missing stays absent), the source activity coding for workouts, and `dataOrigin` (the writing app's package).
- A stable `sourceKey` per item. Sleep sessions and workouts use the Health Connect record `id` with `dataOrigin`. Daily steps and heart rate use `kind`, local date and `dataOrigin`, because the person's total is an aggregate of many records. Health Connect's `id` is assigned at insertion; its stability across restore is unconfirmed, so the content hash below also protects against a changed id.
- No raw samples, sleep stages or routes; the endpoint rejects a field it does not know instead of storing it.

**Deduplication.** The gateway maps each item to a FHIR R4 `Observation` and reuses the Health Lens write path: an item whose content hash matches the current version for that subject is skipped; one with the same `sourceKey` and a different hash adds a new version and supersedes the old (ADR-0018). Resending a batch is therefore harmless, which makes the phone's offline retries safe. The 2,500 resource and 10 MiB per person per year limits are enforced on distinct observations after deduplication, and an over-limit batch is rejected whole with the current count, the limit and a next step (ADR-0020).

**Self-reported facts.** Tracker summaries and household-entered facts (ADR-0021) keep their own provenance when they describe the same event.

**Provenance.** Each batch is one `health.ingest_run` (actor, counts, warnings, mapper version such as `health-connect-summary-1`) under a Health Connect provider row. Each observation keeps its source record id or key, data origin, source interval (when the fact was true) and its import time, so chat can state where it came from (ADR-0009, ADR-0018). The raw request is not retained (ADR-0020). Each write appends to `health.change_log`.

**Choosing data types.** The phone sends only the categories the person enabled and granted. The gateway also stores which categories the person has enabled so the app can show the setting on another device; denying one category does not block the others.

**Response.** A successful upload returns `ingestRunId`, `added`, `updated`, `skipped`, and `rejected` counts. A malformed or invalid item rejects the request before any writes and identifies the item when its position is known. No response includes measurements or source keys.

**Tests (when built).** Validation of each rejection path, repeat import adds nothing, a changed value versions rather than overwrites, guardian-only writes for another person, a revoked session is refused, reads follow ADR-0017, over-limit rejection is atomic, and the mapped observations validate against the FHIR R4 profiles.

## Consequences

- The Health Connect work lives in #261 (client) and an endpoint Issue (gateway), not in a standalone #134. The gateway endpoint is tracked in #310.
- The four-summary payload becomes a contract between the app and the gateway, so adding a metric later needs a new ADR (ADR-0020).
- Verification needs a real Android phone: grant and revoke each permission, send a week of data, resend it, and ask from chat for last week's steps.
- If the owner chooses an existing sender instead, this ADR is superseded and the endpoint becomes a receiver for that sender's payload.

## References

- [Android Health Connect to GuardianEye: app evaluation](../architecture/health-connect-app-evaluation.md) (all external sources and what was not verified)
- [Health Connect data types](https://developer.android.com/health-and-fitness/health-connect/data-types)
- [Health Connect: sync data (Changes API)](https://developer.android.com/health-and-fitness/health-connect/sync-data)
- [Health Connect: declare access for Play](https://developer.android.com/health-and-fitness/guides/health-connect/publish/declare-access)
