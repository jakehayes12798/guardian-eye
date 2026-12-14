import test from "node:test";
import assert from "node:assert/strict";
import {
  authority,
  decide,
  signal,
  emergencyVersion,
} from "../../mobile/src/monitor.ts";
const version = "11111111-1111-4111-8111-111111111111";
const record = {
  state: "pending",
  version,
  scope: "Health",
  trigger: "Personal Home",
  intervalDays: 7,
  expiresAt: "2030-01-01T00:00:00Z",
  history: [],
};
test("review binds the frequency and exact consent version", async () => {
  const review = authority(record);
  assert.match(review.description, /7 days/);
  assert.deepEqual(review.choices, ["approve", "deny"]);
  assert.deepEqual(authority({ ...record, state: "active" }).choices, [
    "pause",
    "revoke",
  ]);
  for (const invalid of [
    { intervalDays: 3 },
    { version: emergencyVersion },
    { expiresAt: null },
    { state: "unknown" },
    { scope: "" },
  ])
    assert.throws(() => authority({ ...record, ...invalid }), /Refresh/);
  const call = async (name, args) => {
    assert.equal(name, "change_mobile_monitor");
    assert.deepEqual(args, { operation: "approve", version });
    return { state: "active", version: "22222222-2222-4222-8222-222222222222" };
  };
  await decide({ call }, "approve", review.version);
  await assert.rejects(
    decide(
      { call: async () => ({ ...record, state: "active" }) },
      "approve",
      version,
    ),
    /Refresh/,
  );
  await assert.rejects(
    decide({ call: async () => record }, "emergency", emergencyVersion),
    /Refresh/,
  );
});
test("foreground result omits source details, distinguishes a pause and rejects bad counts", () => {
  assert.deepEqual(signal([]), []);
  const reference = "0123456789abcdef0123456789abcdef";
  assert.match(
    signal([{ state: "paused", due: null, reference }])[0],
    /paused.*operator.*01234567/,
  );
  assert.doesNotMatch(
    signal([{ state: "paused", due: null, reference: "private" }])[0],
    /private/,
  );
  assert.deepEqual(signal([{ state: "active", due: 2, item: "synthetic" }]), [
    "2 opted-in Health reminders due today or overdue.",
  ]);
  for (const due of [-1, null, 1.5, "2"])
    assert.throws(() => signal([{ state: "active", due }]), /Refresh/);
});
