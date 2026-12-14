import { test } from "node:test";
import assert from "node:assert/strict";
import { handoff } from "../../mobile/src/handoffs.ts";
import { mount, screen } from "./screen.mjs";

const origin = "https://gateway.example.test";
const portal = {
  title: "Synthetic Hospital",
  slug: "synthetic-hospital",
  fhirBase: "https://records.example.test/fhir/R4",
};
const url = new URL("https://login.example.test/authorize");
for (const [key, value] of Object.entries({
  aud: portal.fhirBase,
  redirect_uri: origin + "/health-systems/callback",
  response_type: "code",
  state: "synthetic-oauth-state-123",
  code_challenge_method: "S256",
  code_challenge: "x".repeat(43),
}))
  url.searchParams.set(key, value);
const response = { signInLink: url.href, expires: "2099-01-01" };

test("the portal link requires the selected FHIR system, gateway callback, PKCE and unexpired HTTPS", () => {
  assert.equal(handoff(response, origin, "portal", portal), url.href);
  for (const [key, value] of [
    ["redirect_uri", "https://other.example.test/health-systems/callback"],
    ["aud", "https://other.example.test"],
    ["response_type", "token"],
    ["code_challenge_method", "plain"],
    ["state", ""],
  ]) {
    const invalid = new URL(url);
    invalid.searchParams.set(key, value);
    assert.throws(
      () =>
        handoff(
          { ...response, signInLink: invalid.href },
          origin,
          "portal",
          portal,
        ),
      /new link/,
    );
  }
  for (const signInLink of [
    url.href + "&state=extra",
    url.href.replace("https:", "http:"),
    url.href + "#extra",
    url.href.replace("login.", "user@"),
  ]) {
    assert.throws(
      () => handoff({ ...response, signInLink }, origin, "portal", portal),
      /new link/,
    );
  }
  assert.throws(
    () =>
      handoff({ ...response, expires: "2000-01-01" }, origin, "portal", portal),
    /expired/,
  );
});

test("the integration screen offers only discovered portal choices and sends the confirmed request for me", async () => {
  const calls = [],
    opened = [];
  const Handoff = screen("Handoff", {
    "expo-web-browser": { openBrowserAsync: async (link) => opened.push(link) },
  });
  const Integrations = screen("Integrations", { "./Handoff": { Handoff } });
  const gateway = {
    origin,
    has: (name) => name !== "start_health_connection",
    call: async (...args) => {
      calls.push(args);
      return response;
    },
  };
  const unconfigured = await mount(Integrations, { gateway });
  try {
    assert.equal(
      unconfigured
        .find("Results")
        .some((row) => row.tool === "list_connectable_health_systems"),
      false,
    );
  } finally {
    await unconfigured.close();
  }
  const view = await mount(Integrations, {
    gateway: { ...gateway, has: () => true },
  });
  try {
    const panel = view
      .find("Results")
      .find((row) => row.tool === "list_connectable_health_systems");
    const entries = panel.project([
      { name: portal.title, slug: portal.slug, fhirBase: portal.fhirBase },
      { name: "Invalid slug", slug: "Bad-Slug", fhirBase: portal.fhirBase },
      { name: "Unsafe", fhirBase: "http://records.example.test" },
    ]);
    assert.equal(entries.length, 1);
    const selector = await mount(
      entries[0].action.type,
      entries[0].action.props,
    );
    await selector.press("Choose provider for " + portal.title);
    const provider = "Synthetic Health Group";
    const options = selector
      .find("Results")[0]
      .project({ providers: [{ name: provider }] });
    assert.equal(options.length, 1);
    const choice = await mount(Handoff, options[0].action.props);
    try {
      await choice.press("Sign in for " + provider);
      await choice.press("Cancel");
      assert.deepEqual(calls, []);
      await choice.press("Sign in for " + provider);
      await choice.press("Continue in browser");
      assert.deepEqual(calls, [
        [
          "start_health_connection",
          { person: "me", provider, systemSlug: portal.slug },
        ],
      ]);
      assert.deepEqual(opened, [url.href]);
    } finally {
      await choice.close();
      await selector.close();
    }
  } finally {
    await view.close();
  }
});
