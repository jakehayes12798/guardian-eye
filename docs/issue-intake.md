# GitHub Issue intake

Use this process when someone requests a change to GuardianEye. The outcome is an existing Issue or an approved set of Issues with clear scope, relationships, and roadmap placement.

1. Search open and closed repository Issues and roadmap items for the requested outcome, including alternate terms, parent and sub-issues, and related work. Read likely matches. Reuse an Issue that already covers the request; propose any needed scope correction instead of making a duplicate.
2. Check the relevant code, docs, decisions, and dependencies yourself. Ask the requester about intent and trade-offs that cannot be settled from evidence. For a broad or ambiguous request, interview in rounds: ask the independent open decisions together, recommend an answer for each, then use those answers to uncover dependent decisions. Stop when the outcome, boundaries, and checks are clear; use a longer grilling session only when the design warrants it.
3. Split a broad request into multiple Issues when the parts have distinct outcomes, prerequisites, or verification, or can be delivered independently. Keep each implementation Issue small enough to build and verify on its own. When several Issues serve one larger outcome, propose a parent Issue for the overall result and make the deliverables sub-issues. A parent/sub-issue link groups work; it does not mean one sub-issue blocks another. Use native GitHub "blocked by" links for actual prerequisites, including existing open Issues found during intake. Do not create an umbrella parent for unrelated work.
4. Draft every proposed Issue in chat before creating it. Use this shape, scaled to the size of the change:

   - **Title:** a concrete outcome.
   - **Why / current behavior:** the gap and reason to change it.
   - **Scope:** what this Issue will deliver.
   - **Criteria to move to Ready:** a short checklist of what must be true before work can start: the scope is approved, the prerequisite Issues are complete, and any decision, input or access that only the owner can supply (for example notes, test data or credentials set up) is in hand. Each item is something a reader can check as done or not done. Leave it out only when the Issue is created already Ready.
   - **Acceptance criteria:** a short, observable checklist. These are the criteria to move the Issue to Done.
   - **Dependencies:** blocking Issue numbers or proposed Issues, or "None"; distinguish blockers from merely related work.
   - **Verification:** how the result will be checked, including post-merge testing when needed.
   - **Testing checklists:** include **Automatable Testing**, **Human-Assisted Testing**, and **Multiple-Account Testing** in that order. Use the [implementation issue template](../.github/ISSUE_TEMPLATE/implementation.md) and follow the [checklist contract](testing-workflow.md#issue-checklist-contract). Use an observable pass condition for each test and the exact checked no-tests declaration for any stage with no applicable tests.
   - **Out of scope:** only when a boundary needs to be explicit.

   For multiple Issues, show the proposed parent/sub-issue structure and the build order implied by actual dependencies. Give a parent Issue the overall outcome and completion criteria; keep implementation detail in its sub-issues.

5. Propose the exact labels, milestone, and project Status for each Issue. Inspect the live repository choices first:

   - Apply existing `area:*` labels that match the work. Check the live labels rather than treating the current list as exhaustive. Use more than one for genuinely cross-cutting work. When the work introduces a distinct, reusable area that existing labels do not describe, propose a new `area:<lowercase-name>` label with a short description and explain why existing areas do not fit. Include that proposed label in the Issue metadata for requester approval; create it after approval and apply it to the relevant Issues. Avoid a new area label for a single feature that fits a broader existing area.
   - Use `idea` for speculative or uncommitted concepts, and `enhancement` only when it fits the existing label convention. Check other current labels before selecting one.
   - Choose an existing roadmap milestone when the delivery slice is clear; use the Ideas milestone for speculative work and no milestone when no existing slice fits. Do not force a milestone.
   - Set project Status to **Ready** only when every item under the Issue's criteria to move to Ready is met, so the scope is approved, prerequisites are complete, and implementation can start immediately. Otherwise use **Todo**, leave the unmet items unchecked, and name the remaining decision or blocker. An outcome-tracking parent stays in Todo while its implementation Issues remain open. The board column is this same Status field; it is not a separate assignment.

6. Wait for the requester to approve the proposed Issues, boundaries, relationships, and metadata. Incorporate corrections, then create or update the Issues. Add each to the GuardianEye roadmap, set the approved labels, milestone, and Status, create the approved parent/sub-issue and native "blocked by" links, and verify every relationship and field. Report all Issue links and the next unblocked Issue. Continue with implementation if the request included implementation; otherwise stop at the Issues.

Keep all public Issue text synthetic or redacted under the private-data rule in `AGENTS.md`.
