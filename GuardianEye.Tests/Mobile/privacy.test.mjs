import { test } from "node:test";
import assert from "node:assert/strict";
import { enforcePrivacy } from "../../mobile/src/privacy.ts";
test("private screens wait for native protection and fail closed without surfacing platform details", async () => {
  assert.equal(await enforcePrivacy(async () => {}), "ready");
  assert.equal(
    await enforcePrivacy(async () => {
      throw Error("private detail");
    }),
    "blocked",
  );
});
