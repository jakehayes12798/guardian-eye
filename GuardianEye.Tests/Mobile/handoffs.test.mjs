import { test } from "node:test";
import assert from "node:assert/strict";
import { connections, handoff } from "../../mobile/src/handoffs.ts";
import { act, mount, screen } from "./screen.mjs";
import { GatewayError } from "../../mobile/src/gateway.ts";
test("bank reconnection is offered only for the flagged connection and provider errors stay private", () => {
  const rows = connections(
    {
      connections: [
        { status: "connected" },
        { status: "needs-reconnect", itemId: "second" },
        { status: "failed", lastError: "hidden" },
      ],
    },
    true,
    true,
  );
  assert.deepEqual(
    rows.map((r) => r.reconnect),
    ["", "second", ""],
  );
  assert.doesNotMatch(JSON.stringify(rows), /hidden/);
  assert.match(rows[2].value, /Sync failed/);
});
test("a bank row without a reconnect action gives an operator path", () => {
  const data = {
    connections: [{ status: "needs-reconnect", itemId: "fixture" }],
  };
  const [readOnly] = connections(data, true);
  assert.equal(readOnly.reconnect, "");
  assert.match(readOnly.value, /operator/);
  assert.doesNotMatch(readOnly.value, /Use Reconnect/);
  const [writable] = connections(data, true, true);
  assert.equal(writable.reconnect, "fixture");
  assert.match(writable.value, /Use Reconnect/);
});
test("handoffs accept only unexpired single-state gateway URLs", () => {
  const origin = "https://gateway.example.test";
  const linkUrl = origin + "/plaid/link?state=example";
  const expiresAt = "2099-01-01";
  assert.equal(handoff({ linkUrl, expiresAt }, origin, "bank"), linkUrl);
  for (const link of [
    origin + "/other",
    linkUrl + "&other=1",
    linkUrl + "#x",
    linkUrl.replace("gateway", "other"),
    "invalid",
    linkUrl.replace("https", "http"),
  ])
    assert.throws(
      () => handoff({ linkUrl: link, expiresAt }, origin, "bank"),
      /new link/,
    );
  assert.throws(
    () => handoff({ linkUrl, expiresAt: "2000-01-01" }, origin, "bank"),
    /expired/,
  );
});
test("Health distinguishes partial imports, failed sync and sign-in without exposing details", () => {
  const [partial, failed, login, structured] = connections(
    {
      connections: [
        {
          status: "active",
          lastError:
            "The last sync imported available data, but some health records could not be retrieved. Details: private",
        },
        { status: "active", lastError: "private" },
        { needsSignIn: true, lastError: "private" },
        { status: "active", partialSync: true },
      ],
    },
    false,
  );
  assert.equal(structured.value, partial.value);
  assert.match(partial.value, /Partial sync.*imported.*home server/);
  assert.doesNotMatch(partial.value, /failed/);
  assert.match(failed.value, /Sync failed.*next sync.*home server/);
  assert.match(login.value, /Sign-in needed.*home server operator/);
  assert.doesNotMatch(JSON.stringify([partial, failed, login]), /private/);
});

const origin = "https://gateway.example.test";
const valid = {
  linkUrl: origin + "/plaid/link?state=abc",
  expiresAt: "2099-01-01",
};

// Mount the real Handoff with a recording gateway and a recording browser.
async function mountHandoff(call, props = {}) {
  const opened = [];
  const Handoff = screen("Handoff", {
    "expo-web-browser": {
      openBrowserAsync: async (url) => {
        opened.push(url);
      },
    },
  });
  const calls = [];
  const gateway = {
    origin,
    has: () => true,
    call: (...args) => {
      calls.push(args);
      if (args[0] === "list_plaid_connections") return { connections: [] };
      return call(...args);
    },
  };
  const view = await mount(Handoff, {
    gateway,
    title: "Reconnect bank",
    kind: "bank",
    item: "item-2",
    ...props,
  });
  const action = (title) => view.find("Action").find((a) => a.title === title);
  const alert = () =>
    view.find("Label").find((l) => l.kind === "alert")?.children;
  // The Handoff element shares its title prop with its button, so press the
  // rendered Action rather than searching the whole tree by props.
  const press = (title) =>
    act(async () => {
      await action(title).onPress();
    });
  return { view, calls, opened, action, alert, press };
}

test("Handoff cancellation performs no gateway write and opens no browser", async () => {
  const { view, calls, opened, action, press } = await mountHandoff(
    async () => valid,
  );
  await press("Reconnect bank");
  assert.ok(action("Continue in browser"));
  await press("Cancel");
  assert.equal(calls.length, 0);
  assert.equal(opened.length, 0);
  assert.ok(action("Reconnect bank"));
  assert.equal(action("Continue in browser"), undefined);
  await view.close();
});

test("Handoff confirmation sends only the selected reconnect item and opens the validated link", async () => {
  const { view, calls, opened, press } = await mountHandoff(async () => valid);
  await press("Reconnect bank");
  await press("Continue in browser");
  assert.deepEqual(calls, [
    ["list_plaid_connections", { person: "me" }],
    ["start_plaid_link", { person: "me", reconnectItemId: "item-2" }],
    ["list_plaid_connections", { person: "me" }],
  ]);
  assert.deepEqual(opened, [valid.linkUrl]);
  await view.close();
});

test("Handoff repeated taps issue a single request", async () => {
  let release;
  const { view, calls, opened, action, press } = await mountHandoff(
    () =>
      new Promise((resolve) => {
        release = () => resolve(valid);
      }),
  );
  await press("Reconnect bank");
  await act(async () => {
    const tap = action("Continue in browser").onPress;
    const taps = [tap(), tap()];
    await new Promise((resolve) => setImmediate(resolve));
    release();
    await Promise.all(taps);
  });
  assert.equal(calls.filter(([tool]) => tool === "start_plaid_link").length, 1);
  assert.deepEqual(opened, [valid.linkUrl]);
  await view.close();
});

test("Handoff never opens an invalid or expired link and restores usable controls", async () => {
  for (const result of [
    { ...valid, linkUrl: origin + "/other" },
    { ...valid, linkUrl: "https://other.example.test/plaid/link?state=abc" },
    { ...valid, expiresAt: "2000-01-01" },
    {},
  ]) {
    const { view, opened, action, alert, press } = await mountHandoff(
      async () => result,
    );
    await press("Reconnect bank");
    await press("Continue in browser");
    assert.equal(opened.length, 0);
    assert.match(alert(), /invalid or expired.*request a new link/);
    assert.equal(action("Reconnect bank").disabled, undefined);
    await view.close();
  }
});

test("Handoff shows a gateway failure and allows another attempt", async () => {
  let attempt = 0;
  const { view, calls, opened, action, alert, press } = await mountHandoff(
    async () => {
      if (attempt++ === 0)
        throw new GatewayError("Gateway refused the request.");
      return valid;
    },
  );
  await press("Reconnect bank");
  await press("Continue in browser");
  assert.match(alert(), /Gateway refused the request/);
  assert.equal(opened.length, 0);
  await press("Reconnect bank");
  assert.equal(action("Continue in browser").disabled, false);
  await press("Continue in browser");
  assert.equal(calls.filter(([tool]) => tool === "start_plaid_link").length, 2);
  assert.deepEqual(opened, [valid.linkUrl]);
  assert.equal(alert(), undefined);
  await view.close();
});

test("Handoff hides unexpected error details behind a network message", async () => {
  const { view, opened, alert, press } = await mountHandoff(async () => {
    throw new Error("secret-token-value");
  });
  await press("Reconnect bank");
  await press("Continue in browser");
  assert.match(alert(), /Check your network and reconnect/);
  assert.doesNotMatch(alert(), /secret/);
  assert.equal(opened.length, 0);
  await view.close();
});
