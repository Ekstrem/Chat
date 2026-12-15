#!/usr/bin/env python3
"""Offline fixtures for rollout_gate.py (no cluster access)."""
import copy
import importlib.util
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("rollout_gate", os.path.join(HERE, "rollout_gate.py"))
rg = importlib.util.module_from_spec(spec)
spec.loader.exec_module(rg)

PATHS = [
    "5-tech-backlog/arch/AR-001.md",
    "5-tech-backlog/dev-ops/DO-161.md",
    "5-tech-backlog/dev-ops/DO-162.md",
    "5-tech-backlog/back-end/BE-011.md",
    "5-tech-backlog/dev-ops/DO-164.md",
    "5-tech-backlog/dev-ops/DO-165.md",
    "5-tech-backlog/dev-ops/DO-166.md",
    "5-tech-backlog/dev-ops/DO-167.md",
    "9-tests/TE-001-g5-bridge-cold-start.md",
]
BOARD_IMAGE = "localhost/board.api:arm64-dcc45f7"
BOARD_ID = "sha256:board-image-id"
SYNC_IMAGE = "localhost/board.api:arm64-447d59e"
SYNC_ID = "sha256:sidecar-image-id"

EXPECTED = {
    "board_image": BOARD_IMAGE,
    "board_image_id": BOARD_ID,
    "repo_sync_image": SYNC_IMAGE,
    "repo_sync_image_id": SYNC_ID,
    "rules_epoch": "1",
    "branch": "pilot/board-chat-shadow-candidate",
    "card_paths": PATHS,
    "external_sync_enabled": "true",
    "source_mode": "fetch-status-v1",
}


def board_env():
    env = [
        {"name": "Board__Projects__Chat__Branch", "value": "pilot/board-chat-shadow-candidate"},
        {"name": "Board__Projects__Chat__RulesEpoch", "value": "1"},
        {"name": "Board__Projects__Chat__ExternalSyncEnabled", "value": "true"},
        {"name": "Board__Projects__Chat__ExternalSyncSourceMode", "value": "fetch-status-v1"},
    ]
    for i, p in enumerate(PATHS):
        env.append({"name": f"Board__Projects__Chat__CardPaths__{i}", "value": p})
    return env


def make(rev="7", dep_uid="dep-uid-1", gen=10, rs_uid="rs-uid-1", pod_uid="pod-uid-1", pod_hash="hash1"):
    board_tpl = {"name": "board", "image": BOARD_IMAGE, "env": board_env()}
    sync_tpl = {"name": "repo-sync", "image": SYNC_IMAGE, "env": []}
    dep = {
        "metadata": {"uid": dep_uid, "generation": gen,
                     "annotations": {"deployment.kubernetes.io/revision": rev}},
        "spec": {"replicas": 1, "template": {"spec": {"containers": [board_tpl, sync_tpl]}}},
        "status": {"observedGeneration": gen, "updatedReplicas": 1, "readyReplicas": 1,
                   "availableReplicas": 1, "unavailableReplicas": 0},
    }
    rs = {
        "metadata": {"name": f"rs-{pod_hash}", "uid": rs_uid,
                     "annotations": {"deployment.kubernetes.io/revision": rev}},
        "spec": {"replicas": 1, "template": {"metadata": {"labels": {"pod-template-hash": pod_hash}},
                                            "spec": {"containers": [board_tpl, sync_tpl]}}},
        "status": {"readyReplicas": 1},
    }
    pod = {
        "metadata": {"name": f"pod-{pod_hash}", "uid": pod_uid, "labels": {"pod-template-hash": pod_hash}},
        "status": {"phase": "Running", "containerStatuses": [
            {"name": "board", "ready": True, "restartCount": 0, "image": BOARD_IMAGE, "imageID": BOARD_ID},
            {"name": "repo-sync", "ready": True, "restartCount": 0, "image": SYNC_IMAGE, "imageID": SYNC_ID},
        ]},
    }
    endpoints = {"subsets": [{"addresses": [{"ip": "10.42.0.10", "targetRef": {"kind": "Pod", "name": f"pod-{pod_hash}", "uid": pod_uid}}]}]}
    return {"deployment": dep, "replicas": [rs], "pods": [pod], "endpoints": endpoints}


def check(description, state, expected, want_ok):
    summary, ok = rg.validate_state(state, expected)
    if ok != want_ok:
        raise AssertionError(f"{description}: expected ok={want_ok}, got ok={ok}; reasons={summary['reasons']}")
    print(f"PASS fixture {description}: ok={ok} reasons={len(summary['reasons'])}")


def main():
    base = make()
    check("positive_different_correct_images", base, EXPECTED, True)

    s = copy.deepcopy(base)
    s["replicas"][0]["spec"]["template"]["spec"]["containers"][0]["env"][5]["value"] = "5-tech-backlog/dev-ops/DO-999.md"
    check("same_count_path_substitution", s, EXPECTED, False)

    s = copy.deepcopy(base)
    s["replicas"][0]["spec"]["template"]["spec"]["containers"][0]["env"].append(
        {"name": "Board__Projects__Chat__CardPaths__9", "value": "extra/path.md"})
    check("extra_card_path_index", s, EXPECTED, False)

    e = copy.deepcopy(EXPECTED)
    e["card_paths"][1] = e["card_paths"][0]
    check("duplicate_expected_paths", base, e, False)

    s = copy.deepcopy(base)
    s["replicas"][0]["spec"]["template"]["spec"]["containers"][1]["image"] = BOARD_IMAGE
    s["pods"][0]["status"]["containerStatuses"][1]["image"] = BOARD_IMAGE
    s["pods"][0]["status"]["containerStatuses"][1]["imageID"] = BOARD_ID
    check("sidecar_wrong_distinct_image", s, EXPECTED, False)

    first = make()
    second = make(rev="8", dep_uid="dep-uid-2", gen=11, rs_uid="rs-uid-2", pod_uid="pod-uid-2", pod_hash="hash2")
    s1, ok1 = rg.validate_state(first, EXPECTED)
    s2, ok2 = rg.validate_state(second, EXPECTED)
    assert ok1 and ok2, (s1["reasons"], s2["reasons"])
    assert s1["fingerprint"] != s2["fingerprint"], "fingerprints must differ after revision swap"
    print("PASS fixture revision_swap_between_samples: both individually valid, fingerprints differ -> no stable interval accepted")

    print("ALL OFFLINE FIXTURES PASSED")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print("OFFLINE FIXTURE FAILURE:", exc)
        sys.exit(1)
