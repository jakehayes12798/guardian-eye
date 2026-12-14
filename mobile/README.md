# GuardianEye mobile

See [ADR 0024](../docs/adr/0024-mobile.md). Use Node 24 and pnpm 11.25.0 in this directory. Run `pnpm install --frozen-lockfile`, `pnpm check`, `pnpm test` and `pnpm bundle`. Without configuration a development build shows setup instructions and makes no gateway requests.

For Android, install Android Studio, the Android SDK and a compatible JDK. Set ANDROID_HOME and JAVA_HOME, enable USB debugging on a test phone, check `adb devices`, then run `pnpm android --device`. Restart Metro with `pnpm start`. Rebuild after changing native dependencies or callback settings. Generated android and ios folders are local build outputs. Regenerate from a clean checkout with `pnpm exec expo prebuild --platform android --no-install`. On macOS with Xcode and the correct signing team, use `pnpm ios --device` for the iOS path.

Copy .env.example to .env and replace the examples with public settings only. Keep credentials, signing material, tenant configuration files and private data out of source control and build logs. Use separate Auth0 native clients and origins for development and production.

For an authorized EAS project, configure the corresponding environment for each profile in eas.json. Use `eas build --platform android --profile development` for a native dev client, `--profile preview` for an internal APK or `--profile production` for a signed Android App Bundle. Manage signing credentials in the release environment. An exported JavaScript bundle alone does not validate an APK, installation or a real session.
