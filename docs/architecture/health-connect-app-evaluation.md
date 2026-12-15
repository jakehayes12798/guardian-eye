# Android Health Connect to GuardianEye: app evaluation

DRAFT research for [ADR-0027](../adr/0027-android-health-connect-collection.md), read on 2026-12-15 for Issue #134. Review by a person is needed before the decision is accepted. Every statement below comes from the source named beside it. Anything not confirmed says "Not verified". Statements about what an app does are the publisher's own unless a test is mentioned; no app was installed or run for this evaluation.

GitHub figures (licence, last push, release) come from the GitHub API. "Open" counts include pull requests. Google Play pages are script-rendered and could not be read directly, so Play prices and Data safety sections are mostly Not verified.

## What Google's platform requires

Sources are Google's Health Connect and Play documentation, accessed 2026-12-15.

- **No cloud API.** Only an app on the phone, holding per-type permissions the person granted, can read Health Connect. Permissions are `READ_<TYPE>` per data type, and the person can revoke them at any time ([data types](https://developer.android.com/health-and-fitness/health-connect/data-types), [get started](https://developer.android.com/health-and-fitness/health-connect/get-started)).
- **Background and history are separate permissions.** `READ_HEALTH_DATA_IN_BACKGROUND` allows a scheduled read while the app is not open. Without `READ_HEALTH_DATA_HISTORY`, an app reads data from up to 30 days before its first permission grant ([read data](https://developer.android.com/health-and-fitness/health-connect/read-data)).
- **Changes API.** `getChangesToken` then `getChanges` returns upserts and deletions. An unused token expires within 30 days, and Google's recovery is to re-read recent data and deduplicate by identifier. A deletion carries only the record id ([sync data](https://developer.android.com/health-and-fitness/health-connect/sync-data)).
- **Record metadata.** `id` is assigned by Health Connect at insertion. `clientRecordId` is optional and set by the writing app. `dataOrigin` is the writing app. `lastModifiedTime` is set automatically ([Metadata reference](https://developer.android.com/reference/kotlin/androidx/health/connect/client/records/metadata/Metadata)). Whether `id` survives a backup, restore or device migration: Not verified.
- **Step attribution.** From the June 2026 Health Connect update, on-device steps are attributed to a device-specific package name rather than `android`, so data origin strings from different apps on one phone are not comparable ([read data](https://developer.android.com/health-and-fitness/health-connect/read-data)).
- **Android versions.** Health Connect is part of Android from version 14; on 13 and lower the person installs the Health Connect app from Google Play ([get started](https://developer.android.com/health-and-fitness/health-connect/get-started)).
- **Play publishing.** A Play-published app must complete the Health apps declaration in Play Console, justify each data type, and publish a privacy policy ([declare access](https://developer.android.com/health-and-fitness/guides/health-connect/publish/declare-access)).
- **Not verified:** whether a sideloaded or internally distributed app that never went through the Play declaration can obtain Health Connect permissions. None of the Google pages read address it. Google's Play policy pages ([9888170](https://support.google.com/googleplay/android-developer/answer/9888170), [12991134](https://support.google.com/googleplay/android-developer/answer/12991134)) were read only through a summarising tool, which reported limits on transfer to third parties, a ban on headless access, and a line against syncing "between incompatible devices or platforms". The exact wording, and whether a household's own server counts as a third party, must be re-read by a person.

## Existing apps that send to a web address

| App | Arbitrary URL on a schedule | Sender authentication | Record ids for deduplication | Licence, activity | Cost | iOS |
|---|---|---|---|---|---|---|
| Life Dashboard Companion (owen282000) | Yes, several URLs, interval or fixed times | Per-URL headers, optional HMAC-SHA256 signature, optional mTLS, certificate pinning | Yes: Health Connect uuid, source package, sequence, deletions | MIT; release 1.36.0 on 2026-11-29 | 4.99 EUR once (README) | Separate app, same payload shape, 6.99 EUR once (README) |
| HC Webhook (mcnaveen) | Yes, several URLs, interval from 15 minutes or fixed times, JSON or gRPC | Custom headers only, no signing | Yes: id, data origin, client record id, last modified, deletions | AGPL-3.0 plus an addendum; release 1.9.39 on 2026-12-15 | Not verified | App Store app linked from README, not read |
| Health Connect Gate (alexandershalin) | Only to a server implementing its own API contract | OAuth 2.0 PKCE, bearer token | Yes: id, changes token | MIT; v0.3.3 on 2026-10-08, one author, 0 stars | Free APK | No |
| Health Assistant Android (health-assistant-io) | Only to its own Health Assistant server | HMAC-signed requests, QR pairing | Not verified | Apache-2.0; v1.6.0 on 2026-12-14, beta | Free APK | No (stated) |
| HCGateway (ShuchirJ) | Only to its own server, every 2 hours | Not verified | Not verified | GPL-3.0; last release 2025-05-31 | Free | Not verified |
| Home Assistant Companion | No custom URL found (Not verified); sends sensor states to Home Assistant | Home Assistant login | No, aggregated sensors | Apache-2.0; release 2026.11.1 | Free | Separate iOS app |
| Health Sync (appyhapps) | No webhook found; exports files to Google Drive | n/a | Not verified | Closed source (no repository found) | In-app purchases; prices not read | iOS app exists per vendor site |
| TaskerHealthConnect (RafhaanShah) | Indirect: the person scripts Tasker to post | Whatever the person builds | Raw JSON | MIT; v1.0.4 on 2026-06-03 | Free plugin; Tasker itself is paid (price not verified) | No |

Detail on the two closest matches:

- **Life Dashboard Companion.** Sources: [repository](https://github.com/owen282000/life-dashboard-companion-app), [payload reference](https://github.com/owen282000/life-dashboard-companion-app/blob/main/docs/webhook.md), [privacy statement](https://github.com/owen282000/life-dashboard-companion-app/blob/main/PRIVACY.md), [F-Droid listing](https://f-droid.org/packages/com.owen282000.lifedashboard/). The README says there are 41 data types, each with its own switch. Delivery is a signed JSON POST, with three retries and an on-phone outbox. The publisher states that it has no server, analytics or advertising. The F-Droid page lists a camera permission and seven Health Connect write permissions for an optional receive feature; the reason for the camera permission is Not verified. It has delivery logs but no household sharing or per-person controls that were confirmed. Created 2026-02-05 by one maintainer.
- **HC Webhook.** Sources: [repository](https://github.com/mcnaveen/health-connect-webhook), its `docs/webhook.md` and `docs/usage.md`, and its manifest, which declares about 35 `READ_` permissions including the background and history permissions. The README says the person chooses the data types to sync. Authentication is whatever header the person types; the payload docs say there is no built-in signature. Documented limits: changes older than 30 days can be lost. Its in-app feedback feature sends non-health device details to a third-party service (usage docs). Created 2026-01-10 by one maintainer.

None of the apps above has household sharing, per-person access, or the status and notification screens planned in #159. Health Assistant Android is the only one with charts, alerts and widgets, and it is tied to a different backend.

## Building it into the GuardianEye app

The mobile app already exists (`mobile/`, Expo `~58.1.3`, React Native `0.88.2`). Its local module `device-capabilities` already depends on `androidx.health.connect:connect-client:1.1.0` for an availability check, and [ADR-0024](../adr/0024-mobile.md) says future collectors are local Expo modules with platform-specific implementations.

- **react-native-health-connect (matinzd).** Sources: [repository](https://github.com/matinzd/react-native-health-connect), [npm](https://registry.npmjs.org/react-native-health-connect). MIT; v6.0.0 on 2026-12-11. Exposes permission requests, `readRecords`, `aggregateRecord` and `getChanges`, with record id, data origin and client record id in the metadata. It does not schedule work; its docs point to `expo-background-task` (WorkManager), which runs roughly every 15 minutes or less often at the system's discretion and not after a force stop. Its README says version 6 needs React Native 0.89 or later and that Expo apps on SDK 58 (React Native 0.88) stay on 5.x; re-check this against the current README before choosing. Expo Go is not supported.
- **androidx.health.connect:connect-client (Google).** [Release notes](https://developer.android.com/jetpack/androidx/releases/health-connect): stable 1.1.0 (2025-10-08). The licence was not read. This is what the existing local module uses.
- **iOS.** The ready-made apps with an iOS twin are separate apps. For an Expo app, `@appeeky/expo-healthkit` covers both platforms but was created 2026-09-05 and carries a non-standard licence text, so treat it as high risk. `kingstinct/react-native-healthkit` and `agencyenterprise/react-native-health` are iOS-only, MIT (GitHub API); their features were not reviewed. Apple HealthKit background delivery limits and App Store health-data rules were not researched.

## Not verified

- Play prices, ratings and Data safety sections for HC Webhook, Life Dashboard Companion and Health Sync.
- The exact text of Google's Play health policies, and whether they affect a household-owned gateway.
- Whether a sideloaded or never-declared app can obtain Health Connect permissions.
- Stability of a Health Connect record `id` across restore or device migration.
- Whether any maintainer will keep supporting the small single-author projects; the dates above are the only signal read.
- Life Dashboard Companion: why it requests the camera permission, and whether it declares the history permission.
- Health Assistant Android and HCGateway: deduplication fields and, for HCGateway, authentication.
- Home Assistant Companion: whether any custom-URL sending exists.
- HC Webhook's iOS app features, Tasker's price, and the licence of the Google client library.
