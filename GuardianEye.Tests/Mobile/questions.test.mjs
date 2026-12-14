import { test } from "node:test";
import assert from "node:assert/strict";
import { questions } from "../../mobile/src/questions.ts";
test("Ask never dispatches arbitrary or unavailable tools and stays within the selected Lens", () => {
  const gateway = {
    has: (tool) =>
      tool === "list_finance_accounts" || tool === "revoke_health_share",
  };
  assert.deepEqual(questions(gateway, "Health"), []);
  assert.deepEqual(questions(gateway, undefined, "revoke_health_share"), []);
  const [item] = questions(gateway, "Finance", "balances");
  assert.equal(item.args.person, "me");
  assert.equal(item.tool, "list_finance_accounts");
  assert.deepEqual(questions({ has: () => false }), []);
});
