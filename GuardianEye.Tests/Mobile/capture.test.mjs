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

import { screen, mount } from "./screen.mjs";
test("Finance capture requires discovery and confirmation and can only import for me", async () => {
  const origin = "https://gateway.example.test";
  const uploadUrl = origin + "/finance/credit-report/import#state=synthetic";
  const calls = [],
    opened = [];
  const Handoff = screen("Handoff", {
    "expo-web-browser": { openBrowserAsync: async (url) => opened.push(url) },
  });
  const Lenses = screen("Lenses", { "./Handoff": { Handoff } });
  for (const [detail, allowed] of [
    ["Health", true],
    ["Finance", false],
    ["Finance", true],
  ]) {
    const gateway = {
      origin,
      has: (name) => name !== "start_credit_report_import" || allowed,
      call: async (...args) => {
        calls.push(args);
        return { uploadUrl, expiresAt: "2099-01-01" };
      },
    };
    const view = await mount(Lenses, { gateway, detail, open: () => {} });
    try {
      const entry = "Import a credit report";
      assert.equal(
        view.find("Action").some((a) => a.title === entry),
        allowed && detail === "Finance",
      );
      if (!allowed || detail !== "Finance") continue;
      await view.press(entry);
      await view.press("Cancel");
      assert.deepEqual(calls, []);
      assert.deepEqual(opened, []);
      await view.press(entry);
      await view.press("Continue in browser");
      assert.deepEqual(calls, [
        ["start_credit_report_import", { person: "me" }],
      ]);
      assert.deepEqual(opened, [uploadUrl]);
    } finally {
      await view.close();
    }
  }
});
