"""Exercise staged testing with synthetic checklists and GitHub responses."""

import contextlib
from dataclasses import replace
import io
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / ".github" / "scripts"))

from reconcile_staged_testing import (  # noqa: E402
    OWNER, REPOSITORY, ProjectError, Roadmap, Snapshot, reconcile,
)
from staged_testing import DONE, IN_PROGRESS, STAGES, STATUS_ORDER, next_status  # noqa: E402

AUTO, HUMAN, MULTIPLE = STAGES
ITEM_URL = f"https://github.com/{REPOSITORY}/issues/123"
PASSED = "- [x] Verify the expected output."
PENDING = "- [ ] Verify the expected output."
FAILURE = f"\n\n## Testing Failure\n- {ITEM_URL}#issuecomment-42"


def issue_body(automatable=PASSED, human=None, multiple=None, acceptance=PASSED):
    supplied = (automatable, human, multiple)
    sections = [
        f"## {stage}\n{tasks if tasks is not None else f'- [x] No {stage} required.'}"
        for stage, tasks in zip(STAGES, supplied, strict=True)
    ]
    return f"## Acceptance criteria\n{acceptance}\n\n" + "\n\n".join(sections)


class TransitionTests(unittest.TestCase):
    def test_moves_through_stages_with_pending_tests(self):
        self.assertIsNone(next_status(AUTO, issue_body(PENDING, PENDING, PENDING), ITEM_URL).target)
        self.assertEqual(HUMAN, next_status(AUTO, issue_body(PASSED, PENDING, PENDING), ITEM_URL).target)
        self.assertEqual(MULTIPLE, next_status(HUMAN, issue_body(PASSED, PASSED, PENDING), ITEM_URL).target)
        self.assertEqual(DONE, next_status(MULTIPLE, issue_body(PASSED, PASSED, PASSED), ITEM_URL).target)

    def test_skips_consecutive_empty_stages(self):
        self.assertEqual(MULTIPLE, next_status(AUTO, issue_body(None, None, PENDING), ITEM_URL).target)
        self.assertEqual(DONE, next_status(AUTO, issue_body(None), ITEM_URL).target)
        self.assertEqual(DONE, next_status(AUTO, issue_body(), ITEM_URL).target)

    def test_acceptance_is_required_for_done(self):
        for acceptance in ("", PENDING, "Criterion was met."):
            with self.subTest(acceptance=acceptance):
                self.assertIsNone(next_status(AUTO, issue_body(acceptance=acceptance), ITEM_URL).target)
        without_acceptance = issue_body().replace("## Acceptance criteria", "## Notes")
        self.assertIsNone(next_status(AUTO, without_acceptance, ITEM_URL).target)

    def test_refuses_malformed_or_ambiguous_markdown(self):
        valid = issue_body()
        cases = (
            (valid.replace(f"## {MULTIPLE}", "## Other"), MULTIPLE),
            (valid.replace(f"## {HUMAN}", f"### {HUMAN}"), HUMAN),
            (f"{valid}\n\n## {AUTO}\n{PASSED}", AUTO),
            (issue_body(human=""), HUMAN),
            (issue_body(human="- [ ]"), HUMAN),
            (issue_body(human=f"- [ ] No {HUMAN} required."), HUMAN),
            (issue_body(human=f"- [X] No {HUMAN} required."), HUMAN),
            (issue_body(human=f"- [x] No {HUMAN} required"), HUMAN),
            (issue_body(human=f"- [x] **No {HUMAN} required.**"), HUMAN),
            (issue_body(human=f"- [x] No {AUTO} required."), HUMAN),
            (issue_body(human=f"- [x] No {HUMAN} required.\n{PASSED}"), HUMAN),
            (issue_body(human=f"{PASSED}\n  {PENDING}"), HUMAN),
            (issue_body(human=f"{PASSED}\n{PENDING}"), HUMAN),
            (issue_body(human="- [x] <!-- add a verification step -->"), HUMAN),
            (issue_body(human="A description without a task."), HUMAN),
            (issue_body(human=f"```markdown\n{PASSED}\n```"), HUMAN),
            (valid.replace(f"## {MULTIPLE}", f"```markdown\n## {MULTIPLE}") + "\n```", MULTIPLE),
        )
        for body, section in cases:
            with self.subTest(section=section, body=body):
                decision = next_status(AUTO, body, ITEM_URL)
                self.assertIsNone(decision.target)
                self.assertIn(section, decision.reason)
        swapped = valid.replace(f"## {AUTO}", "## Placeholder").replace(f"## {HUMAN}", f"## {AUTO}")
        swapped = swapped.replace("## Placeholder", f"## {HUMAN}")
        self.assertIn("roadmap order", next_status(AUTO, swapped, ITEM_URL).reason)

    def test_example_headings_outside_checklists_are_ignored(self):
        example = f"```markdown\n## {AUTO}\n{PENDING}\n```\n\n"
        self.assertEqual(DONE, next_status(AUTO, example + issue_body(), ITEM_URL).target)
        self.assertEqual(DONE, next_status(AUTO, issue_body().replace("\n", "\r\n"), ITEM_URL).target)

    def test_failure_overrides_passes_and_retains_the_issue_body(self):
        body = issue_body(PASSED, PASSED) + FAILURE
        self.assertEqual(IN_PROGRESS, next_status(HUMAN, body, ITEM_URL).target)
        self.assertEqual(IN_PROGRESS, next_status(DONE, body, ITEM_URL).target)
        self.assertIsNone(next_status(IN_PROGRESS, body, ITEM_URL).target)
        self.assertEqual(HUMAN, next_status(AUTO, issue_body(PASSED, PENDING), ITEM_URL).target)

    def test_failure_marker_must_reference_the_same_issue(self):
        invalid = (FAILURE.replace("/123#", "/124#"), FAILURE.replace("#issuecomment-42", ""))
        for failure in invalid:
            with self.subTest(failure=failure):
                decision = next_status(AUTO, issue_body() + failure, ITEM_URL)
                self.assertIsNone(decision.target)
                self.assertIn("comment permalink from this issue", decision.reason)

    def test_earlier_unchecked_test_blocks_done_and_requeues(self):
        self.assertEqual(AUTO, next_status(MULTIPLE, issue_body(PENDING), ITEM_URL).target)
        self.assertEqual(HUMAN, next_status(DONE, issue_body(human=PENDING), ITEM_URL).target)
        self.assertIsNone(next_status(DONE, "An old issue already complete.", ITEM_URL).target)

    def test_template_remains_incomplete_until_populated(self):
        template = Path(__file__).resolve().parents[1] / ".github/ISSUE_TEMPLATE/implementation.md"
        body = template.read_text(encoding="utf-8")
        decision = next_status(AUTO, body, ITEM_URL)
        self.assertIsNone(decision.target)
        self.assertIn(AUTO, decision.reason)
        for stage in STAGES:
            body = body.replace(f"## {stage}\n\n- [ ]", f"## {stage}\n\n- [x] No {stage} required.")
        body = body.replace("## Acceptance criteria\n\n- [ ]", f"## Acceptance criteria\n\n{PASSED}")
        self.assertEqual(DONE, next_status(AUTO, body, ITEM_URL).target)


class ReconcileTests(unittest.TestCase):
    def setUp(self):
        self.current = Snapshot(123, AUTO, issue_body(), "maintainer", "2026-01-01T00:00:00Z")
        self.roadmap = Mock(spec=Roadmap)
        self.roadmap.trusted_editor.return_value = True
        self.roadmap.read.side_effect = lambda _: self.current
        self.roadmap.write.side_effect = lambda _, status: setattr(self, "current", replace(self.current, status=status))
        self.log = io.StringIO()

    def run_reconcile(self, *, apply=True):
        with contextlib.redirect_stdout(self.log):
            reconcile(self.roadmap, "item", apply=apply)

    def test_repeated_events_write_only_once_and_preserve_evidence(self):
        original = replace(self.current, body=issue_body(human=PENDING) + FAILURE)
        self.current = original
        self.run_reconcile()
        self.run_reconcile()
        self.roadmap.write.assert_called_once_with("item", IN_PROGRESS)
        self.assertEqual(original.body, self.current.body)

    def test_settled_completion_is_idempotent(self):
        self.run_reconcile()
        self.run_reconcile()
        self.roadmap.write.assert_called_once_with("item", DONE)

    def test_dry_run_and_untrusted_edit_cannot_write(self):
        self.run_reconcile(apply=False)
        self.assertIn("would move", self.log.getvalue())
        self.roadmap.trusted_editor.return_value = False
        self.run_reconcile()
        self.assertIn("maintainer", self.log.getvalue())
        self.roadmap.write.assert_not_called()

    def test_edit_between_reads_cannot_advance_stale_snapshot(self):
        pending = replace(self.current, body=issue_body(PENDING))
        self.roadmap.read.side_effect = [self.current, pending, pending]
        self.run_reconcile()
        self.roadmap.write.assert_not_called()

    def test_failure_during_write_is_reconciled_from_live_state(self):
        def write(_, status):
            self.current = replace(self.current, status=status, body=issue_body(PENDING) + FAILURE)

        self.roadmap.write.side_effect = write
        self.run_reconcile()
        self.assertEqual([DONE, IN_PROGRESS], [call.args[1] for call in self.roadmap.write.call_args_list])
        self.assertTrue(self.current.body.endswith(FAILURE))

    def test_last_editor_controls_which_checklist_revision_may_write(self):
        roadmap = Roadmap("project", "field", {AUTO: "automatable"})
        content = {
            "number": 123, "state": "OPEN", "body": issue_body(),
            "lastEditedAt": "2026-01-01T00:00:00Z",
            "repository": {"nameWithOwner": REPOSITORY},
            "author": {"login": OWNER}, "editor": {"login": "outside-contributor"},
        }
        item = {
            "id": "item", "isArchived": False, "project": {"id": "project"},
            "fieldValueByName": {"optionId": "automatable"}, "content": content,
        }
        with patch("reconcile_staged_testing.graphql", return_value={"node": item}):
            self.assertEqual("outside-contributor", roadmap.read("item").editor)
            content["editor"] = None
            self.assertIsNone(roadmap.read("item").editor)
            content["lastEditedAt"] = None
            self.assertEqual(OWNER, roadmap.read("item").editor)

    def test_editor_requires_repository_write_access(self):
        with patch("reconcile_staged_testing.gh_api") as permission:
            self.assertTrue(Roadmap.trusted_editor(OWNER))
            self.assertFalse(Roadmap.trusted_editor(None))
            permission.assert_not_called()
            for role, trusted in (("write", True), ("admin", True), ("read", False), ("none", False)):
                with self.subTest(role=role):
                    permission.return_value = {"permission": role}
                    self.assertEqual(trusted, Roadmap.trusted_editor("participant"))
            permission.return_value = None
            self.assertFalse(Roadmap.trusted_editor("participant"))

    def test_project_options_are_required_and_item_query_is_scoped(self):
        ids = {name: f"status-{index}" for index, name in enumerate(STATUS_ORDER)}
        project = {
            "id": "project", "title": "GuardianEye roadmap", "viewerCanUpdate": True,
            "field": {"id": "field", "options": [{"name": name, "id": id_} for name, id_ in ids.items()]},
        }

        def item(id_, number, option, *, repo=REPOSITORY, archived=False, state="OPEN"):
            return {
                "id": id_, "isArchived": archived, "fieldValueByName": {"optionId": option},
                "content": {"number": number, "state": state, "repository": {"nameWithOwner": repo}},
            }

        def page(items, cursor=None):
            connection = {"nodes": items, "pageInfo": {"hasNextPage": bool(cursor), "endCursor": cursor}}
            return {"user": {"projectV2": {**project, "items": connection}}}

        first = page([
            item("other-repo", 123, ids[AUTO], repo="another/project"),
            item("closed", 124, ids[AUTO], state="CLOSED"),
            item("archived", 125, ids[AUTO], archived=True),
            item("in-progress", 126, ids[IN_PROGRESS]),
            item("legacy", 127, "legacy-testing"),
        ], "page-2")
        second = page([item("correct", 123, ids[AUTO]), item("different-issue", 128, ids[HUMAN])])
        with patch("reconcile_staged_testing.graphql", side_effect=[first, second]) as api:
            roadmap, items = Roadmap.load(123, apply=True)
            self.assertEqual("field", roadmap.field_id)
            self.assertEqual({"correct": 123}, items)
            self.assertEqual("page-2", api.call_args.kwargs["cursor"])
        project["field"]["options"].pop()
        with patch("reconcile_staged_testing.graphql", return_value=page([])):
            with self.assertRaisesRegex(ProjectError, "Status field"):
                Roadmap.load()


if __name__ == "__main__":
    unittest.main()
