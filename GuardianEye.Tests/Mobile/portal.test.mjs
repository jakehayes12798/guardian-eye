import { test } from "node:test";
import assert from "node:assert/strict";
import { handoff } from "../../mobile/src/handoffs.ts";
import { act, mount, screen } from "./screen.mjs";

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

test("a discovered portal signs in using only its exact provider after confirmation", async () => {
  const calls = [],
    opened = [];
  const Handoff = screen("Handoff", {
    "expo-web-browser": { openBrowserAsync: async (link) => opened.push(link) },
  });
  const Integrations = screen("Integrations", { "./Handoff": { Handoff } });
  const provider = "a1b2c3d4-0000-4000-8000-111222333444";
  const exact = { name: portal.title, id: provider };
  const partial = { name: portal.title + " West", id: "partial-match" };
  let lookup = { providers: [partial, exact], connections: [] };
  const gateway = {
    origin,
    has: (name) => name !== "start_health_connection",
    call: async (...args) => {
      calls.push(args);
      return args[0] === "list_health_providers" ? lookup : response;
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
    assert.equal(entries[0].action.type, "Action");
    const begin = () => act(async () => entries[0].action.props.onPress());
    const confirm = () => view.press("Continue in browser");
    const choice = view;
    const scopedLookup = [
      "list_health_providers",
      { nameContains: portal.title },
    ];
    try {
      await begin();
      await choice.press("Cancel");
      assert.deepEqual(calls, []);
      for (const [data, reason] of [
        [{ providers: [partial] }, /could not find/i],
        [
          { providers: [exact, { ...exact, id: "duplicate" }] },
          /more than one/i,
        ],
        [{ providers: [exact], hasMore: true }, /could not verify/i],
        [{ providers: [{ name: portal.title }] }, /missing its record ID/i],
      ]) {
        lookup = data;
        await begin();
        await confirm();
        assert.deepEqual(calls.splice(0), [scopedLookup]);
        assert.deepEqual(opened, []);
        const error = choice
          .find("Label")
          .find((label) => label.kind === "alert");
        assert.match(error.children, reason);
        assert.match(error.children, /home server operator/i);
        await choice.press("Cancel");
      }
      lookup = { providers: [partial, exact], connections: [] };
      await begin();
      await confirm();
      assert.deepEqual(calls, [
        scopedLookup,
        [
          "start_health_connection",
          { person: "me", provider, systemSlug: portal.slug },
        ],
        ["list_health_providers", {}],
      ]);
      assert.deepEqual(opened, [url.href]);
    } finally {
      // Integrations owns the handoff and its return state.
    }
  } finally {
    await view.close();
  }
});
