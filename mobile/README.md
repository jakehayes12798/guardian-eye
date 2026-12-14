# GuardianEye mobile

See [ADR 0024](../docs/adr/0024-mobile.md). Use Node 24 and pnpm 11.25.0 in this directory. Run `pnpm install --frozen-lockfile`, `pnpm check`, `pnpm test` and `pnpm bundle`. Without configuration a development build shows setup instructions and makes no gateway requests.

Use Android 8.0 (API 26) or newer for the native Auth0 SDK. For Android, install Android Studio, the Android SDK and a compatible JDK. Set ANDROID_HOME and JAVA_HOME, enable USB debugging on a test phone, check `adb devices`, then run `pnpm android --device`. Restart Metro with `pnpm start`. Rebuild after changing native dependencies or callback settings. Generated android and ios folders are local build outputs. Regenerate from a clean checkout with `pnpm exec expo prebuild --platform android --no-install`. On macOS with Xcode and the correct signing team, use `pnpm ios --device` for the iOS path.

Copy .env.example to .env and replace the examples with public settings only. Keep credentials, signing material, tenant configuration files and private data out of source control and build logs. Use separate Auth0 native clients and origins for development and production.

For an authorized EAS project, configure the corresponding environment for each profile in eas.json. Use `eas build --platform android --profile development` for a native dev client, `--profile preview` for an internal APK or `--profile production` for a signed Android App Bundle. Manage signing credentials in the release environment. An exported JavaScript bundle alone does not validate an APK, installation or a real session.

## Native sign-in

Register a separate Auth0 Native application per environment. Use Authorization Code with PKCE, no client secret, refresh token rotation, offline access and the existing API audience. Grant the API permissions guardianeye:read and, for authorized writers, guardianeye:write. Set Gateway:MobileClientIds on the server to the public native client IDs before enabling them. Verify the validated JWT includes azp or client_id matching that list. Other clients retain existing policy. Each person still needs a gateway allow-list entry and a linked person account.

In Auth0 allow **both** callback and logout URLs for each platform. Replace ID with app.guardianeye.mobile.dev for development and preview or app.guardianeye.mobile for production. Replace DOMAIN with AUTH0_DOMAIN.

- Android uses `ID.auth0://DOMAIN/android/ID/callback`.
- iOS uses `ID.auth0://DOMAIN/ios/ID/callback`.

Use the Auth0 Universal Login recovery flow for a forgotten password. Cold starts require interactive sign-in. The native credentials manager handles renewal during use. Sign out before handing off a device. Local credentials are cleared before browser logout. If browser logout is interrupted, close the browser session too. Revoke lost-device refresh tokens in Auth0. Access tokens may remain valid until expiry, so remove gateway access immediately for compromised accounts.

Test with two synthetic members. Confirm tools/list and tools/call are limited by scopes and local policy, switch accounts during a slow request, then revoke access and check that returning to the foreground reloads protected data. Never include tokens or request bodies in diagnostics.


## Safe diagnostics

Auth0 sign-in failures retain a sanitized stage and error code in the device diagnostic log (visible through Metro or Android `adb logcat`). The app never logs access tokens, refresh tokens, authorization responses or raw exception messages. Use the stage and code to check callback registration, tenant/API configuration or device secure storage.

## Shell

Workspace keeps a tab and optional drill-down key per destination. Reselect a tab to return to its root. Android Back returns to the parent and then Home. Screen data is mounted only while visible. Shared controls in src/ui.tsx use system light and dark palettes, midnight blue surfaces, bronze captions, teal actions, scalable text and a 48-point minimum action target. Cards use 18-point padding with 10-point spacing. Navigation scrolls horizontally at large font scales. Verify TalkBack, increased font size, small screens, dark mode and Android Back on device.

## Native registration

Apply the core migrations and refresh the gateway role permissions before enabling registration. Configure Gateway:MobileClientIds and Gateway:MobileSessionClaim. The latter must name an issuer-signed access-token claim unique to one interactive native login and stable across refreshes. Verify both properties in the tenant before deployment. Do not use a subject, user-supplied identifier, token identifier or platform header. Without this configured claim, device management stays off. When enabled, a missing session claim, unmapped login or revoked session fails authentication.

A registration represents a login session on a device. Reinstalling or starting a new browser login can produce another registration. Use the short ID, last contact and optional label to tell sessions apart. The platform header is descriptive only. The gateway stores a digest of the session claim and keeps revoked rows to prevent reuse. A disconnected session cannot call MCP again, even with a renewed token carrying the same claim. Use Auth0 to block future logins if a phone or account is compromised. Signing out locally does not remove a registration. Manage old sessions under Household. Collector permissions and last successful sync remain unavailable until there are collectors.

## Platform verification

| Capability | Android | iOS |
| --- | --- | --- |
| Native sign-in and session renewal | Auth0 native client | Separate Auth0 callback and Keychain |
| Screen privacy | Capture prevention | Capture prevention and app switcher overlay |
| OS inspection | Health Connect availability and notification status. Usage Access is disabled | No HealthKit or Screen Time requests |
| Background collection and push | Awaiting ingestion and delivery contracts | Requires separate entitlements and APNs |
| Device sessions | Signed session claim | Same claim and gateway checks |

On a Mac with Xcode, run `pnpm exec expo prebuild --platform ios` and `pnpm ios --device` with the development client configuration. Register the device and bundle identifier with the signing team before an internal distribution build. Test Universal Login, interrupted login, renewal, reinstall, the app switcher during a request and VoiceOver. Do not rely on uninstall to clear Keychain state. For distribution use the production environment and distinct bundle identifier with `eas build --platform ios --profile production` after completing the privacy checklist. No Apple account, signing key or push credential belongs in the project.

## Foreground automation

With native registration enabled, Household shows the personal Health monitor and the last 20 decisions and outcomes for this login. Apply the core migration and rerun gateway role provisioning first. Prepare a daily or weekly schedule and approve that exact proposal within ten minutes. On the next personal Home visit the gateway counts active, opted-in Health reminders due by today (UTC). The frequency limit spans devices and survives a pause or schedule change. A failed source check pauses the monitor. Review Health access and sources before approving a fresh proposal.

Emergency pause stops new checks for this login on every device, including when the displayed version is stale. It cannot interrupt a check already running. Consent covers only the foreground count. It confers no rights over other people, background work, notifications, external actions or edits. Other action approvals and event delivery depend on #217 and #235. Verify denial, expiry, simultaneous Home visits, emergency pause and isolation with two test accounts after deployment.
