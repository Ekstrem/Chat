#!/usr/bin/env python3
"""Read-only Git role-task filename/blob reconciliation for two pinned commits.

This is evidence for a human per-card integration, not a status decision or Board GO.
Usage: python -B LoopMaker/tools/board_ref_diff.py --repo . --base <40hex> --target <40hex>
"""

import argparse
import json
from pathlib import Path
import sys

from board_inventory_audit import SHA, TASK, git


def role_paths(tree):
    """Return regular task-ID Markdown blobs; flag symlinks, never follow them."""
    result, diagnostics = {}, []
    for entry in tree.split(b"\0"):
        if not entry:
            continue
        meta, rawpath = entry.split(b"\t", 1)
        mode, kind, oid = meta.decode("ascii").split()
        path = rawpath.decode("utf-8", "surrogateescape")
        if not path.lower().endswith(".md") or not TASK.match(path.rsplit("/", 1)[-1]):
            continue
        if mode not in ("100644", "100755") or kind != "blob":
            diagnostics.append("non-regular role task candidate: " + path)
            continue
        result[path] = oid
    return result, diagnostics


def compare(base, target):
    """Exact paths, not role IDs or status semantics: renames remain two review items."""
    a, b = set(base), set(target)
    changed = sorted(a & b, key=str.casefold)
    return {
        "baseCount": len(a), "targetCount": len(b),
        "baseOnly": [{"path": p, "blob": base[p]} for p in sorted(a - b)],
        "targetOnly": [{"path": p, "blob": target[p]} for p in sorted(b - a)],
        "changed": [{"path": p, "baseBlob": base[p], "targetBlob": target[p]}
                    for p in changed if base[p] != target[p]],
        "unchangedCount": sum(base[p] == target[p] for p in changed),
    }


def audit(repo, base_sha, target_sha):
    if not SHA.fullmatch(base_sha) or not SHA.fullmatch(target_sha):
        raise ValueError("both refs must be exact 40-character commit SHAs")
    if git(repo, "cat-file", "-t", base_sha).strip() != b"commit" or \
            git(repo, "cat-file", "-t", target_sha).strip() != b"commit":
        raise ValueError("both refs must resolve to commits")
    a, da = role_paths(git(repo, "ls-tree", "-r", "-z", base_sha))
    b, db = role_paths(git(repo, "ls-tree", "-r", "-z", target_sha))
    return {"schema": "board-ref-diff-v1", "baseSha": base_sha, "targetSha": target_sha,
            "scope": "role-ID Markdown basenames only; no obligation, status, nextRole or branch policy decision",
            **compare(a, b), "diagnostics": sorted(set(da + db)), "cutoverReady": False}


def main():
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=".")
    parser.add_argument("--base", required=True, help="exact pinned Git commit SHA")
    parser.add_argument("--target", required=True, help="exact pinned Git commit SHA")
    args = parser.parse_args()
    try:
        result = audit(Path(args.repo), args.base, args.target)
    except (ValueError, OSError) as exc:
        print(json.dumps({"cutoverReady": False, "error": str(exc)}, ensure_ascii=False))
        return 2
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 1 if result["diagnostics"] else 0  # differences are review inputs, not tool failure


if __name__ == "__main__":
    sys.exit(main())
