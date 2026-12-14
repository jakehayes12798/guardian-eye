import { test } from "node:test";
import assert from "node:assert/strict";
import { connections, handoff } from "../../mobile/src/handoffs.ts";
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
  );
  assert.deepEqual(
    rows.map((r) => r.reconnect),
    ["", "second", ""],
  );
  assert.doesNotMatch(JSON.stringify(rows), /hidden/);
  assert.match(rows[2].value, /Sync failed/);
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
  assert.match(login.value, /Sign in again/);
  assert.doesNotMatch(JSON.stringify([partial, failed, login]), /private/);
});
