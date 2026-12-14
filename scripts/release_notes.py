"""Extract the selected version's changelog section for package and GitHub release notes."""

import argparse
import re
from pathlib import Path


def release_notes(version: str, changelog: Path) -> str:
    text = changelog.read_text(encoding="utf-8")
    heading = re.search(rf"^## {re.escape(version)}[ \t]*$", text, re.MULTILINE)
    if heading is None:
        raise ValueError(f"CHANGELOG.md has no section for {version}.")

    next_heading = re.search(r"^## ", text[heading.end() :], re.MULTILINE)
    end = heading.end() + next_heading.start() if next_heading else len(text)
    details = text[heading.end() : end].strip()
    if not details:
        raise ValueError(f"CHANGELOG.md has no notes for {version}.")
    return f"# ConcurrencyGuard {version}\n\n{details}\n"


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("version")
    parser.add_argument("--changelog", type=Path, default=Path("CHANGELOG.md"))
    parser.add_argument("--output", type=Path, default=Path("artifacts/release-notes.md"))
    args = parser.parse_args()
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(release_notes(args.version, args.changelog), encoding="utf-8")
