import { test } from "node:test";
import assert from "node:assert/strict";
import { loadQuery } from "../../mobile/src/query.ts";
import { views } from "../../mobile/src/lensViews.ts";
const tick = () => new Promise((resolve) => setImmediate(resolve));
function query(states) {
  const request = Promise.withResolvers();
  const dispose = loadQuery(
    () => request.promise,
    (x) => [x],
    (state) => states.push(state),
  );
  return { ...request, dispose };
}
test("sibling queries settle independently, retry resets errors and refresh drops old records", async () => {
  const a = [],
    b = [];
  const one = query(a),
    two = query(b);
  one.resolve("record");
  await tick();
  assert.deepEqual(a.at(-1).items, ["record"]);
  assert.deepEqual(b, [{ error: "" }]);
  two.reject(Error("private"));
  await tick();
  assert.match(b.at(-1).error, /reconnect/);
  assert.doesNotMatch(b.at(-1).error, /private/);
  assert.deepEqual(a.at(-1).items, ["record"]);
  const retry = query(b);
  assert.deepEqual(b.at(-1), { error: "" });
  retry.resolve("new");
  await tick();
  assert.deepEqual(b.at(-1).items, ["new"]);
  query(b).dispose();
  assert.deepEqual(b.at(-1), { error: "" });
});
test("cleanup discards both late successes and late failures", async () => {
  const states = [];
  const a = query(states),
    b = query(states);
  a.dispose();
  b.dispose();
  a.resolve("private");
  b.reject(Error("private"));
  await tick();
  assert.deepEqual(states, [{ error: "" }, { error: "" }]);
});
test("stopped and corrected claims remain distinguishable from current records", () => {
  const view = views.find((v) => v.tool === "search_health_records");
  for (const status of ["stopped", "corrected", "current"]) {
    const [row] = view.project({ records: [{ display: "Example", status }] });
    assert.equal(row.value, status);
  }
});
test("Health recents asks the gateway to omit standalone provenance", () => {
  const view = views.find((v) => v.tool === "search_health_records");
  assert.deepEqual(view.args, {
    person: "me",
    limit: 20,
    includeProvenance: false,
  });
  assert.match(view.emptyMessage, /No recent clinical records/);
});
