import { test } from "node:test";
import assert from "node:assert/strict";
import { history } from "../../mobile/src/history.ts";
test("activity preserves distinct audit events and never displays fallback login identifiers", () => {
  const event = {
    viewedBy: "hidden-identifier",
    tool: "example_read",
    outcome: "denied",
    records: "Sample",
  };
  assert.equal(history([event, event]).length, 2);
  const denied = history([event, { ...event, outcome: "allowed" }], true);
  assert.equal(denied.length, 1);
  assert.doesNotMatch(JSON.stringify(denied), /hidden-identifier/);
  assert.match(denied[0].detail, /example read/);
});
