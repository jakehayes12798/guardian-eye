"""Insert a generated release section into CHANGELOG.md above the newest existing section.

Usage: prepend-release-notes.py <version> <date> <notes-file>
"""
import pathlib
import re
import sys

version, date, notes_file = sys.argv[1:4]
path = pathlib.Path("CHANGELOG.md")
text = path.read_text(encoding="utf-8").replace("\r\n", "\n")
notes = pathlib.Path(notes_file).read_text(encoding="utf-8").strip()

# GitHub's generated notes start with their own "## What's Changed" heading; demote it so it nests under the version.
notes = re.sub(r"^## ", "### ", notes, flags=re.M)

section = f"## {version} ({date})\n\n{notes}\n\n"
match = re.search(r"^## ", text, flags=re.M)
if match is None:
    text = text.rstrip("\n") + "\n\n" + section.rstrip("\n") + "\n"
else:
    text = text[: match.start()] + section + text[match.start():]
path.write_text(text, encoding="utf-8", newline="\n")
