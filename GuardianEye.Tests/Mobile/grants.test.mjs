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

import { act, mount, screen } from "./screen.mjs";
import { RequestOutcomeUnknown } from "../../mobile/src/gateway.ts";
test("Sharing keeps an uncertain revocation in context and checks server state without another write", async () => {
  const Household = screen("Household", {
    "./Authority": { Authority: "Authority" },
    "./Devices": { Devices: "Devices" },
    "./Capabilities": { Capabilities: "Capabilities" },
    "./Integrations": { Integrations: "Integrations" },
    "./SharingOverview": { SharingOverview: "Overview" },
  });
  const calls = [];
  let reject;
  const gateway = {
    has: () => true,
    call: async (...args) => {
      calls.push(args);
      if (args[0] === "list_health_shares")
        return { sharedByYouOrYourChildren: [], sharedWithYou: [] };
      return new Promise((_, fail) => {
        reject = fail;
      });
    },
  };
  const view = await mount(Household, { gateway, detail: "Sharing" });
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
    assert.equal(
      view.find("Action").find((action) => action.title === "Revoke this share")
        .disabled,
      true,
    );
    await act(async () => {
      reject(
        new RequestOutcomeUnknown("Request timed out. Refresh the grants."),
      );
      await pending;
    });
    assert.ok(
      view
        .find("Label")
        .some((row) => String(row.children).includes("timed out")),
    );
    assert.ok(
      view
        .find("Label")
        .some((row) => row.children === "Revoke Health access?"),
    );
    await view.press("Check whether access was removed");
    assert.deepEqual(calls, [
      ["revoke_health_share", { shareId: id }],
      ["list_health_shares"],
    ]);
    assert.ok(
      view
        .find("Label")
        .some((row) =>
          String(row.children).includes("no longer listed as active"),
        ),
    );
  } finally {
    await view.close();
  }
});
