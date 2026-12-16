# Household mobile app setup

This guide is for the person operating a GuardianEye household and the people signing in on their phones. It describes the app and gateway configuration in the repository today; it does not imply that a public app-store release or every platform capability is available.

## Before you begin

The household administrator needs:

- A working GuardianEye Gateway reachable at a stable public HTTPS origin. The phone must be able to reach `https://<gateway-host>`; do not expose PostgreSQL, the document store, the local Lens stdio processes or administration endpoints.
- An Auth0 tenant and a **Native** application for each app environment (development/preview and production). Use Authorization Code with PKCE, no client secret, refresh-token rotation and offline access.
- The API audience configured for the Gateway and the permissions `guardianeye:read` and, only for members who should write, `guardianeye:write`.
- The public native Auth0 client ID, API audience and HTTPS Gateway origin. These are public client settings, not secrets.
- Access to the Gateway's protected configuration and the ability to restart/redeploy it.

The app uses the existing Auth0 identity model. A phone does not create a household identity or grant access by itself: every sign-in must map to an existing person account, and the Gateway checks the native client allow-list and the caller's permissions.

## Configure Auth0 and the Gateway

1. In Auth0, create or select a Native application for the target environment. Do not use a Machine-to-Machine application or put a client secret in the app.
2. Configure Authorization Code with PKCE and refresh-token rotation. Enable offline access so the native credentials manager can renew the session.
3. Register both callback and logout URLs. Replace `ID` and `DOMAIN` with the values for that environment:
   - Android: `ID.auth0://DOMAIN/android/ID/callback`
   - iOS: `ID.auth0://DOMAIN/ios/ID/callback`
   The app IDs are `app.guardianeye.mobile.dev` for development/preview and `app.guardianeye.mobile` for production. `DOMAIN` is the Auth0 hostname without a scheme.
4. Configure the Auth0 API audience to match the Gateway's configured audience. Grant `guardianeye:read` and, where appropriate, `guardianeye:write`.
5. Add the public native client ID to the Gateway setting `Gateway:MobileClientIds`. Configure `Gateway:MobileSessionClaim` to the issuer-signed access-token claim that uniquely identifies one interactive native login and remains stable across refreshes. Do not use a user-supplied device ID, a platform header, `sub` or a token ID.
6. Link each Auth0 login to its existing GuardianEye person account and add that login to the Gateway's account allow-list. For a new member, create/link the person and account through the supported Health Lens administration workflow before asking them to sign in. Household membership alone does not grant access to another adult's records.
7. Apply the core database migrations and rerun the Gateway role-provisioning/installation step before enabling native session registration. Restart the Gateway after configuration changes.

Keep tenant-specific values and secret material in the host's protected configuration or secret manager. Do not commit tenant IDs, private URLs, client secrets, access tokens, refresh tokens, signing credentials or real household names.

## Install the app

The repository currently defines these EAS build profiles in `mobile/eas.json`:

- **Development:** internal development-client build; intended for developers.
- **Preview:** internal Android APK, suitable for installing and testing on household devices.
- **Production:** signed Android App Bundle for a store distribution workflow. A store listing and public release are not implied by this profile alone.

For a household pilot, use an authorized preview APK from the project's EAS build. Share it privately with the intended household members, install it on Android, and install future preview builds the same way when updating. Do not download APKs from unofficial mirrors. For iOS, a signed internal or store distribution build requires the appropriate Apple developer account, signing team and distribution setup; the repository does not provide a universal public iOS download link.

Minimum Android version is Android 8.0 (API 26). iOS is a supported build target, but distribution requires Apple signing and a registered iOS callback. The app must be built as a native development/preview/production build; Expo Go and a JavaScript bundle alone do not validate native sign-in or device capabilities.

## First sign-in

1. Install the app from the household administrator's approved distribution.
2. Open GuardianEye and confirm the environment is the one the administrator configured.
3. Sign in with the Auth0 account already linked to your GuardianEye person account.
4. Complete the system-browser Auth0 sign-in. The app requests the API audience and read/write scopes; the Gateway still decides which tools and records the account may access.
5. Confirm the app reaches the Gateway and loads the household areas available to that account. If access is denied, ask the administrator to check the login mapping, allow-list, client ID, API audience and grants. Do not share passwords or tokens with the administrator.

## Add another household member

1. The administrator creates or identifies the person's GuardianEye record and links the member's Auth0 issuer/subject login to it.
2. Grant only the domains and records that person should access. Do not assume that sharing a household grants access to every adult's personal Health records.
3. Add the correct public native client ID to the Gateway allow-list if this is a new app environment; it is normally shared by members using the same app build.
4. Ask the member to install the approved build and sign in with their own Auth0 account.
5. Verify access using that member's account and synthetic or deliberately shared records. Confirm that unrelated personal records remain inaccessible.

## Sign out, lost phones and retired phones

- To switch accounts, use the app's sign-out action and wait for it to finish. The app clears local credentials before completing browser logout. If browser logout is interrupted, close the Auth0 browser session before signing in as another person.
- For a lost or compromised phone, revoke the corresponding refresh-token/session at Auth0 and immediately remove or revoke the member's Gateway access. Do not rely on uninstalling the app or waiting for an access token to expire.
- The Gateway keeps revoked native-session records as tombstones. A revoked session is rejected on subsequent Gateway requests even if a renewed access token still carries the same session claim.
- When retiring a phone, sign out, revoke its Auth0 refresh token/session, and remove its Gateway registration/access as appropriate. Signing out locally does not itself remove the server-side registration.

## Verify a working installation

The administrator should verify all of the following with two synthetic member accounts before using real household data:

- The public HTTPS Gateway health endpoint returns HTTP 200 and a healthy status.
- The phone can complete Auth0 login and reach the Gateway's MCP endpoint.
- The token's issuer, audience, scopes, native client ID and configured session claim are valid.
- The signed-in login maps to the intended person account and only the intended tools are available.
- A member cannot read another adult's personal records without an explicit grant.
- Revoking the native session or account access causes a subsequent request to be rejected.
- Sign-out clears local credentials; an interrupted browser logout produces the app's explicit recovery message.
- TalkBack/VoiceOver, increased font size, dark mode, small screens and platform Back/navigation behavior are usable.

The operator health endpoint is a liveness check, not proof that Auth0, the database, a particular account grant or every Lens is healthy.

## Troubleshooting

The app records only a sanitized stage and error code for native sign-in diagnostics. It does not record tokens, authorization responses or raw exception messages.

| Diagnostic or message | Likely cause | Next step |
|---|---|---|
| `authorize` with a specific Auth0 error code | Browser authorization failed, or the callback, tenant domain, API audience or requested permissions do not match | Check the exact Android/iOS callback and logout URLs, Auth0 domain, API audience, PKCE/native application type and granted scopes. A user-cancelled sign-in is not an administrator failure; retry when ready. |
| `secure_store` with a specific error code | Auth0 sign-in succeeded but the device credential manager could not save credentials | Check device secure storage and lock-screen settings. Do not hand the phone to another person until the app's credentials have been cleared. |
| `unclassified` | The native library did not expose a safe, recognized error code | Use the stage, then inspect Auth0 configuration and device logs without collecting tokens or raw authorization data. |
| “Native session rejected” | The signed session claim is missing, unlinked, revoked or no longer matches the registered session | Sign in again. If it repeats, the operator should check `Gateway:MobileSessionClaim`, the Auth0 access-token claim, the linked login and the active/revoked mobile-session row. |
| “Gateway access denied” | The login is not allow-listed or the account lacks the requested API permission/tool grant | Check the linked person account, Gateway allow-list, client ID, API audience/scopes and record-level grants. |
| “Gateway request limit was reached” | The Gateway rate limit was reached | Wait a minute and retry. If it persists, the operator should inspect Gateway health and rate-limit logs. |
| “The gateway sent an unexpected response” | The phone and Gateway may be on incompatible versions, or the response was not valid MCP JSON/SSE | Update the app and Gateway together, then retry. |
| Network/reconnect message | The phone cannot reach the configured HTTPS origin, or the request was interrupted | Check Wi-Fi/mobile data, the public HTTPS origin, Gateway health and host availability. |

Do not post raw device logs, request bodies, tokens, tenant-specific values or household data in a public issue. Share only the stage and sanitized code.

## Android and iOS differences

- **Android:** Android 8.0 (API 26) is the minimum supported version. The current native capability layer can report Health Connect availability and notification status; Usage Access is disabled by default and requires a separate, deliberate user action. Android Back behavior is implemented.
- **iOS:** iOS uses its own Auth0 callback and Keychain credential storage. The current app does not request HealthKit or Screen Time access, and Android Usage Access has no equivalent enabled in this build. APNs, background tasks and other Apple entitlements require separate setup.
- Do not assume that an Android capability, background collection flow or permission prompt exists on iOS. Check the current platform capability screen and release notes before relying on one.

## Related developer documentation

For Node/pnpm setup, native builds, environment variables, callback registration details and device-development commands, see [mobile/README.md](../mobile/README.md). For server installation, protected settings, database migrations and recovery, see the [operations guide](operations.md).
