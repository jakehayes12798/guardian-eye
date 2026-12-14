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
