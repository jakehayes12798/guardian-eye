import { test } from "node:test";
import assert from "node:assert/strict";
import { handoff } from "../../mobile/src/handoffs.ts";
test("capture preserves the one-use fragment without allowing a query string or external URL", () => {
  const origin = "https://gateway.example.test";
  const uploadUrl = origin + "/finance/credit-report/import#state=synthetic";
  const expiresAt = "2099-01-01";
  assert.equal(handoff({ uploadUrl, expiresAt }, origin, "report"), uploadUrl);
  for (const bad of [
    uploadUrl.replace("#", "?"),
    uploadUrl.replace("gateway", "external"),
    uploadUrl + "?other",
    origin + "/#state=example",
  ]) {
    assert.throws(
      () => handoff({ uploadUrl: bad, expiresAt }, origin, "report"),
      /expired/,
    );
  }
});
