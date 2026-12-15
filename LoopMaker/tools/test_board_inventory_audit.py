"""Offline negative fixtures; no repository or filesystem mutations."""

import importlib.util
from pathlib import Path
import unittest
from unittest.mock import patch

SPEC = importlib.util.spec_from_file_location("board_inventory_audit", Path(__file__).with_name("board_inventory_audit.py"))
audit_module = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(audit_module)


class InventoryAuditTest(unittest.TestCase):
    sha = "a" * 40

    def setUp(self):
        self.files = {"tasks/BE-001-first.md": ("100644", "**Статус:** ToDo\n"),
                      "tasks/BE-002-second.md": ("100644", "**Статус:** ToDo\n")}
        self.one = self.card("tasks/BE-001-first.md", "BE-001")
        self.two = self.card("tasks/BE-002-second.md", "BE-002")
        self.patcher = patch.object(audit_module, "git", side_effect=self.fake_git)
        self.patcher.start()
        self.addCleanup(self.patcher.stop)

    def fake_git(self, repo, *args):
        if args[:2] == ("rev-parse", "--verify"):
            return (self.sha + "\n").encode()
        if args[:2] == ("ls-tree", "-r"):
            return b"".join((mode + " blob " + "b" * 40 + "\t" + name + "\0").encode()
                            for name, (mode, _) in self.files.items())
        if args[0] == "show":
            return self.files[args[1].split(":", 1)[1]][1].encode()
        raise AssertionError("unexpected git invocation: " + repr(args))

    @staticmethod
    def card(path, cid):
        return {"sourcePath": path, "cardId": cid, "status": "ToDo", "nextRole": None, "diagnostic": None}

    def export(self, cards=None):
        cards = cards if cards is not None else [self.one, self.two]
        snapshot = {"commitSha": self.sha, "generation": 3}
        return {"snapshot": snapshot, "cardPaths": [c["sourcePath"] for c in cards],
                "cards": cards, "pages": [{"snapshot": dict(snapshot), "items": list(cards),
                                            "total": len(cards), "cursor": None, "nextCursor": None}]}

    def check(self, data, roots=None):
        return audit_module.audit(Path("unused"), "HEAD", roots if roots is not None else ["tasks"], data)

    def test_healthy_scoped_not_all_obligations(self):
        result = self.check(self.export())
        self.assertTrue(result["healthy"], result)
        self.assertFalse(result["cutoverReady"])
        self.assertIn("not all obligations", result["scope"])
        self.assertFalse(self.check(self.export(), [])["healthy"])

    def test_adr_number_is_not_a_role_task(self):
        self.files["tasks/ADR-001-implementation-tasks.md"] = ("100644", "**Статус:** ToDo\n")
        result = self.check(self.export())
        self.assertTrue(result["healthy"], result)
        self.assertNotIn("tasks/ADR-001-implementation-tasks.md", result["candidatePaths"])
        self.assertEqual(result["globalRoleIdPathCount"], 2)

    def test_plugin_and_rust_developer_task_ids_are_in_inventory(self):
        self.files["tasks/PD-001-plugin.md"] = ("100644", "**Статус:** ToDo\n")
        self.files["tasks/MRD-001-rust.md"] = ("100644", "**Статус:** ToDo\n")
        result = self.check(self.export())
        self.assertFalse(result["healthy"])
        self.assertEqual(result["globalRoleIdPathCount"], 4)
        self.assertEqual(result["missing"], ["tasks/MRD-001-rust.md", "tasks/PD-001-plugin.md"])

    def test_role_task_outside_explicit_roots_is_diagnostic(self):
        self.files["other/TE-001-test.md"] = ("100644", "**Статус:** ToDo\n")
        result = self.check(self.export())
        self.assertFalse(result["healthy"])
        self.assertEqual(result["globalRoleIdPathCount"], 3)
        self.assertEqual(result["outsideRoots"], ["other/TE-001-test.md"])

    def test_omission_is_not_healthy(self):
        result = self.check(self.export([self.one]))
        self.assertFalse(result["healthy"])
        self.assertEqual(result["missing"], ["tasks/BE-002-second.md"])

    def test_extra_and_duplicate_are_not_healthy(self):
        extra = self.card("tasks/BE-099-unlisted.md", "BE-099")
        result = self.check(self.export([self.one, self.one, extra]))
        self.assertFalse(result["healthy"])
        self.assertEqual(result["duplicates"]["cards.cardId"], ["BE-001"])
        self.assertEqual(result["extras"], [extra["sourcePath"]])

    def test_legacy_status_and_syntax_are_diagnostic(self):
        bad = self.export()
        bad["cards"][0] = dict(self.one, status="Done")
        bad["pages"][0]["items"][0] = bad["cards"][0]
        self.assertTrue(any("invalid/legacy status" in d for d in self.check(bad)["diagnostics"]))
        self.files["tasks/BE-001-first.md"] = ("100644", "Статус: ToDo\n")
        self.assertTrue(any("legacy status syntax" in d for d in self.check(self.export())["diagnostics"]))

    def test_source_status_must_be_canonical_and_match_projection(self):
        self.files["tasks/BE-001-first.md"] = ("100644", "**Статус:** Done\n")
        result = self.check(self.export())
        self.assertFalse(result["healthy"])
        self.assertTrue(any("invalid/legacy source status" in d for d in result["diagnostics"]))
        self.files["tasks/BE-001-first.md"] = ("100644", "**Статус:** В работе\n")
        result = self.check(self.export())
        self.assertTrue(any("status disagrees with pinned Git source" in d for d in result["diagnostics"]))
        self.files["tasks/BE-001-first.md"] = ("100644", "> **Статус:** ToDo · Приоритет P1\n")
        self.assertTrue(any("legacy status syntax" in d for d in self.check(self.export())["diagnostics"]))

    def test_ref_drift(self):
        bad = self.export()
        bad["snapshot"]["commitSha"] = "0" * 40
        self.assertTrue(any("differs from pinned ref" in d for d in self.check(bad)["diagnostics"]))

    def test_cursor_generation_and_cross_page_drift(self):
        bad = self.export()
        bad["pages"] = [
            {"snapshot": dict(bad["snapshot"]), "items": [self.one], "total": 2,
             "nextCursor": "opaque", "cursorGeneration": 2},
            {"snapshot": dict(bad["snapshot"], generation=4), "items": [self.two],
             "total": 2, "nextCursor": None},
        ]
        result = self.check(bad)
        self.assertFalse(result["healthy"])
        self.assertTrue(any("cursor generation" in d for d in result["diagnostics"]))
        self.assertTrue(any("snapshot generation" in d for d in result["diagnostics"]))

    def test_cursor_chain_must_be_explicit_and_continuous(self):
        data = self.export()
        snapshot = dict(data["snapshot"])
        data["pages"] = [
            {"snapshot": snapshot, "items": [self.one], "total": 2,
             "cursor": None, "nextCursor": "opaque"},
            {"snapshot": snapshot, "items": [self.two], "total": 2,
             "cursor": "opaque", "nextCursor": None},
        ]
        self.assertTrue(self.check(data)["healthy"])
        data["pages"][1]["cursor"] = "unrelated"
        self.assertTrue(any("does not match previous" in d for d in self.check(data)["diagnostics"]))
        data["pages"][1]["cursor"] = "opaque"
        data["pages"][0]["cursor"] = "unexpected"
        self.assertTrue(any("initial cursor" in d for d in self.check(data)["diagnostics"]))
        data["pages"][0].pop("cursor")
        self.assertTrue(any("cursor was not recorded" in d for d in self.check(data)["diagnostics"]))

    def test_symlink_candidate_rejected(self):
        self.files["tasks/BE-003-link.md"] = ("120000", "BE-001-first.md")
        result = self.check(self.export())
        self.assertFalse(result["healthy"])
        self.assertTrue(any("symlink/submodule rejected" in d for d in result["diagnostics"]))

    def test_incomplete_pagination_is_not_healthy(self):
        bad = self.export()
        bad["pages"][0]["items"] = [self.one]
        bad["pages"][0]["nextCursor"] = "opaque"
        self.assertFalse(self.check(bad)["healthy"])


if __name__ == "__main__":
    unittest.main()
