import { test } from "node:test";
import assert from "node:assert/strict";
import {
  inspectCapabilities,
  describe,
} from "../../mobile/src/deviceStatus.ts";
test("permission changes reflect OS state without implying collection or push registration", () => {
  const [available, allowed, push] = describe({
    health: "available",
    notifications: true,
  });
  assert.match(available, /No data types/);
  assert.match(allowed, /No app activity/);
  assert.match(push, /notifications are allowed/);
  const [missing, usage, notifications] = describe({
    health: "update",
    notifications: false,
  });
  assert.match(missing, /update/);
  assert.match(usage, /not configured/);
  assert.match(notifications, /notifications are off/);
  assert.doesNotMatch(notifications, /Settings|turn on|enable/i);
  assert.match(describe({ health: "unavailable" })[0], /unavailable/);
});
test("a missing adapter and a failed inspection have distinct privacy-safe recovery paths", async () => {
  const logs = [];
  const report = (...entry) => logs.push(entry);
  assert.match(
    (await inspectCapabilities(null, report))[0],
    /missing.*Install/,
  );
  const failure = await inspectCapabilities(
    {
      async inspect() {
        throw Object.assign(Error("private"), { code: "ERR_CONTEXT_LOST" });
      },
    },
    report,
  );
  assert.match(failure[0], /ERR_CONTEXT_LOST.*device log/);
  assert.deepEqual(logs, [["capability-inspection", "ERR_CONTEXT_LOST"]]);
  assert.doesNotMatch(JSON.stringify(failure), /private/);
});
