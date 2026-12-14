import { test } from "node:test";
import assert from "node:assert/strict";
import { describe } from "../../mobile/src/deviceStatus.ts";
test("permission changes reflect OS state without implying collection or push registration", () => {
  const [available, allowed, push] = describe({
    health: "available",
    usage: true,
    notifications: true,
  });
  assert.match(available, /No data types/);
  assert.match(allowed, /No app activity/);
  assert.match(push, /not registered/);
  const [missing, usage, notifications] = describe({
    health: "update",
    usage: false,
    notifications: false,
  });
  assert.match(missing, /update/);
  assert.match(usage, /off/);
  assert.match(notifications, /off/);
  assert.match(describe({ health: "unavailable" })[0], /unavailable/);
});
