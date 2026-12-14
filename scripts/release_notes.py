"""Write release-specific notes for NuGet and GitHub Releases."""

import argparse
import re
import subprocess
from pathlib import Path


def git(*args: str) -> str:
    return subprocess.check_output(["git", *args], text=True).strip()


def previous_tag(current: str) -> str | None:
    candidates = []
    for tag in git("tag", "--merged", "HEAD", "--list", "v*.*.*").splitlines():
        match = re.fullmatch(r"v(\d+)\.(\d+)\.(\d+)", tag)
        if match and tag != current:
            candidates.append((tuple(map(int, match.groups())), tag))
    return max(candidates)[1] if candidates else None


def merge_title(message: str) -> str:
    lines = [line.strip() for line in message.splitlines() if line.strip()]
    if not lines:
        return "Update"
    if lines[0].startswith("Merge pull request #") and len(lines) > 1:
        return lines[1]
    return lines[0]


def release_notes(version: str, changelog: Path) -> str:
    tag = f"v{version}"
    prior = previous_tag(tag)
    if prior:
        messages = git("log", "--first-parent", "--format=%B%x00", f"{prior}..HEAD")
        titles = [merge_title(message) for message in messages.split("\x00") if message.strip()]
        details = "\n".join(f"- {title}" for title in reversed(titles)) or "- Maintenance release"
        compare = f"\n\n[Compare changes](https://github.com/ranouf/ConcurrencyGuard/compare/{prior}...{tag})"
    else:
        text = changelog.read_text(encoding="utf-8")
        parts = text.split("## Unreleased", 1)
        if len(parts) != 2:
            raise ValueError("CHANGELOG.md has no Unreleased section.")
        details = parts[1].split("\n## ", 1)[0].strip()
        if not details:
            raise ValueError("CHANGELOG.md has no initial release notes.")
        compare = ""
    return f"# ConcurrencyGuard {version}\n\n{details}{compare}\n"


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("version")
    parser.add_argument("--changelog", type=Path, default=Path("CHANGELOG.md"))
    parser.add_argument("--output", type=Path, default=Path("artifacts/release-notes.md"))
    args = parser.parse_args()
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(release_notes(args.version, args.changelog), encoding="utf-8")
