# Staged testing workflow

## Purpose

The Testing backlog must distinguish work an AI agent can complete independently from work that needs the owner or another participant. Project Status is the queue: the current stage tells the team what kind of resource is needed next.

## Status order

`Todo` → `Ready` → `In Progress` → `Automatable Testing` → `Human-Assisted Testing` → `Multiple-Account Testing` → `Done`

- **Automatable Testing:** an AI agent can run the test and judge its observable pass condition without human intervention.
- **Human-Assisted Testing:** the owner must use a real device, run a local script, perform a manual action, or apply human judgment.
- **Multiple-Account Testing:** verification requires another person, account, device, or participant. This stage is not merely a test that happens to use two test identities if an AI can create and control both independently.

## Issue checklist contract

Every implementation Issue has these three sections in this exact order:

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

Each test should describe what to do and what constitutes passing. A checked test is passed; an unchecked test is pending. A failure must be recorded with evidence/context and must not be represented as a pass.

A section is empty only when it contains the exact checked no-tests declaration and no test items. A blank, missing, malformed, or mixed section is invalid/incomplete and must never be skipped. Do not assume a test suite is empty because the issue author forgot to populate it.

## Transition rules

1. When implementation is ready for validation, move the Issue from In Progress to Automatable Testing.
2. Advance only when every applicable check in the current stage is checked as passed.
3. If the next stage is explicitly empty, skip it. Continue through consecutive empty stages until the first stage with pending tests.
4. If all three stages are explicitly empty, the issue can proceed directly to Done after its other acceptance criteria are satisfied.
5. If any test fails, return the Issue to In Progress and preserve the failed check, evidence, and relevant prior results. After the fix, restart at Automatable Testing.
6. Missing or malformed checklist sections block progression. They are not equivalent to empty suites.
7. Transitions must be idempotent: repeated delivery of the same event must not duplicate evidence or move an Issue backward/forward incorrectly.
8. Done means all applicable checks across all stages passed and the Issue's other acceptance criteria are satisfied.

## Evidence and history

Keep the checklist item text stable as the requirement. Record test outcomes in Issue comments or another durable, linked test report. Include the test/build context, pass/fail result, and relevant sanitized evidence. Do not overwrite a failed outcome when a fix is attempted; record the new attempt separately.

## Legacy Issue migration

Do not bulk-convert existing Testing Issues by treating blank sections as no-tests. Add the three sections only after reviewing each Issue's verification requirements. Keep an Issue in its appropriate stage until its remaining checks are classified and verified. If the requirements cannot be inferred safely, leave the Issue in Todo or the current Testing stage and ask the owner.

## Project automation deployment

Project V2 status fields and option IDs are project-specific. Before enabling automatic status updates, configure and verify the three new Status options in the GuardianEye roadmap and provide the automation with a token that has the required Project write permission. The automation must fail closed when the project, Status field, option, issue item, or checklist cannot be resolved. Do not silently fall back to editing issue labels or closing issues.

The automation implementation must cover parsing, explicit empty declarations, missing/malformed sections, progression, consecutive empty-stage skipping, failure reset, duplicate events, and preservation of evidence. Project option creation and initial migration require an authorized project administrator. Until that is configured, apply the status rules manually and do not claim automatic progression is active.
