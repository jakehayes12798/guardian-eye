// Native callbacks and the JS client use the same build-time values.
const release = process.env.APP_VARIANT === "production";
const id = release ? "app.guardianeye.mobile" : "app.guardianeye.mobile.dev";
const domain = process.env.AUTH0_DOMAIN || "login.example.invalid";
const clientId = process.env.AUTH0_CLIENT_ID || "";
const audience = process.env.GATEWAY_AUDIENCE || "guardianeye-mcp";
const origin = process.env.GATEWAY_ORIGIN || "";
const configured = !!(process.env.AUTH0_DOMAIN && clientId && origin);
if (!/^(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}$/.test(domain))
  throw Error(
    "Invalid AUTH0_DOMAIN. Enter the lowercase Auth0 hostname without a scheme or path.",
  );
if (
  origin &&
  (!/^https:\/\/[a-z0-9.-]+(:[0-9]+)?$/.test(origin) ||
    new URL(origin).origin !== origin)
)
  throw Error(
    "Invalid GATEWAY_ORIGIN. Use a canonical HTTPS origin without a path or trailing slash.",
  );
if (release && !configured)
  throw Error(
    "Production configuration incomplete. Set AUTH0_DOMAIN, AUTH0_CLIENT_ID and GATEWAY_ORIGIN before building.",
  );

module.exports = {
  name: release ? "GuardianEye" : "GuardianEye Dev",
  slug: "guardianeye",
  version: "0.1.0",
  platforms: ["android", "ios"],
  userInterfaceStyle: "automatic",
  icon: "./assets/icon.png",
  android: {
    package: id,
    allowBackup: false,
    blockedPermissions: [
      "android.permission.RECORD_AUDIO",
      "android.permission.READ_EXTERNAL_STORAGE",
      "android.permission.WRITE_EXTERNAL_STORAGE",
    ],
  },
  ios: { bundleIdentifier: id, supportsTablet: true },
  plugins: [
    ["react-native-auth0", { domain, customScheme: id + ".auth0" }],
    ["expo-build-properties", { android: { minSdkVersion: 26 } }],
  ],
  extra: {
    gateway: configured
      ? { domain, clientId, origin, audience, customScheme: id + ".auth0" }
      : null,
  },
};
