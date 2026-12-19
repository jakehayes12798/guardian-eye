import { test } from "node:test";
import assert from "node:assert/strict";
import { back, initial, follow } from "../../mobile/src/navigation.ts";
import { matchesResult } from "../../mobile/src/query.ts";
import { connectionAfterBrowser } from "../../mobile/src/handoffs.ts";

test("contextual Back reverses the actual task path", () => {
  const finance = follow(initial, "Lenses", "Finance");
  const ask = follow(finance, "Ask", "Finance");
  assert.deepEqual(back(ask), finance);
  assert.deepEqual(back(back(ask)), initial);
});

test("filtering searches visible values as well as titles and detail", () => {
  const record = {
    title: "Example account",
    detail: "Checking",
    value: "42 USD",
  };
  for (const term of ["example", "CHECKING", "42 usd"]) {
    assert.ok(matchesResult(record, term));
  }
  assert.equal(matchesResult(record, "unknown"), false);
});

test("browser return is verified only by new authorized server evidence", () => {
  const previous = [{ itemId: "one", status: "needs-reconnect" }];
  const active = [{ itemId: "one", status: "active" }];
  assert.equal(connectionAfterBrowser(previous, previous, "one"), false);
  assert.equal(connectionAfterBrowser(previous, active, "one"), true);
  assert.equal(connectionAfterBrowser(active, active, "one"), false);
  assert.equal(connectionAfterBrowser([], active), true);
  assert.equal(
    connectionAfterBrowser(
      previous,
      [{ itemId: "other", status: "active" }],
      "one",
    ),
    false,
  );
});
