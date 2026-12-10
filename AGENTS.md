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

When opening a pull request, assign it to the repository owner (`jakehayes12798`), the human who answers for the change, and never to an agent or bot account. Apply the labels that fit the work: the matching `area:*` labels (for example `area:health` for a Health Lens change) and one type label such as `bug`, `enhancement` or `documentation` when it applies. When the PR relates to an Issue, start from that Issue's labels. Check the live choices with `gh label list` instead of relying on a remembered list, and do not create a new label from a PR; propose it through the Issue intake process. Set both when you create the PR (`gh pr create --assignee jakehayes12798 --label area:health --label bug`), or add them afterward with `gh pr edit`.

## Error messages

Make every error message detailed. It must say what failed, the specific cause (the exception message, setting, file, identifier or bad value involved), and what to do next. Never surface a generic message such as "an error occurred" or "something went wrong". Do not include secrets or personal data. When the text shown to a caller has to stay limited for safety, log the full detail where the operator can read it and point to it in the message.

## GuardianEye roadmap

Issues are tracked in the [GuardianEye roadmap](https://github.com/users/jakehayes12798/projects/1/views/2). Keep the project Status current as work moves through Todo, Ready, In Progress, Testing, and Done.

- Move a Todo issue to Ready when its prerequisites are complete and its next action is clear enough to pick up now. Move it to In Progress when implementation starts.
- If an issue needs post-merge verification, keep it open when opening the implementing PR. Refer to it in the PR description with `Related to #<issue>`, list the verification needed, and include a post-merge handoff to move the issue to Testing. GitHub's `Fixes`, `Closes`, and `Resolves` keywords, and a closing link in the PR Development sidebar, close the issue on merge. `Moves #<issue> into Testing` is only text; it does not change the project Status.
- After that PR merges, move the issue to Testing. Move it to Done only after the intended behavior is confirmed, and record the verification on the issue. If no post-merge verification is needed, the normal closing link may be used.
- Whenever you move an issue to Done, check the other open roadmap issues for work that this completion unblocks. Move each newly actionable issue to Ready only after confirming all of its prerequisites are complete and its next action is clear. Leave uncertain cases in Todo and report what still blocks them.

If project access prevents a status update, report the issue number and the needed status change in the handoff.
