import { test } from "node:test";
import assert from "node:assert/strict";
import { initial, navigate, back } from "../../mobile/src/navigation.ts";
test("personal landing, tab state, reselect and Android back navigation", () => {
  assert.equal(initial.tab, "Home");
  assert.equal(back(initial), undefined);
  const detail = navigate(initial, "Lenses", "health");
  const resumed = navigate(navigate(detail, "Activity"), "Lenses");
  assert.equal(resumed.detail.Lenses, "health");
  assert.deepEqual(back(resumed), navigate(resumed, "Lenses"));
  assert.equal(back(back(resumed)).tab, "Home");
  assert.deepEqual(initial.detail, {});
});
