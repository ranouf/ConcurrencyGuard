"""Verify release artifacts before creating a tag or publishing packages."""

import argparse
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile


PACKAGE_IDS = (
    "ConcurrencyGuard.Core",
    "ConcurrencyGuard.EntityFrameworkCore",
    "ConcurrencyGuard.AspNetCore",
    "ConcurrencyGuard.OpenApi",
)


def local_name(element: ET.Element) -> str:
    return element.tag.rsplit("}", 1)[-1]


def verify(artifacts: Path, version: str) -> None:
    expected_notes = (artifacts / "release-notes.md").read_text(encoding="utf-8").strip()
    for package_id in PACKAGE_IDS:
        package = artifacts / f"{package_id}.{version}.nupkg"
        symbols = artifacts / f"{package_id}.{version}.snupkg"
        if not package.is_file() or not symbols.is_file():
            raise ValueError(f"Missing package or symbols for {package_id} {version}.")
        with ZipFile(package) as archive:
            nuspec = next((name for name in archive.namelist() if name.endswith(".nuspec")), None)
            if nuspec is None:
                raise ValueError(f"No nuspec in {package.name}.")
            root = ET.fromstring(archive.read(nuspec))
            metadata = {local_name(item): item.text for item in root.iter() if local_name(item) in {"id", "version", "releaseNotes"}}
            if metadata.get("id") != package_id or metadata.get("version") != version:
                raise ValueError(f"Wrong ID or version in {package.name}.")
            if (metadata.get("releaseNotes") or "").strip() != expected_notes:
                raise ValueError(f"Wrong release notes in {package.name}.")
            for item in root.iter():
                if local_name(item) == "dependency" and item.attrib.get("id", "").startswith("ConcurrencyGuard."):
                    if item.attrib.get("version") != version:
                        raise ValueError(f"Wrong internal dependency version in {package.name}.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("version")
    parser.add_argument("--artifacts", type=Path, default=Path("artifacts"))
    args = parser.parse_args()
    verify(args.artifacts, args.version)
