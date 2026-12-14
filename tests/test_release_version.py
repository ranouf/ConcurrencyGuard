"""Check release numbering independently of the current repository history."""

import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from scripts.release_version import compute_version


class ReleaseVersionTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.project = Path(self.directory.name) / "Directory.Build.props"
        self.project.write_text("<Project><Version>1.0.0</Version></Project>", encoding="utf-8")

    def test_first_release_uses_project_minor_and_commit_count(self):
        with patch("scripts.release_version.git", side_effect=["", "23"]):
            self.assertEqual("1.0.23", compute_version(self.project))

    def test_next_release_increments_minor_and_uses_new_commit_count(self):
        with patch("scripts.release_version.git", side_effect=["v1.0.23\nv1.1.26", "29"]):
            self.assertEqual("1.2.29", compute_version(self.project))

    def test_manual_major_bump_starts_new_series(self):
        self.project.write_text("<Project><Version>2.0.0</Version></Project>", encoding="utf-8")
        with patch("scripts.release_version.git", side_effect=["", "30"]):
            self.assertEqual("2.0.30", compute_version(self.project))


if __name__ == "__main__":
    unittest.main()
