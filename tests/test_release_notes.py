"""Release notes follow the same first-release and later-release rules as HealthPulse."""

import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from scripts.release_notes import release_notes


class ReleaseNotesTests(unittest.TestCase):
    def test_first_release_uses_unreleased_changelog(self):
        with tempfile.TemporaryDirectory() as directory:
            changelog = Path(directory) / "CHANGELOG.md"
            changelog.write_text("# Changelog\n\n## Unreleased\n\n- Initial release\n", encoding="utf-8")
            with patch("scripts.release_notes.previous_tag", return_value=None):
                notes = release_notes("1.0.23", changelog)
        self.assertEqual("# ConcurrencyGuard 1.0.23\n\n- Initial release\n", notes)

    def test_later_release_uses_first_parent_history(self):
        with patch("scripts.release_notes.previous_tag", return_value="v1.0.23"):
            with patch("scripts.release_notes.git", return_value="Merge pull request #2\n\nImprove ETags\x00"):
                notes = release_notes("1.1.26", Path("unused"))
        self.assertIn("- Improve ETags", notes)
        self.assertIn("/compare/v1.0.23...v1.1.26", notes)

    def test_missing_initial_notes_fails(self):
        with tempfile.TemporaryDirectory() as directory:
            changelog = Path(directory) / "CHANGELOG.md"
            changelog.write_text("# Changelog\n", encoding="utf-8")
            with patch("scripts.release_notes.previous_tag", return_value=None):
                with self.assertRaisesRegex(ValueError, "no Unreleased section"):
                    release_notes("1.0.23", changelog)


if __name__ == "__main__":
    unittest.main()
