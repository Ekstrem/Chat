#!/usr/bin/env python3
"""Format classification regressions: never conflate legacy fields with absence."""
import unittest
import status_lint


class StatusSyntaxTests(unittest.TestCase):
    def test_canonical_board_field(self):
        text = "# BE-011\n- **Статус:** Идея\n"
        self.assertEqual(status_lint.STATUS_RE.search(text).group(1), "Идея")
        self.assertIsNone(status_lint.LEGACY_STATUS_RE.search(text))

    def test_legacy_task_field_is_present_but_not_board_canonical(self):
        for text, value in (("# BE-001\nСтатус: ToDo\n", "ToDo"),
                            ("- Статус: Done (live-гейт ожидается)", "Done (live-гейт ожидается)")):
            with self.subTest(text=text):
                self.assertIsNone(status_lint.STATUS_RE.search(text))
                self.assertEqual(status_lint.LEGACY_STATUS_RE.search(text).group(1), value)

    def test_empty_status_cannot_borrow_the_next_line(self):
        text = "- **Статус:**\n- **Приоритет:** P1\n"
        self.assertIsNone(status_lint.STATUS_RE.search(text))
        self.assertIsNone(status_lint.LEGACY_STATUS_RE.search(text))

    def test_legacy_required_fields_are_not_missing(self):
        text = "Приоритет: P2\nЗависимости: нет\n"
        self.assertEqual(status_lint.legacy_field_value(text, "Приоритет"), "P2")
        self.assertEqual(status_lint.legacy_field_value(text, "Зависимости"), "нет")
        self.assertEqual(status_lint.field_value(text, "Приоритет"), "")
        self.assertEqual(status_lint.field_value("**Приоритет:**\n**Зависимости:** нет\n", "Приоритет"), "")

    def test_new_peer_roles_keep_self_review_prohibited(self):
        for folder, role in (("plugin-developer", "PD"), ("microservice-rust", "MRD")):
            with self.subTest(role=role):
                rel = f"5-tech-backlog/{folder}/{role}-001.md"
                self.assertEqual(status_lint.self_review(rel, f"**Проверяет:** @{role}\n"),
                                 (role.lower(), role.lower()))
                self.assertIsNone(status_lint.self_review(rel, "**Проверяет:** @AR\n"))

    def test_prose_cannot_fake_field(self):
        text = "Поле Статус: ToDo упомянуто в документации.\n## Результат\n"
        self.assertIsNone(status_lint.STATUS_RE.search(text))
        self.assertIsNone(status_lint.LEGACY_STATUS_RE.search(text))


if __name__ == "__main__":
    unittest.main()
