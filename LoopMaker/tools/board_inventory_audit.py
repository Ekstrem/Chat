#!/usr/bin/env python3
"""Offline, read-only candidate inventory versus a non-secret Board JSON export.

Usage: python -B LoopMaker/tools/board_inventory_audit.py --repo . --ref <pinned SHA> \
    --root 5-tech-backlog --root 9-tests --export-git-blob <export commit>:<path>
Alternatively supply --export <local non-secret JSON>.

Roots are mandatory, explicit repository-relative directories. Candidates are regular
Markdown files anywhere beneath a root whose basename starts with a task ID (e.g.
BE-001.md or BE-001-description.md); they are NOT all obligations. Export shape:
{"snapshot":{"commitSha":"<40 hex>","generation":1},
 "cardPaths":["path/BE-001.md"],
 "cards":[{"sourcePath":"path/BE-001.md","cardId":"BE-001",
           "status":"ToDo","nextRole":null,"diagnostic":null}],
 "pages":[{"snapshot":{"commitSha":"<40 hex>","generation":1},
           "items":[<card objects>],"total":1,"cursor":null,"nextCursor":null}]}
Pages must cover the unfiltered cards exactly once in order; an empty pages array is
not evidence of completeness. Every page records its request cursor; it must equal
the preceding page's opaque nextCursor (the first cursor and final nextCursor are null).
An opaque cursor is never decoded. An optional cursorGeneration is checked, and every
page's snapshot must match the export's generation and SHA. No token, URL or network input.
"""

import argparse
from collections import Counter
import json
from pathlib import Path
import re
import subprocess
import sys

# Only Chat role task IDs, not ADR-001 or another numbered design document.
ROLE = r"(?:PO|AR|BE|MRD|PD|FE|DO|TE|TL|DR|LM|EX)"
TASK = re.compile(r"(" + ROLE + r"-[0-9]{3,})(?:-|\.|$)")
ID = re.compile(ROLE + r"-[0-9]{3,}\Z")
SHA = re.compile(r"[0-9a-f]{40}\Z")
STATUSES = {"Идея", "На проработке", "ToDo", "В работе", "В паузе", "На проверке", "Закрыта", "Отклонена"}
CANONICAL = re.compile(r"^[ \t]*(?:-[ \t]*)?\*\*Статус:\*\*[ \t]*([^\r\n]+)", re.M)
STATUS_FIELD = re.compile(r"^[ \t]*>?[ \t]*(?:-[ \t]*)?(?:\*\*)?Статус:[ \t]*(?:\*\*)?[ \t]*([^\r\n]*)", re.M)


def git(repo, *args):
    p = subprocess.run(["git", "-C", str(repo), *args], stdout=subprocess.PIPE,
                       stderr=subprocess.PIPE, check=False)
    if p.returncode:
        raise ValueError("git operation failed: " + " ".join(args[:2]) + ": " +
                         p.stderr.decode("utf-8", "replace").strip())
    return p.stdout


def safe_path(path):
    return (isinstance(path, str) and bool(path) and "\\" not in path and
            not path.startswith("/") and not path.endswith("/") and
            all(part not in ("", ".", "..") for part in path.split("/")) and
            not re.match(r"^[A-Za-z]:", path))


def duplicates(values):
    return sorted(key for key, count in Counter(values).items() if count > 1)


def audit(repo, ref, roots, export):
    """Return JSON-ready report. Diagnostics or uncertainty always set healthy false."""
    report = {"healthy": False, "cutoverReady": False,
              "scope": "task-ID filename candidates in supplied roots only; not all obligations",
              "cutoverDecision": "not evaluated: approved obligation scope, externalSync, role access and dev smoke not measured",
              "refSha": None, "candidatePaths": [], "globalRoleIdPathCount": None,
              "outsideRoots": [], "missing": [], "extras": [],
              "duplicates": {}, "diagnostics": []}
    errors = report["diagnostics"]
    if not roots or any(not safe_path(root) for root in roots):
        errors.append("explicit safe repository-relative --root directories are required")
        return report
    if duplicates(roots):
        errors.append("duplicate roots: " + repr(duplicates(roots)))
    try:
        sha = git(repo, "rev-parse", "--verify", ref + "^{commit}").decode("ascii").strip()
        report["refSha"] = sha
        # Tree-wide NUL records preserve odd filenames; no checkout, cwd status or glob expansion.
        tree = git(repo, "ls-tree", "-r", "-z", sha)
        candidates = []
        source_status = {}
        modes = {}
        for entry in tree.split(b"\0"):
            if not entry:
                continue
            header, raw_path = entry.split(b"\t", 1)
            mode, kind, oid = header.split(b" ", 2)
            path = raw_path.decode("utf-8", "surrogateescape")
            modes[path] = mode
            if not any(path.startswith(root + "/") for root in roots):
                continue
            if not path.lower().endswith(".md") or not TASK.match(path.rsplit("/", 1)[-1]):
                continue
            if mode != b"100644" and mode != b"100755" or kind != b"blob":
                errors.append("candidate is not a regular file (symlink/submodule rejected): " + path)
                continue
            candidates.append(path)
            text = git(repo, "show", sha + ":" + path).decode("utf-8")
            status_fields = list(STATUS_FIELD.finditer(text))
            canonical = list(CANONICAL.finditer(text))
            if len(status_fields) != 1 or len(canonical) != 1:
                errors.append("missing/duplicate/legacy status syntax in candidate: " + path)
            if canonical:
                value = canonical[0].group(1).strip()
                source_status[path] = value
                if value not in STATUSES:
                    errors.append("invalid/legacy source status in candidate: " + path + ": " + repr(value))
        global_role_paths = sorted(path for path in modes if path.lower().endswith(".md")
                                   and TASK.match(path.rsplit("/", 1)[-1]))
        outside = [path for path in global_role_paths
                   if not any(path.startswith(root + "/") for root in roots)]
        report["globalRoleIdPathCount"] = len(global_role_paths)
        report["outsideRoots"] = outside
        if outside:
            errors.append("role-ID filename candidates exist outside the explicit roots")
        for root in roots:
            if not any(path.startswith(root + "/") for path in modes):
                errors.append("root absent from pinned tree: " + root)
        report["candidatePaths"] = sorted(candidates)
    except (ValueError, UnicodeError) as exc:
        errors.append(str(exc))
        return report
    if not isinstance(export, dict):
        errors.append("export must be an object")
        return report
    snapshot = export.get("snapshot")
    if not isinstance(snapshot, dict) or not isinstance(snapshot.get("commitSha"), str) or not SHA.fullmatch(snapshot["commitSha"]):
        errors.append("snapshot.commitSha must be a full lowercase commit SHA")
    elif snapshot["commitSha"] != sha:
        errors.append("snapshot.commitSha differs from pinned ref SHA")
    generation = snapshot.get("generation") if isinstance(snapshot, dict) else None
    if isinstance(generation, bool) or not isinstance(generation, (int, str)) or generation == "":
        errors.append("snapshot.generation is required")
    paths, cards, pages = (export.get(key) for key in ("cardPaths", "cards", "pages"))
    if not isinstance(paths, list) or not all(safe_path(p) for p in paths):
        errors.append("cardPaths must be a list of safe relative paths")
        paths = []
    if not isinstance(cards, list):
        errors.append("cards must be a list")
        cards = []
    if not isinstance(pages, list) or not pages:
        errors.append("pages must be a nonempty list of complete unfiltered pages")
        pages = []
    report["missing"] = sorted(set(candidates) - set(paths))
    report["extras"] = sorted(set(paths) - set(candidates))
    if report["missing"] or report["extras"]:
        errors.append("candidate/cardPaths mismatch (scope is not an obligations verdict)")
    card_paths, ids = [], []
    def check_card(card, label):
        if not isinstance(card, dict) or not all(k in card for k in ("sourcePath", "cardId", "status", "nextRole", "diagnostic")):
            errors.append(label + " lacks required card fields")
            return None
        path, cid, status = (card[k] for k in ("sourcePath", "cardId", "status"))
        if not safe_path(path):
            errors.append(label + " has invalid sourcePath")
        if not isinstance(cid, str) or not ID.fullmatch(cid):
            errors.append(label + " has legacy/invalid cardId")
        elif isinstance(path, str) and TASK.match(path.rsplit("/", 1)[-1]) and TASK.match(path.rsplit("/", 1)[-1]).group(1) != cid:
            errors.append(label + " cardId differs from filename")
        if not isinstance(status, str) or status not in STATUSES:
            errors.append(label + " has invalid/legacy status: " + repr(status))
        if card["nextRole"] is not None and (not isinstance(card["nextRole"], str) or not re.fullmatch(r"@[A-Za-z][A-Za-z0-9]*", card["nextRole"])):
            errors.append(label + " has invalid nextRole")
        if card["diagnostic"] is not None and not isinstance(card["diagnostic"], str):
            errors.append(label + " has invalid diagnostic")
        if card["diagnostic"]:
            errors.append(label + " contains Board diagnostic")
        if isinstance(path, str) and path in source_status and status != source_status[path]:
            errors.append(label + " status disagrees with pinned Git source: " + path)
        return (path if isinstance(path, str) else None,
                cid if isinstance(cid, str) else None)
    for i, card in enumerate(cards):
        result = check_card(card, "cards[%d]" % i)
        if result:
            if result[0] is not None:
                card_paths.append(result[0])
            if result[1] is not None:
                ids.append(result[1])
    report["duplicates"] = {"cardPaths": duplicates(paths), "cards.sourcePath": duplicates(card_paths),
                            "cards.cardId": duplicates(ids)}
    if any(report["duplicates"].values()):
        errors.append("duplicate path/card ID in export")
    if set(paths) != set(card_paths):
        errors.append("cardPaths and cards.sourcePath disagree")
    for path in set(paths) | set(card_paths):
        if path in modes and modes[path] not in (b"100644", b"100755"):
            errors.append("export path is symlink/submodule: " + path)
    flattened = []
    for i, page in enumerate(pages):
        label = "pages[%d]" % i
        if not isinstance(page, dict):
            errors.append(label + " must be an object"); continue
        ps = page.get("snapshot")
        if not isinstance(ps, dict) or ps.get("generation") != generation or ps.get("commitSha") != sha:
            errors.append(label + " snapshot generation/SHA differs from pinned export")
        # A nonempty nextCursor is not evidence that the next page was actually
        # requested with it. Require the complete, explicit cursor chain.
        if "cursor" not in page:
            errors.append(label + " cursor was not recorded")
        elif i == 0 and page["cursor"] is not None:
            errors.append(label + " initial cursor must be null")
        elif i > 0 and page["cursor"] != pages[i - 1].get("nextCursor"):
            errors.append(label + " cursor does not match previous nextCursor")
        if "cursorGeneration" in page and page["cursorGeneration"] != generation:
            errors.append(label + " cursor generation differs from snapshot")
        items = page.get("items")
        if not isinstance(items, list):
            errors.append(label + ".items must be a list"); continue
        for j, card in enumerate(items):
            if check_card(card, label + ".items[%d]" % j):
                flattened.append(card)
        if page.get("total") != len(cards):
            errors.append(label + ".total differs from cards length")
        cursor = page.get("nextCursor")
        if i < len(pages) - 1 and (not isinstance(cursor, str) or not cursor):
            errors.append(label + " has no cursor before next page")
        if i == len(pages) - 1 and cursor is not None:
            errors.append(label + " has unfinished pagination")
    if flattened != cards:
        errors.append("pages do not reproduce cards exactly once and in order")
    report["healthy"] = not errors
    return report


def main(argv=None):
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", required=True, type=Path)
    parser.add_argument("--ref", required=True)
    parser.add_argument("--root", action="append", required=True)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--export", type=Path, help="local non-secret JSON only")
    source.add_argument("--export-git-blob", help="immutable 40-hex commit:path of non-secret export")
    args = parser.parse_args(argv)
    try:
        if args.export_git_blob:
            commit, sep, path = args.export_git_blob.partition(":")
            if not sep or not SHA.fullmatch(commit) or not safe_path(path):
                raise ValueError("--export-git-blob needs a full SHA and safe repository-relative path")
            data = json.loads(git(args.repo, "cat-file", "blob", args.export_git_blob))
        else:
            with args.export.open(encoding="utf-8") as document:
                data = json.load(document)
        result = audit(args.repo, args.ref, args.root, data)
    except (OSError, ValueError) as exc:
        result = {"healthy": False, "cutoverReady": False, "diagnostics": [str(exc)]}
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["healthy"] else 1


if __name__ == "__main__":
    sys.exit(main())
