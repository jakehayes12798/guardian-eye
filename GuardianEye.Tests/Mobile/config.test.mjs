import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { mobileModule } from "./screen.mjs";
const require = createRequire(import.meta.url);
const file = require.resolve("../../mobile/app.config.js");
function readConfig(env = {}) {
  const previous = process.env;
  try {
    process.env = env;
    delete require.cache[file];
    return require(file);
  } finally {
    process.env = previous;
  }
}
const valid = {
  AUTH0_DOMAIN: "login.example.test",
  AUTH0_CLIENT_ID: "native-example",
  GATEWAY_ORIGIN: "https://gateway.example.test",
  GATEWAY_AUDIENCE: "https://gateway.example.test/mcp",
};

test("offline prototype has no gateway and production requires public configuration", () => {
  assert.equal(readConfig().extra.gateway, null);
  assert.throws(
    () => readConfig({ APP_VARIANT: "production" }),
    /Set AUTH0_DOMAIN, AUTH0_CLIENT_ID, GATEWAY_ORIGIN and GATEWAY_AUDIENCE/,
  );
});
test("configured mobile builds require an explicit Auth0 API audience", () => {
  const { GATEWAY_AUDIENCE: _, ...withoutAudience } = valid;
  assert.throws(
    () => readConfig(withoutAudience),
    /GATEWAY_AUDIENCE.*Auth0 API Identifier/,
  );
  assert.equal(readConfig(valid).extra.gateway.audience, valid.GATEWAY_AUDIENCE);
});
test("Android startup initializes Auth0 only with complete runtime metadata", () => {
  const appConfig = readConfig(valid).extra.gateway;
  const calls = [];
  function boot(gateway) {
    return mobileModule("native.ts", {
      "react-native": { Platform: { OS: "android" } },
      "expo-constants": { expoConfig: { extra: { gateway } } },
      "expo/fetch": {
        fetch: () => {
          throw Error("Startup should never make a gateway request");
        },
      },
      "react-native-auth0": class {
        constructor(options) {
          calls.push(options);
          if (
            typeof options.domain !== "string" ||
            typeof options.clientId !== "string"
          ) {
            throw Error("Incomplete native Auth0 configuration");
          }
        }
      },
    }).client;
  }
  for (const malformed of [
    undefined,
    null,
    {},
    [],
    { domain: valid.AUTH0_DOMAIN },
    { ...appConfig, audience: "" },
    { ...appConfig, customScheme: 42 },
  ]) {
    assert.equal(boot(malformed), null);
  }
  assert.deepEqual(calls, []);
  assert.equal(typeof boot(appConfig).gateway, "function");
  assert.deepEqual(calls, [
    { domain: valid.AUTH0_DOMAIN, clientId: valid.AUTH0_CLIENT_ID },
  ]);
});
test("native callbacks are isolated by variant and platform identifiers match", () => {
  const dev = readConfig(valid);
  const prod = readConfig({
    ...valid,
    APP_VARIANT: "production",
    UNRELATED_SECRET: "private-example",
  });
  assert.notEqual(dev.android.package, prod.android.package);
  for (const app of [dev, prod]) {
    assert.equal(app.android.package, app.ios.bundleIdentifier);
    assert.equal(
      app.plugins[0][1].customScheme,
      app.extra.gateway.customScheme,
    );
    assert.equal(
      app.extra.gateway.customScheme,
      app.android.package + ".auth0",
    );
    assert.equal(app.android.allowBackup, false);
    const build = app.plugins.find(
      ([name]) => name === "expo-build-properties",
    );
    assert.equal(build?.[1].android.minSdkVersion, 26);
    assert.ok(!JSON.stringify(app).includes("private-example"));
  }
});
test("gateway rejects plaintext, ambiguous origins, embedded credentials and paths", () => {
  for (const origin of [
    "http://gateway.test",
    "https://a@b.test",
    "https://test.example/path",
    "https://test.example?x",
    "https://test.example#x",
  ]) {
    assert.throws(
      () => readConfig({ ...valid, GATEWAY_ORIGIN: origin }),
      /GATEWAY_ORIGIN/,
    );
  }
  assert.throws(
    () => readConfig({ ...valid, AUTH0_DOMAIN: "https://login.example.test" }),
    /AUTH0_DOMAIN/,
  );
});
