"""Release notes must match the package version before a release is tagged."""

import tempfile
import unittest
from pathlib import Path

from scripts.release_notes import release_notes


class ReleaseNotesTests(unittest.TestCase):
    def test_extracts_only_requested_release(self):
        with tempfile.TemporaryDirectory() as directory:
            changelog = Path(directory) / "CHANGELOG.md"
            changelog.write_text(
                "# Changelog\n\n## 0.2.0\n\n- New feature\n\n## 0.1.0-preview.1\n\n- Initial preview\n",
                encoding="utf-8",
            )
            notes = release_notes("0.2.0", changelog)
        self.assertEqual("# ConcurrencyGuard 0.2.0\n\n- New feature\n", notes)

    def test_missing_release_fails(self):
        with tempfile.TemporaryDirectory() as directory:
            changelog = Path(directory) / "CHANGELOG.md"
            changelog.write_text("# Changelog\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "no section"):
                release_notes("0.1.0-preview.1", changelog)


if __name__ == "__main__":
    unittest.main()
