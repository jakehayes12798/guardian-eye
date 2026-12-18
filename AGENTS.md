# Agent instructions

## Branches

Create a branch from the latest `main` before starting new work. Work directly on `main` only when the repository owner explicitly requests it. When the work has a clear related issue, include its number in the branch name (for example, `codex/123-short-description`). Use a separate worktree when the current checkout contains another agent's work.

## Private data

This repository and its Issues and PRs are public. Never commit or publish real personal information, PII, health or financial information, credentials, or secrets in code, tests, documentation, notes, logs, screenshots, attachments, PR descriptions, issues, or comments. Use synthetic examples and redact excerpts before sharing. Inspect the staged diff and all text or files about to be posted for these data.

## Change requests

For every user-requested change, follow [GitHub Issue intake](docs/issue-intake.md) to find existing coverage, split distinct deliverables, settle intent, and get approval for proposed Issues and relationships before creating them.

## Issue updates

When work on an Issue hits a roadblock, test or CI failure, external dependency, or material change in approach, add a concise comment to the Issue while the finding is current. Record the symptom, confirmed cause when known, action taken, and remaining next step; add a follow-up comment when the blocker is resolved. Keep comments useful as a future troubleshooting record, and redact personal, health, financial, credential, and secret data.

## Pull requests

When opening a pull requests, assign it to the repository owner (`jakehayes12798`), the human who answers for the change, and never to an agent or bot account. Apply the labels that fit the work: the matching `area:*` labels and one type label. When the PR relates to an Issue, start from that Issue's labels. Check live choices and do not create a new label from a PR. Whenever resolving a PR review finding, reply to the finding and comment what was done to address it.

## Code quality

**Tests.** Every change that adds or alters behavior ships with tests in `GuardianEye.Tests`, in the same PR. CI compiling is not evidence that the behavior works. Prioritize validation, idempotency, access/privacy, external-standard conformance, failure/partial-failure paths, and regression tests. Use synthetic data. Database-backed tests use `[DbFact]`; run them locally with `scripts/create-test-database.ps1 -Run`. Do not add tests for plain getters or framework behavior. If tests were not run, say so and why in the PR description.

**Shared logic.** Do not copy logic. When a second place needs what a first place already does, extract it into one shared member at the lowest level both can reach and call it from both.

**XML doc comments.** Every public type and member in C# gets an XML doc comment with `<summary>`, plus `<param>`, `<returns>` and `<exception>` where they help. Use the `<see cref="Foo">Foo</see>` form.

## Error messages

Make every error message detailed. It must say what failed, the specific cause and what to do next. Never surface a generic message. Do not include secrets or personal data.

## GuardianEye roadmap

Issues are tracked in the [GuardianEye roadmap](https://github.com/users/jakehayes12798/projects/1/views/2). Keep Project Status current through Todo, Ready, In Progress, the three staged testing statuses, and Done. The testing-stage definitions, checklist syntax, transition rules, and safe handling of legacy issues are documented in [Testing workflow](docs/testing-workflow.md).

- Each Issue lists its **Criteria to move to Ready** and **Acceptance criteria** as checklists. Check an item off when it becomes true and explain what satisfied it in a comment.
- Every implementation Issue has three explicit test sections: **Automatable Testing**, **Human-Assisted Testing**, and **Multiple-Account Testing**. Each section contains actionable, observable checks or one explicit checked no-tests declaration. A missing or malformed section is never equivalent to no tests.
- Move an issue from In Progress into Automatable Testing after implementation is ready for validation. Advance only when every applicable check in the current stage passes. Skip only stages explicitly declared to have no applicable tests. Never infer that a blank or missing section passes.
- A failed test returns the issue to In Progress with the failed check and evidence preserved. After a fix, restart the testing sequence; do not erase earlier outcomes.
- After all applicable testing stages pass, move the issue to Done and record the verification. If a stage requires a real device, owner action, or another participant, leave it in that stage until the required verification is completed.
- If an issue needs post-merge verification, keep it open when opening the implementing PR. Refer to it with `Related to #<issue>`, list the verification needed, and include a post-merge handoff. Do not use closing keywords until all required verification is complete.
- Whenever you move an issue to Done, check other open roadmap issues for work this completion unblocks. Keep every Issue's Status true to the work as it happens and comment on material status changes.

If project access prevents a status update, report the issue number and the needed status change in the handoff.

When working on GuardianEye, use the `gh` CLI - do not use HRM tools for any reason.
