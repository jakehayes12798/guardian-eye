# GitHub Issue intake

Use this process when someone requests a change to GuardianEye. The outcome is an existing Issue or an approved set of Issues with clear scope, relationships, and roadmap placement.

1. Search open and closed repository Issues and roadmap items for the requested outcome, including alternate terms, parent and sub-issues, and related work. Read likely matches. Reuse an Issue that already covers the request; propose any needed scope correction instead of making a duplicate.
2. Check the relevant code, docs, decisions, and dependencies yourself. Ask the requester about intent and trade-offs that cannot be settled from evidence. For a broad or ambiguous request, interview in rounds and recommend an answer for each independent decision.
3. Split a broad request into multiple Issues when the parts have distinct outcomes, prerequisites, or verification. Keep implementation Issues small enough to build and verify independently. Use parent/sub-issue relationships for a coherent larger outcome and native blocked-by links only for actual prerequisites.
4. Draft every proposed Issue in chat before creating it. Use this shape, scaled to the change:
   - **Title:** a concrete outcome.
   - **Why / current behavior:** the gap and reason to change it.
   - **Scope:** what this Issue will deliver.
   - **Criteria to move to Ready:** observable prerequisites, including owner-only input or access. Omit only when created already Ready.
   - **Acceptance criteria:** observable criteria to move to Done.
   - **Dependencies:** blocking Issue numbers or "None".
   - **Verification:** how the result will be checked, including post-merge testing.
   - **Out of scope:** only when a boundary needs to be explicit.
   - **Testing suites:** all three sections below, with concrete checks or an explicit no-tests declaration:
     - **Automatable Testing:** tests an AI agent can run and evaluate without human intervention.
     - **Human-Assisted Testing:** tests requiring the owner to use a device, run a local script, or make a manual judgment.
     - **Multiple-Account Testing:** tests requiring another person, account, device, or participant.
5. Propose exact labels, milestone, and Project Status. Inspect live choices first. Use matching existing `area:*` labels, `idea` for speculative concepts, and `enhancement` when appropriate. Use an existing milestone when the delivery slice is clear, Ideas for speculative work, and no milestone only when no existing slice fits. Set Status to Ready only when all Ready criteria are met; otherwise Todo.
6. Wait for requester approval. Then create/update Issues, add them to the GuardianEye roadmap, set labels/milestone/Status, establish approved relationships, and verify the fields. Continue with implementation if requested.

## Testing checklist contract

Every implementation Issue must contain these exact headings, in this order:

```markdown
## Automatable Testing
- [ ] <observable test and pass condition>
<!-- OR, when no tests apply: -->
- [x] No Automatable Testing required.

## Human-Assisted Testing
- [ ] <observable test and pass condition>
<!-- OR, when no tests apply: -->
- [x] No Human-Assisted Testing required.

## Multiple-Account Testing
- [ ] <observable test and pass condition>
<!-- OR, when no tests apply: -->
- [x] No Multiple-Account Testing required.
```

Do not combine a no-tests declaration with actual tests in the same section. A section with neither actionable checks nor the exact checked no-tests declaration is incomplete, not empty. A checked test means the check passed; an unchecked test remains pending. Record failures and evidence in the Issue before returning it to In Progress. Preserve prior results when a fix requires a new testing cycle.

See [Testing workflow](testing-workflow.md) for stage order, transitions, and migration rules.

Keep all public Issue text synthetic or redacted under the private-data rule in `AGENTS.md`.
