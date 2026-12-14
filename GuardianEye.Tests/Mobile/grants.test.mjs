import { test } from "node:test";
import assert from "node:assert/strict";
import { grants, revoke } from "../../mobile/src/grants.ts";
const id = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
test("health shares retain direction, tier and expiration", () => {
  const [sent, received] = grants({
    sharedByYouOrYourChildren: [
      {
        records: "Example",
        with: "Recipient",
        shareId: id,
        includesSensitive: true,
      },
    ],
    sharedWithYou: [{ records: "Another", expires: "2030-02-02" }],
  });
  assert.match(sent.title, /Recipient/);
  assert.match(sent.detail, /sensitive/);
  assert.match(received.title, /with you/);
  assert.match(received.detail, /Expires/);
});
test("only the selected share can be revoked and the response must match", async () => {
  const calls = [];
  const gateway = {
    call: async (...args) => {
      calls.push(args);
      return { revoked: id };
    },
  };
  await assert.rejects(revoke(gateway, ""), /Refresh/);
  await revoke(gateway, id);
  assert.deepEqual(calls, [["revoke_health_share", { shareId: id }]]);
  await assert.rejects(
    revoke({ call: async () => ({ revoked: "other" }) }, id),
    /did not confirm/,
  );
});

import { trackResults, act, mount, screen } from "./screen.mjs";
import { GatewayError } from "../../mobile/src/gateway.ts";
test("Household cancels without a write, guards double taps and reloads after a rejected revocation", async () => {
  let mounts = 0;
  const Household = screen("Household", {
    "./Authority": { Authority: "Authority" },
    "./Devices": { Devices: "Devices" },
    "./Capabilities": { Capabilities: "Capabilities" },
    "./Integrations": { Integrations: "Integrations" },
    "./SharingOverview": { SharingOverview: "Overview" },
    "./Results": { Results: trackResults(() => mounts++) },
  });
  const calls = [];
  let reject;
  const gateway = {
    has: () => true,
    call: (...args) => {
      calls.push(args);
      return new Promise((_, fail) => {
        reject = fail;
      });
    },
  };
  const view = await mount(Household, { gateway });
  const select = async () =>
    act(async () =>
      view
        .find("Results")[0]
        .project({
          sharedByYouOrYourChildren: [{ shareId: id }],
          sharedWithYou: [],
        })[0]
        .action.props.onPress(),
    );
  try {
    assert.equal(mounts, 1);
    await select();
    await view.press("Cancel");
    assert.equal(calls.length, 0);
    await select();
    const confirm = view
      .find("Action")
      .find((action) => action.title === "Revoke this share").onPress;
    let pending;
    await act(async () => {
      pending = confirm();
      await confirm();
    });
    assert.deepEqual(calls, [["revoke_health_share", { shareId: id }]]);
    assert.ok(view.find("Action").every((action) => action.disabled));
    await act(async () => {
      reject(new GatewayError("Request timed out. Refresh the grants."));
      await pending;
    });
    assert.ok(
      view
        .find("Label")
        .some((row) => String(row.children).includes("timed out")),
    );
    assert.equal(mounts, 3);
    await select();
    assert.ok(view.find("Action").every((action) => !action.disabled));
  } finally {
    await view.close();
  }
});
