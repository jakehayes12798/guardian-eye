# GitHub Issue intake

Use this process when someone requests a change to GuardianEye. The outcome is one actionable GitHub Issue or a link to an existing Issue, with the requester's intent and the roadmap placement clear.

1. Search open and closed repository Issues and roadmap items for the requested outcome, including alternate terms and related work. Read likely matches and their linked work. If an Issue already covers the request, use it; propose any needed scope correction to the requester instead of making a duplicate.
2. Check the relevant code, docs, decisions, and dependencies yourself. Ask the requester about intent and trade-offs that cannot be settled from evidence. For a broad or ambiguous request, interview in rounds: ask the independent open decisions together, recommend an answer for each, then use those answers to uncover dependent decisions. Stop when the outcome, boundaries, and checks are clear; use a longer grilling session only when the design warrants it.
3. Draft the Issue in chat before creating it. Use this shape, scaled to the size of the change:

   - **Title:** a concrete outcome.
   - **Why / current behavior:** the gap and reason to change it.
   - **Scope:** what this Issue will deliver.
   - **Acceptance criteria:** a short, observable checklist.
   - **Dependencies:** blocking Issue numbers or "None"; distinguish blockers from merely related work.
   - **Verification:** how the result will be checked, including post-merge testing when needed.
   - **Out of scope:** only when a boundary needs to be explicit.

4. Propose the exact labels, milestone, and project Status alongside the draft. Inspect the live repository choices first:

   - Apply the existing `area:*` labels that match the work: `area:pets`, `area:health`, `area:finance`, `area:bills`, `area:platform`, `area:ops`, `area:security`, or `area:docs`. Use more than one for genuinely cross-cutting work. If none fits, explain the gap instead of inventing a label.
   - Use `idea` for speculative or uncommitted concepts, and `enhancement` only when it fits the existing label convention. Check other current labels before selecting one.
   - Choose an existing roadmap milestone when the delivery slice is clear; use the Ideas milestone for speculative work and no milestone when no existing slice fits. Do not force a milestone.
   - Set project Status to **Ready** only when the scope is approved, prerequisites are complete, and implementation can start immediately. Otherwise use **Todo** and name the remaining decision or blocker. The board column is this same Status field; it is not a separate assignment.

5. Wait for the requester to approve the proposed Issue and metadata. Incorporate corrections, then create or update the Issue, add it to the GuardianEye roadmap, set the approved labels, milestone, and Status, and verify the result. Report the Issue link. Continue with implementation if the request included implementation; otherwise stop at the Issue.

Keep all public Issue text synthetic or redacted under the private-data rule in `AGENTS.md`.
