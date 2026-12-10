"""Check GitHub form templates so a broken one fails a pull request instead of silently falling back to a plain editor.

GitHub shows its plain title/body editor, with no error, when a discussion or issue form cannot be parsed or breaks its
schema. This script checks the files under .github/DISCUSSION_TEMPLATE and .github/ISSUE_TEMPLATE (except config.yml).

Usage: check_github_forms.py [directory ...]   (defaults to the two template directories)
Exit status is 1 when any template has a problem; every problem is printed as "file: message".
"""
import pathlib
import re
import sys

import yaml

ELEMENT_TYPES = {"markdown", "textarea", "input", "dropdown", "checkboxes"}
ID_PATTERN = re.compile(r"^[A-Za-z0-9_-]+$")
DEFAULT_DIRECTORIES = [".github/DISCUSSION_TEMPLATE", ".github/ISSUE_TEMPLATE"]


def check_form(text: str, is_issue_form: bool) -> list[str]:
    """Return the problems found in one form template's text; an empty list means it is valid."""
    try:
        form = yaml.safe_load(text)
    except yaml.YAMLError as error:
        mark = getattr(error, "problem_mark", None)
        where = f"line {mark.line + 1}, column {mark.column + 1}: " if mark else ""
        problem = getattr(error, "problem", None) or str(error)
        return [
            f"invalid YAML at {where}{problem}. A value that contains a colon followed by a space must be quoted."
        ]
    if not isinstance(form, dict):
        return ["the file must be a YAML mapping with a 'body' list."]

    problems: list[str] = []
    if is_issue_form:
        for key in ("name", "description"):
            if not isinstance(form.get(key), str) or not form[key].strip():
                problems.append(f"an issue form needs a non-empty '{key}'.")
    body = form.get("body")
    if not isinstance(body, list) or not body:
        return problems + ["'body' must be a non-empty list of form elements."]

    ids: set[str] = set()
    labels: set[str] = set()
    inputs = 0
    for index, element in enumerate(body, start=1):
        where = f"body element {index}"
        if not isinstance(element, dict):
            problems.append(f"{where} must be a mapping with a 'type'.")
            continue
        kind = element.get("type")
        if kind not in ELEMENT_TYPES:
            problems.append(
                f"{where} has type {kind!r}; it must be one of {', '.join(sorted(ELEMENT_TYPES))}."
            )
            continue
        attributes = element.get("attributes")
        if not isinstance(attributes, dict):
            problems.append(f"{where} ({kind}) needs an 'attributes' mapping.")
            continue
        if kind == "markdown":
            if not isinstance(attributes.get("value"), str) or not attributes["value"].strip():
                problems.append(f"{where} (markdown) needs a non-empty attributes.value.")
            continue

        inputs += 1
        label = attributes.get("label")
        if not isinstance(label, str) or not label.strip():
            problems.append(f"{where} ({kind}) needs a non-empty attributes.label.")
        elif label in labels:
            problems.append(f"{where} ({kind}) reuses the label {label!r}; labels must be unique.")
        else:
            labels.add(label)
        element_id = element.get("id")
        if element_id is not None:
            if not isinstance(element_id, str) or not ID_PATTERN.match(element_id):
                problems.append(
                    f"{where} ({kind}) has id {element_id!r}; ids may use only letters, numbers, '-' and '_'."
                )
            elif element_id in ids:
                problems.append(f"{where} ({kind}) reuses the id {element_id!r}; ids must be unique.")
            else:
                ids.add(element_id)
        options = attributes.get("options")
        if kind == "dropdown" and (not isinstance(options, list) or not options):
            problems.append(f"{where} (dropdown) needs a non-empty attributes.options list.")
        if kind == "checkboxes":
            if not isinstance(options, list) or not options:
                problems.append(f"{where} (checkboxes) needs a non-empty attributes.options list.")
            else:
                for option in options:
                    if not isinstance(option, dict) or not str(option.get("label", "")).strip():
                        problems.append(f"{where} (checkboxes) has an option without a label.")
        validations = element.get("validations")
        if validations is not None:
            required = validations.get("required") if isinstance(validations, dict) else None
            if not isinstance(required, bool):
                problems.append(f"{where} ({kind}) validations.required must be true or false.")
    if inputs == 0:
        problems.append("the form needs at least one input, textarea, dropdown or checkboxes element.")
    return problems


def main(directories: list[str]) -> int:
    """Check every template in the directories and print the problems; returns the process exit status."""
    failures = 0
    checked = 0
    for directory in directories:
        folder = pathlib.Path(directory)
        if not folder.is_dir():
            continue
        is_issue_form = folder.name.upper() == "ISSUE_TEMPLATE"
        for path in sorted([*folder.glob("*.yml"), *folder.glob("*.yaml")]):
            if path.name in ("config.yml", "config.yaml"):
                continue
            checked += 1
            for problem in check_form(path.read_text(encoding="utf-8"), is_issue_form):
                failures += 1
                print(f"{path.as_posix()}: {problem}")
    print(f"Checked {checked} form template(s); {failures} problem(s).")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:] or DEFAULT_DIRECTORIES))
