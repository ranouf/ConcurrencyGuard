"""Compute the next release version from the protected main branch history."""

import argparse
import re
import subprocess
from pathlib import Path


def git(*args: str) -> str:
    return subprocess.check_output(["git", *args], text=True).strip()


def compute_version(project: Path) -> str:
    text = project.read_text(encoding="utf-8")
    match = re.search(r"<Version>(\d+)\.(\d+)\.(\d+)</Version>", text)
    if match is None:
        raise ValueError("The project must contain a numeric major.minor.patch Version.")

    major, initial_minor, _ = map(int, match.groups())
    tags = git("tag", "--list", f"v{major}.*.*").splitlines()
    matching = []
    for tag in tags:
        tag_match = re.fullmatch(rf"v{major}\.(\d+)\.(\d+)", tag)
        if tag_match:
            matching.append((int(tag_match.group(1)), int(tag_match.group(2))))

    minor = max((item[0] for item in matching), default=initial_minor - 1) + 1
    patch = int(git("rev-list", "--count", "HEAD"))
    return f"{major}.{minor}.{patch}"


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("project", type=Path)
    args = parser.parse_args()
    print(compute_version(args.project))
