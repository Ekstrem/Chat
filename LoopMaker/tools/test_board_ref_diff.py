#!/usr/bin/env python3
"""Offline tests: no network or Kubernetes; committed Git pins checked separately."""

import unittest
from unittest.mock import patch

import board_ref_diff as diff


class RefDiffTests(unittest.TestCase):
    def test_exact_paths_and_content_changes_not_status_guesses(self):
        a = {"5-tech-backlog/back-end/BE-001.md": "a" * 40,
             "5-tech-backlog/dev-ops/DO-162.md": "b" * 40,
             "9-tests/TE-001-report.md": "c" * 40}
        b = {"5-tech-backlog/back-end/BE-001.md": "d" * 40,
             "9-tests/TE-001-report.md": "c" * 40,
             "5-tech-backlog/dev-ops/DO-163.md": "e" * 40}
        result = diff.compare(a, b)
        self.assertEqual((result["baseCount"], result["targetCount"], result["unchangedCount"]), (3, 3, 1))
        self.assertEqual([x["path"] for x in result["baseOnly"]], ["5-tech-backlog/dev-ops/DO-162.md"])
        self.assertEqual([x["path"] for x in result["targetOnly"]], ["5-tech-backlog/dev-ops/DO-163.md"])
        self.assertEqual(result["changed"][0]["path"], "5-tech-backlog/back-end/BE-001.md")

    def test_global_role_filename_scope_excludes_adr_and_notes(self):
        tree = (b"100644 blob " + b"1" * 40 + b"\t5-tech-backlog/back-end/BE-006-utf8.md\0"
                b"100644 blob " + b"2" * 40 + b"\tLoopMaker/ADR-001-implementation-tasks.md\0"
                b"100644 blob " + b"3" * 40 + b"\tother/BE-not-numbered.md\0")
        paths, diagnostics = diff.role_paths(tree)
        self.assertEqual(list(paths), ["5-tech-backlog/back-end/BE-006-utf8.md"])
        self.assertFalse(diagnostics)

    def test_symlink_candidate_is_diagnostic_not_followed(self):
        tree = b"120000 blob " + b"a" * 40 + b"\tother/BE-777.md\0"
        paths, diagnostics = diff.role_paths(tree)
        self.assertEqual(paths, {})
        self.assertEqual(diagnostics, ["non-regular role task candidate: other/BE-777.md"])

    def test_unpinned_refs_rejected_before_git(self):
        with patch.object(diff, "git") as run:
            with self.assertRaisesRegex(ValueError, "exact 40-character"):
                diff.audit(".", "origin/main", "b" * 40)
            run.assert_not_called()

    def test_report_never_claims_cutover_ready(self):
        sha1, sha2 = "a" * 40, "b" * 40
        payload = [b"commit\n", b"commit\n", b"100644 blob " + b"c" * 40 + b"\tBE-001.md\0",
                   b"100644 blob " + b"c" * 40 + b"\tBE-001.md\0"]
        with patch.object(diff, "git", side_effect=payload):
            report = diff.audit(".", sha1, sha2)
        self.assertEqual((report["baseCount"], report["targetCount"], report["unchangedCount"]), (1, 1, 1))
        self.assertFalse(report["cutoverReady"])


if __name__ == "__main__":
    unittest.main()
