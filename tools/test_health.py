#!/usr/bin/env python3
"""Deterministic tests for the Chat health dashboard; no live API or credentials."""
import json
from io import BytesIO
from unittest.mock import patch
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import health


class HealthTests(unittest.TestCase):
    def test_sweep_total_is_not_stale(self):
        data = {"total": 6, "claims": [], "findings": {"stale": [], "vocab": [1]*6,
                "no_result": [], "pause_no_reason": []}}
        self.assertEqual(health.sweep_metric(data), {"stale": 0, "vocab": 6,
                         "no_result": 0, "pause_no_reason": 0, "claims": 0})
        self.assertIsNone(health.sweep_metric(data, claims_measured=False)["claims"])

    def test_missing_and_invalid_metrics_are_unmeasured(self):
        self.assertIsNone(health.sweep_metric({"total": 0}))
        self.assertIsNone(health.lint_metric({"errors": 0}))
        self.assertIsNone(health.lint_metric({"errors": "0", "warnings": 0}))
        self.assertIsNone(health.lint_metric({"errors": 0, "warnings": 0, "total": 8}))
        self.assertEqual(health.lint_metric({"errors": 2, "warnings": 6, "total": 8,
            "scope": "tracked worktree"})["total"], 8)
        self.assertIsNone(health.board_metric({"snapshot": {"freshness": "fresh", "commitSha": "sha"},
                                               "items": [], "total": 9}))
        self.assertIsNone(health.board_metric({"snapshot": {"freshness": "fresh", "commitSha": "sha",
            "lastCheckedAt": "2020-01-01T00:00:00Z"}, "items": [], "total": 0}))

    def test_ci_requires_exact_job_and_enough_samples(self):
        samples = [{"name": "build-and-test", "conclusion": "success", "durationSeconds": x}
                   for x in (100, 200, 300, 400)]
        self.assertIsNone(health.p95_metric(samples, "build"))
        self.assertIsNone(health.p95_metric(samples[:2], "build-and-test"))
        self.assertEqual(health.p95_metric(samples, "build-and-test"),
                         {"seconds": 400, "samples": 4, "job": "build-and-test"})

    def test_ci_api_failure_is_not_green_zero(self):
        with patch("health.urlopen", side_effect=OSError("offline")):
            self.assertIsNone(health.ci_jobs("Ekstrem/Chat", "ci.yml", "build-and-test"))
        seen = []
        def fake_open(req, timeout):
            seen.append(req.full_url)
            if "/jobs?" in req.full_url:
                return BytesIO(json.dumps({"jobs": [{"name": "build-and-test", "conclusion": "success",
                    "started_at": "2026-12-15T00:00:00Z", "completed_at": "2026-12-15T00:03:00Z"}]}).encode())
            return BytesIO(json.dumps({"workflow_runs": [
                {"id": 1, "head_branch": "main"}, {"id": 2, "head_branch": "other"}]}).encode())
        with patch("health.urlopen", side_effect=fake_open):
            jobs = health.ci_jobs("Ekstrem/Chat", "ci.yml", "build-and-test", branch="main")
        self.assertEqual(len(jobs), 1)
        self.assertIn("branch=main", seen[0])
        self.assertEqual(jobs[0]["durationSeconds"], 180)

    def test_first_sample_is_not_a_trend_and_scope_is_separate(self):
        row = {"ts": "2026-12-15T06:00:00Z", "scope": "a", "path_count": 6,
               "git_sha": "abc", "lint": {"errors": 6, "warnings": 0, "total": 8, "scope": "tracked worktree"}, "sweep": None,
               "board": None, "ci": None, "ci_job": "build-and-test"}
        single = health.render(row, [])
        self.assertIn("⚪ нет сопоставимой истории", single)
        self.assertIn("⚪ не измерено", single)
        self.assertNotIn("🟢 измеренный срез без ошибок", single)
        different = health.render(row, [{**row, "scope": "other", "lint": {"errors": 1}}])
        self.assertIn("точек: 1", different)
        same = health.render(row, [{**row, "lint": {"errors": 1}}])
        self.assertIn("точек: 2", same)
        self.assertIn("▁█", same)

    def test_measured_board_size_and_ci_latency_are_not_pass_verdicts(self):
        row = {"ts": "2026-12-15T06:00:00Z", "scope": "a", "path_count": 6,
               "git_sha": "abc", "lint": {"errors": 0, "warnings": 0, "total": 8, "scope": "tracked worktree"},
               "sweep": {"stale": 0, "vocab": 0, "claims": None},
               "board": {"total": 9, "diagnostics": 0, "counts": {"ToDo": 9},
                         "generation": 17, "sha": "sha", "checked_at": "timestamp"},
               "ci": {"seconds": 174, "samples": 20}, "ci_job": "build-and-test"}
        rendered = health.render(row, [])
        self.assertIn("| Теневой Board, карточек | 9 | 🟦 замер |", rendered)
        self.assertIn("| CI p95 успешных (build-and-test / main) | 174 с, n=20 | 🟦 замер |", rendered)
        self.assertIn("частичные данные", rendered)
        unavailable = health.render({**row, "ci": None}, [row])
        self.assertIn("⚪ сейчас не измерено; прошлый замер 174 с, n=20 (2026-12-15T06:00:00Z)", unavailable)
        self.assertNotIn("| 174 с, n=20 | 🟦 замер |", unavailable)

    def test_output_must_remain_inside_root(self):
        root = Path.cwd().resolve()
        for path in ("../outside.md", "/outside.md", "a/../../outside.md"):
            with self.subTest(path=path), self.assertRaises(ValueError):
                health.safe_output(root, path)

    @unittest.skipIf(sys.platform == "win32", "Windows DSH sandbox blocks Python-created temp directories; CI runs on Linux")
    def test_write_history_and_protect_handwritten_report(self):
        with tempfile.TemporaryDirectory(dir=Path.cwd(), prefix="health-test-") as temp:
            root = Path(temp)
            (root / "loop.config.json").write_text(json.dumps({"backlog": "5-tech-backlog",
                "health": {"file": "HEALTH.md", "history": "health/history.jsonl",
                           "jobs": ["build-and-test"]}}), encoding="utf-8")
            (root / "HEALTH.md").write_text("handwritten baseline", encoding="utf-8")
            lint = root / "lint.json"
            lint.write_text(json.dumps({"errors": 0, "warnings": 0, "total": 8,
                "scope": "tracked worktree"}), encoding="utf-8")
            sweep = root / "sweep.json"
            sweep.write_text(json.dumps({"claims": [], "findings": {"stale": [], "vocab": [],
                "no_result": [], "pause_no_reason": []}}), encoding="utf-8")
            cmd = [sys.executable, "-B", str(Path(health.__file__).resolve()), "--root", str(root),
                   "--no-ci", "--lint-report", str(lint), "--sweep-report", str(sweep), "--write"]
            denied = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8")
            self.assertNotEqual(denied.returncode, 0)
            self.assertEqual((root / "HEALTH.md").read_text(encoding="utf-8"), "handwritten baseline")
            self.assertFalse((root / "health/history.jsonl").exists())
            success = subprocess.run(cmd + ["--replace-manual"], capture_output=True,
                                     text=True, encoding="utf-8")
            self.assertEqual(success.returncode, 0, success.stderr)
            self.assertIn(health.MARKER, (root / "HEALTH.md").read_text(encoding="utf-8"))
            twice = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8")
            self.assertEqual(twice.returncode, 0, twice.stderr)
            records = [json.loads(x) for x in (root / "health/history.jsonl").read_text(
                encoding="utf-8").splitlines()]
            self.assertEqual(len(records), 2)
            self.assertIsNone(records[0]["ci"])
            self.assertEqual(records[0]["sweep"]["stale"], 0)


if __name__ == "__main__":
    unittest.main()
