"""Unit tests for check_github_forms.py. Run with: python -m unittest discover -s .github/scripts"""
import pathlib
import unittest

import check_github_forms as forms

VALID = """
body:
  - type: markdown
    attributes:
      value: Intro
  - type: input
    id: service
    attributes:
      label: Service
      placeholder: "Example: a portal"
    validations:
      required: true
"""


class CheckFormTests(unittest.TestCase):
    def test_valid_form_has_no_problems(self):
        self.assertEqual([], forms.check_form(VALID, is_issue_form=False))

    def test_unquoted_colon_and_space_is_reported_with_its_line(self):
        text = VALID.replace('"Example: a portal"', "Example: a portal")
        [problem] = forms.check_form(text, is_issue_form=False)
        self.assertIn("invalid YAML at line", problem)
        self.assertIn("must be quoted", problem)

    def test_missing_label_unknown_type_and_bad_required_are_reported(self):
        text = """
body:
  - type: input
    attributes: {}
  - type: banner
    attributes: {value: x}
  - type: textarea
    attributes: {label: Goal}
    validations: {required: "yes"}
"""
        problems = " | ".join(forms.check_form(text, is_issue_form=False))
        self.assertIn("needs a non-empty attributes.label", problems)
        self.assertIn("has type 'banner'", problems)
        self.assertIn("validations.required must be true or false", problems)

    def test_duplicate_ids_and_labels_are_reported(self):
        text = """
body:
  - type: input
    id: a
    attributes: {label: One}
  - type: input
    id: a
    attributes: {label: One}
"""
        problems = " | ".join(forms.check_form(text, is_issue_form=False))
        self.assertIn("reuses the label 'One'", problems)
        self.assertIn("reuses the id 'a'", problems)

    def test_issue_form_needs_name_and_description_but_a_discussion_form_does_not(self):
        self.assertEqual([], forms.check_form(VALID, is_issue_form=False))
        problems = forms.check_form(VALID, is_issue_form=True)
        self.assertEqual(2, len(problems))

    def test_form_with_only_markdown_is_refused(self):
        text = "body:\n  - type: markdown\n    attributes:\n      value: Hi\n"
        self.assertIn("at least one input", " ".join(forms.check_form(text, False)))

    def test_dropdown_and_checkboxes_need_options(self):
        text = """
body:
  - type: dropdown
    attributes: {label: Pick}
  - type: checkboxes
    attributes: {label: Tick, options: [{required: true}]}
"""
        problems = " | ".join(forms.check_form(text, is_issue_form=False))
        self.assertIn("(dropdown) needs a non-empty attributes.options", problems)
        self.assertIn("option without a label", problems)

    def test_the_repositorys_own_templates_pass(self):
        root = pathlib.Path(__file__).resolve().parents[2]
        self.assertEqual(
            0,
            forms.main(
                [str(root / ".github/DISCUSSION_TEMPLATE"), str(root / ".github/ISSUE_TEMPLATE")]
            ),
        )


if __name__ == "__main__":
    unittest.main()
