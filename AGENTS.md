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

When opening a pull request, assign it to the repository owner (`jakehayes12798`), the human who answers for the change, and never to an agent or bot account. Apply the labels that fit the work: the matching `area:*` labels (for example `area:health` for a Health Lens change) and one type label such as `bug`, `enhancement` or `documentation` when it applies. When the PR relates to an Issue, start from that Issue's labels. Check the live choices with `gh label list` instead of relying on a remembered list, and do not create a new label from a PR; propose it through the Issue intake process. Set both when you create the PR (`gh pr create --assignee jakehayes12798 --label area:health --label bug`), or add them afterward with `gh pr edit`. Whenever resolving a PR review finding, regardless of source (human or machine/AI), always reply to the PR review finding and comment what was done to address it.

## Code quality

**Tests.** Every change that adds or alters behavior ships with tests in `GuardianEye.Tests`, in the same PR. CI compiling is not evidence that the behavior works. Tests that matter most, and that a change should not skip:
- Input validation at a trust boundary (tool arguments, imported files, portal or API data): each rejection path, and that the error message names the cause and the next step.
- Idempotency and duplicates: running the same import or write twice adds nothing, and a record the household already entered by hand (different casing, units or blank fields) is not duplicated.
- Access and privacy rules: a caller sees and changes only what they may, and nothing in a message, log or test fixture leaks personal data.
- Mapping to an external standard: output is checked against the standard itself (for example, FHIR R4 validation), not only against what the code happens to emit.
- Failure and partial-failure paths: what is kept, what is rolled back, and what is reported.
- A bug fix starts with a test that fails for the bug.

Use synthetic data. Database-backed tests use `[DbFact]`; run them locally with `scripts/create-test-database.ps1 -Run`. Do not add tests for plain getters or framework behavior. If tests were not run, say so and why in the PR description.

**Shared logic.** Do not copy logic. When a second place needs what a first place already does (path safety, hashing, deduplication, audit, mapping), extract it into one shared member at the lowest level both can reach and call it from both. Do this in the same PR that would otherwise duplicate it.

**XML doc comments.** Every public type and member in C# gets an XML doc comment with `<summary>`, plus `<param>`, `<returns>` and `<exception>` where they help. Use the `<see cref="Foo">Foo</see>` form, not the self-closing `<see cref="Foo"/>`.

## Error messages

Make every error message detailed. It must say what failed, the specific cause (the exception message, setting, file, identifier or bad value involved), and what to do next. Never surface a generic message such as "an error occurred" or "something went wrong". Do not include secrets or personal data. When the text shown to a caller has to stay limited for safety, log the full detail where the operator can read it and point to it in the message.

## GuardianEye roadmap

Issues are tracked in the [GuardianEye roadmap](https://github.com/users/jakehayes12798/projects/1/views/2). Keep the project Status current as work moves through Todo, Ready, In Progress, Automatable Testing, Human-Assisted Testing, Multiple-Account Testing, and Done. See the [staged testing workflow](docs/testing-workflow.md) for checklist syntax and legacy migration.

- Each Issue lists its **Criteria to move to Ready** and its **Acceptance criteria** (the criteria to move to Done), as checklists. Check an item off when it becomes true and say what satisfied it in a comment. Move a Todo issue to Ready when every Ready criterion is met and its next action is clear enough to pick up now; for an older Issue without that section, use its prerequisites and scope. Move it to In Progress when implementation starts.
- Every implementation Issue includes the three testing checklists. Give each stage observable tests or the exact checked no-tests declaration. Record sanitized evidence in issue comments, including failed attempts.
- If an issue needs post-merge verification, keep it open when opening the implementing PR. Refer to it with `Related to #<issue>`, list the verification needed, and include a post-merge handoff to move the issue to Automatable Testing. GitHub's `Fixes`, `Closes`, and `Resolves` keywords, and a closing link in the PR Development sidebar, close the issue on merge.
- When implementation is ready for validation, move the issue to Automatable Testing. Move it to Done only when every applicable test and acceptance criterion is satisfied. If a test fails, preserve its evidence, reset the affected checks, and return the issue to In Progress. Restart at Automatable Testing after the fix. If all applicable verification has already passed before merge, the normal closing link may be used.
- Whenever you move an issue to Done, check the other open roadmap issues for work that this completion unblocks. Move each newly actionable issue to Ready only after confirming all of its prerequisites are complete and its next action is clear. Leave uncertain cases in Todo and report what still blocks them.
- Keep every Issue's Status true to the work as it happens, not only at the moments listed above. When your work changes an Issue's real status (you finish its last prerequisite, deliver some or all of it, find it was already delivered, or hit a new blocker), update the Status and add a comment on the Issue saying what changed and why, so anyone reading it can tell why it moved. Do not wait to be asked.
- Treat a newly unblocked Issue the same way, whatever unblocked it and not only a move to Done. As soon as you notice an Issue is actionable, confirm its prerequisites are complete and its next action is clear, move it to Ready, comment why, and update any text on the Issue that still names the cleared blocker. If you cannot confirm it, leave it where it is and report what you could not confirm.

If project access prevents a status update, report the issue number and the needed status change in the handoff.

When working on GuardianEye, use the `gh` CLI - do not use HRM tools for any reason.
