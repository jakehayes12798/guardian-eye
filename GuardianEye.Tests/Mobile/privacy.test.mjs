import { test } from "node:test";
import assert from "node:assert/strict";
import { enforcePrivacy } from "../../mobile/src/privacy.ts";
test("capture and switcher failures block the session with distinct safe diagnostics", async () => {
  const ok = async () => {};
  const fail = async () => {
    throw Object.assign(Error("private details"), { code: "ERR_NATIVE" });
  };
  const logs = [];
  const report = (...args) => logs.push(args);
  assert.equal(await enforcePrivacy({ capture: ok }), "ready");
  assert.equal(await enforcePrivacy({ capture: ok, switcher: ok }), "ready");
  assert.equal(
    await enforcePrivacy({ capture: fail, switcher: fail }, report),
    "blocked",
  );
  assert.equal(
    await enforcePrivacy({ capture: ok, switcher: fail }, report),
    "blocked",
  );
  assert.deepEqual(logs, [
    ["capture", "ERR_NATIVE"],
    ["switcher", "ERR_NATIVE"],
  ]);
});
