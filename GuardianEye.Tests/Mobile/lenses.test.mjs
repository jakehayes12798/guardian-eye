import { test } from "node:test";
import assert from "node:assert/strict";
import { available, views } from "../../mobile/src/lensViews.ts";
test("capabilities drive each view, personal reads use me and never guess a subject", () => {
  const options = available({
    has: (name) => name === "list_finance_accounts",
  });
  assert.equal(options.length, 1);
  assert.equal(options[0].args.person, "me");
  const [row] = options[0].project({
    accounts: [
      { name: "Example", currentBalance: 0, mask: "hidden", currency: "USD" },
    ],
  });
  assert.match(row.value, /0/);
  assert.ok(!JSON.stringify(row).includes("hidden"));
  assert.throws(() => options[0].project({}), /gateway version/);
});
test("Lens adapters preserve provenance and order due items by date", () => {
  const project = (tool) => views.find((view) => view.tool === tool).project;
  assert.equal(
    project("list_pets")([{ name: "Example", Species: "Canine" }])[0].detail,
    "Canine",
  );
  assert.match(
    project("search_health_records")({
      records: [{ provider: "Example source" }],
    })[0].detail,
    /Example source/,
  );
  const rows = project("get_upcoming_due")([
    { item: "Later", dueOn: "2030-03-01" },
    { item: "First", dueOn: "2030-02-01" },
  ]);
  assert.equal(rows[0].title, "First");
});
