# Staged testing workflow

## Status order

`Todo` → `Ready` → `In Progress` → `Automatable Testing` → `Human-Assisted Testing` → `Multiple-Account Testing` → `Done`

- **Automatable Testing** covers checks an agent can run and evaluate independently, including checks with synthetic identities it can control.
- **Human-Assisted Testing** covers checks that need the owner, a real device, a manually run script, or human judgment.
- **Multiple-Account Testing** covers checks that need another person, account, device, or participant outside the agent's control.

## Issue checklist contract

Start from the [implementation issue template](../.github/ISSUE_TEMPLATE/implementation.md). Use the following three level-two headings in this order. Put one top-level task per line with an observable pass condition.

```markdown
## Automatable Testing
- [ ] Run the transition suite and confirm that all tests pass.

## Human-Assisted Testing
- [x] No Human-Assisted Testing required.

## Multiple-Account Testing
- [x] No Multiple-Account Testing required.
```

Use exactly `- [x] No Automatable Testing required.`, `- [x] No Human-Assisted Testing required.`, or `- [x] No Multiple-Account Testing required.` as the only item in a stage with no applicable tests. Missing, blank, duplicated, malformed, and mixed sections block advancement. Keep notes and evidence in issue comments or under a separate level-two heading. Use the same flat task format under `## Acceptance criteria`.

Check a task after its stated condition passes. A repository maintainer with write access must save the checklist before it can drive a Status change. Testers can report results in comments for a maintainer to verify and record.

## Transition rules

1. Move the issue from In Progress to Automatable Testing when implementation is ready for verification.
2. The reconciler finds the earliest stage with an unchecked task. It passes over a stage when every task is checked or that stage explicitly has no tests.
3. After all three stages pass, it sets Done once the acceptance criteria are checked. When an acceptance criterion is still open, the issue waits in its current testing stage.
4. If a test fails, record the failed check, the build or test context, and sanitized evidence in an issue comment. Uncheck the failed test and affected checks in the issue body. In the same edit, add `## Testing Failure` with one bullet containing the comment permalink, in the form `- https://github.com/OWNER/REPO/issues/NUMBER#issuecomment-ID`. The reconciler returns the issue to In Progress.
5. After the fix, remove the active Testing Failure section, keep the previous evidence comment, and move the issue to Automatable Testing. Rerun the affected checks and add fresh evidence.

The reconciler processes open, active GuardianEye issues in the three testing stages. It also checks open staged issues in Done so a later failure or an unchecked test can return the issue to the appropriate queue. It changes only the Project Status field. Issue edits trigger reconciliation and the scheduled scan picks up board moves and missed events. Runs are serialized, re-read live state before writing, and recheck for issue edits during the write. GitHub exposes the issue read and Status update as separate operations, so an edit in that interval can briefly appear out of sync.

Keep the checklist item text stable as the requirement. Record each attempt in an issue comment or a durable linked test report with its test/build context, outcome, and sanitized evidence. A retest gets its own record.

## Legacy Issue migration

Keep the legacy Testing option while issues there still need review. For each open issue, review its scope and linked evidence, add all three testing sections, and check only results backed by evidence for the current implementation. Move it to Automatable Testing, then let reconciliation find the first remaining stage. Leave unclear cases in their existing status and record what needs clarification. Retire the legacy option after reviewing its remaining items, board views, and built-in rules that refer to it.

## Project automation deployment

1. Confirm the three options appear in order after In Progress and before Done. Keep the legacy Testing option while migrating. The workflow resolves option IDs from the GuardianEye roadmap at runtime.
2. Review the roadmap's built-in workflows. Disable or retarget Status writers, such as **Item closed**, **Pull request linked to issue**, and **Pull request merged**, if they can bypass staged verification. Review **Auto-close issue** as well and disable it if staged issues must remain open after Done. Continue using links without closing keywords for issues that need post-merge verification.
3. Save a dedicated classic personal access token with the `project` scope as the `GUARDIANEYE_PROJECT_TOKEN` Actions secret. Use a credential whose account can update the roadmap and inspect maintainer access on this repository. Use the GitHub Actions secret interface or `gh secret set GUARDIANEYE_PROJECT_TOKEN --repo jakehayes12798/guardian-eye`, which prompts for the value.
4. After merging, dispatch **Reconcile staged testing** with **Apply transitions** unchecked against a pilot issue. Check the workflow log and the board status. Set the Actions repository variable `GUARDIANEYE_STAGED_TESTING_ENABLED` to `true` after the dry run and built-in rule review.
5. Exercise a staged issue with controlled results. Check an applicable task, verify consecutive explicit empty stages are skipped, log a failed attempt and verify the reset, then verify a repeated run leaves settled states and evidence intact. Confirm Done only after the acceptance checklist passes.

For an authenticated local dry run, install `.github/scripts/requirements-staged-testing.txt` and run `python .github/scripts/reconcile_staged_testing.py --issue NUMBER`. Omit `--issue` to inspect the whole roadmap. Keep the enable variable unset while verifying rollout prerequisites and use the same rules for manual transitions.
