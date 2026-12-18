"""Interpret the staged testing checklist and choose the next roadmap Status."""

import re
from dataclasses import dataclass

from markdown_it import MarkdownIt

IN_PROGRESS = "In Progress"
STAGES = ("Automatable Testing", "Human-Assisted Testing", "Multiple-Account Testing")
DONE = "Done"
STATUS_ORDER = (IN_PROGRESS, *STAGES, DONE)
ACCEPTANCE = "Acceptance criteria"
FAILURE = "Testing Failure"
HEADINGS = (*STAGES, ACCEPTANCE, FAILURE)
TASK = re.compile(r"- \[([ xX])\] (\S.*)")
NO_TESTS = re.compile(
    r"^no (?:automatable testing|human-assisted testing|multiple-account testing|(?:applicable )?tests?\b)",
    re.IGNORECASE,
)
MARKDOWN = MarkdownIt("commonmark")


@dataclass(frozen=True)
class Decision:
    target: str | None = None
    reason: str = ""


@dataclass(frozen=True)
class Section:
    exact_heading: bool
    start: int
    lines: list[str]


def read_sections(body):
    """Return matching top-level headings and their raw content."""
    lines = re.split(r"\r\n?|\n", body)
    tokens = MARKDOWN.parse(body)
    sections = {heading: [] for heading in HEADINGS}
    current = None
    for index, token in enumerate(tokens):
        if token.type != "heading_open" or token.level != 0:
            continue
        start, end = token.map
        if current and token.tag in {"h1", "h2"}:
            name, heading_check, first = current
            sections[name].append(Section(heading_check, first, lines[first:start]))
            current = None
        inline = tokens[index + 1]
        label = "".join(t.content for t in inline.children if t.type in {"text", "code_inline"})
        name = next((name for name in HEADINGS if name.casefold() == label.strip().casefold()), None)
        if name:
            if current:
                previous, heading_check, first = current
                sections[previous].append(Section(heading_check, first, lines[first:start]))
            current = (name, token.tag == "h2" and lines[start].rstrip() == f"## {name}", end)
    if current:
        name, heading_check, first = current
        sections[name].append(Section(heading_check, first, lines[first:]))
    return sections


def section(sections, name):
    entries = sections[name]
    if len(entries) != 1 or not entries[0].exact_heading:
        raise ValueError(f"Use one exact `## {name}` heading.")
    return entries[0]


def section_lines(sections, name):
    return [line.rstrip() for line in section(sections, name).lines if line.strip()]


def checklist_passed(sections, name, *, allow_empty=False):
    lines = section_lines(sections, name)
    if allow_empty and lines == [f"- [x] No {name} required."]:
        return True
    if not lines:
        raise ValueError(f"Fill in the {name} checklist.")
    results = []
    descriptions = set()
    for line in lines:
        task = TASK.fullmatch(line)
        if not task:
            raise ValueError(f"Use a flat checklist with one test or criterion per line in {name}.")
        checked, description = task.groups()
        inline = MARKDOWN.parseInline(description)[0].children
        visible = "".join(t.content for t in inline if t.type in {"text", "code_inline"})
        normalized = " ".join(visible.casefold().split())
        if NO_TESTS.match(normalized):
            raise ValueError(f"Use the exact checked no-tests declaration alone in {name}.")
        if not normalized or normalized in descriptions:
            raise ValueError(f"Write a visible, distinct description for each item in {name}.")
        descriptions.add(normalized)
        results.append(checked.lower() == "x")
    return all(results)


def next_status(status, body, issue_url):
    """Fail closed on malformed testing inputs and preserve the manual entry gate."""
    if status not in (*STAGES, DONE):
        return Decision()

    sections = read_sections(body)
    if sections[FAILURE]:
        try:
            lines = section_lines(sections, FAILURE)
            comment = re.escape(issue_url) + r"#issuecomment-[1-9][0-9]*"
            if len(lines) != 1 or not re.fullmatch(f"- {comment}", lines[0]):
                raise ValueError()
        except ValueError:
            message = "Use one comment permalink from this issue under `## Testing Failure`."
            return Decision(IN_PROGRESS if status == DONE else None, message)
        return Decision(IN_PROGRESS, "Follow the evidence linked under `## Testing Failure`.")

    if status == DONE and not any(sections[name] for name in STAGES):
        return Decision()
    try:
        positions = [section(sections, name).start for name in STAGES]
        if positions != sorted(positions):
            raise ValueError("Put the three testing headings in roadmap order.")
        passed = [checklist_passed(sections, name, allow_empty=True) for name in STAGES]
    except ValueError as error:
        return Decision(IN_PROGRESS if status == DONE else None, str(error))

    if not all(passed):
        pending = STAGES[passed.index(False)]
        return Decision(pending if status != pending else None, f"Finish the {pending} checklist.")
    try:
        if checklist_passed(sections, ACCEPTANCE):
            return Decision(DONE if status != DONE else None, "All tests and acceptance criteria passed.")
        reason = "Complete the remaining acceptance criteria before moving to Done."
    except ValueError as error:
        reason = str(error)
    return Decision(IN_PROGRESS if status == DONE else None, reason)
