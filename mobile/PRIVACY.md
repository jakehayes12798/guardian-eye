# Mobile privacy and release checks

## Trust boundaries

- A stolen unlocked phone can expose an active session. Require a device lock. Native Auth0 owns credential storage and renewal. Cold start requires login. Clear credentials on logout or rejected renewal. Sign out before lending the phone. Use short access token lifetimes and remote revocation in Auth0.
- The gateway authenticates each MCP request. Configure native client scopes as documented in README. Recheck grants on every call. Never ship a database credential or trust a subject from a link. Deploy the active-guardian fix before enabling Household or Activity.
- Responses, filter text and pending confirmations live in component memory only. Leaving the screen, backgrounding, losing connectivity or signing out discards the views. A visible view can age until refreshed. Refresh before acting. The server must check permissions again when executing an action.
- No Analytics SDK, push payloads, on-disk record cache, photo permissions or offline upload queue. The native app stores the dashboard card choice for each Home view under a one-way account namespace. No record, account name, credential or tool result is stored in these preferences. Provider links are short-lived and passed to a browser. Browser history, third-party cookies and screenshots outside the app remain separate risks. Keep debugging and network inspection off for real accounts.
- A malicious link must not receive a bearer token. Use only the configured HTTPS origin, disable redirects and cookies, and check browser handoff origin, path, expiry and state. Auth0 handles native callbacks and PKCE. Use distinct registered callbacks per build variant.
- Never include tokens, tool arguments, results, identity claims or provider errors in reports. Submit only app version, OS version, operation name, status class and synthetic reproduction steps.

## Device verification before distribution

1. Install a fresh internal build. Test login cancellation, loss of network during renewal, revoked refresh token, invalid audience and switching between two synthetic members. Repeat after an upgrade.
2. Check Home, Lenses, Activity, sharing and Ask before and after a narrow grant and revocation. Try an expired guardianship. Background mid-load, then resume. Check the overview snapshot and screenshot protection on both OS families.
3. Test largest font, both themes, screen reader order, landscape and small screens. Verify focus and cancellation during a confirmation. Confirm that no write is replayed after a timeout.
4. Test an interrupted provider handoff and discarded upload. Confirm that returning to the app obtains fresh results. Inspect diagnostics and storage for synthetic markers. Keep push, background collection and delegated actions disabled until their services and policy checks are verified.
5. Build an internal APK and signed release bundle with the profiles in README. Verify the signing identity and version increase before distributing. The Mobile workflow publishes a standalone arm64 APK for install and startup checks. It uses the development package, the Expo debug signing key and an embedded JavaScript bundle. Gateway and Auth0 settings are left blank. Use a configured internal build to test sign-in. Native iOS signing, APNs, entitlement reviews, hardware checks and store distribution are outstanding.
