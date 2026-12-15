# Mobile client and platform boundaries

- Status: Accepted (built: #249 is done, and #250 to #263 are merged and awaiting verification on a real device)
- Date: 2026-12-13
- Related: #159 (mobile app) and #249 (architecture), Android first

## Decision

Use Expo with React Native and strict TypeScript. Check in the app config and lockfile. Regenerate native projects with Expo prebuild. Native Auth0 callbacks and screen capture protection require a development build. Expo Go cannot exercise these contracts. Use config plugins for manifest changes and local Expo modules with platform-specific implementations for future collectors. Keep credentials and SDK-specific types inside native adapters.

Five fixed tabs can use a typed React state model with separate drill-down state. Adopt a navigation library when nested stacks and verified incoming links warrant it. Use React state for in-memory view data. Discard responses when their session or screen changes. Requery the gateway on focus. Avoid a persistent query cache, Redux and offline copies of records. Use HTTPS requests with cancellation to the existing stateless MCP endpoint. Use Auth0's native credentials manager for login and renewal. Do not maintain a second token store.

Use React Native controls for accessible forms and native scalable text. Defer a form library until multi-step validation requires one. Prefer labeled values over charts without a meaningful series. SVG supports icons and future graphs with equivalent text. Use Node's test runner for shared logic and synthetic PostgreSQL fixtures for authorization. Device checks cover native lifecycle, callbacks, accessibility and visual behavior.

## Consequences

The gateway authorizes each request and the Lenses enforce subject, tier and ownership. The app never broadens remote tool access. New activity, delegated actions, capture and background synchronization need server contracts before the UI can promise them.

Share the same application code with iOS. Use Apple signing, a separate native callback registration and Keychain validation. APNs, background tasks and HealthKit require their own entitlements and review. Usage access on Android has no assumed iOS equivalent. No collector permissions are requested by the foundation.
