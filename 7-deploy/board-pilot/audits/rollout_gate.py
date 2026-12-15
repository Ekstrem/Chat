#!/usr/bin/env python3
"""Bounded operator rollout gate for a Board deployment revision (read-only).

Operator check only: not an automatic GO, not permission to change a shadow or
production deployment. Prints a non-secret JSON summary. Exit codes:
  0 = target revision passed and stayed identical for STABLE seconds
  1 = bounded checks failed
  2 = rollout status timeout/error or check error
  64 = missing/invalid target expectation arguments
No tokens, kubeconfigs, signing keys or cluster write operations are used.
"""
import json, os, re, subprocess, sys, time

NS = os.environ.get("NS", "board-extsync-dev")
DEP = os.environ.get("DEP", "extsync-board")
TIMEOUT = int(os.environ.get("TIMEOUT", "120"))
STABLE = int(os.environ.get("STABLE", "5"))
CARD_PATH_RE = re.compile(r"Board__Projects__Chat__CardPaths__(\d+)\Z")


def expected_from_env():
    required = (
        "EXPECTED_BOARD_IMAGE", "EXPECTED_BOARD_IMAGE_ID",
        "EXPECTED_REPO_SYNC_IMAGE", "EXPECTED_REPO_SYNC_IMAGE_ID",
        "EXPECTED_RULES_EPOCH", "EXPECTED_BRANCH",
        "EXPECTED_CARD_PATHS_FILE", "EXPECTED_EXTERNAL_SYNC_ENABLED",
    )
    missing = [n for n in required if not os.environ.get(n)]
    extra_required = []
    ext = os.environ.get("EXPECTED_EXTERNAL_SYNC_ENABLED", "").strip().lower()
    if ext == "true" and os.environ.get("EXPECTED_SOURCE_MODE") not in ("fetch-status-v1", "legacy-marker-only"):
        missing.append("EXPECTED_SOURCE_MODE")
    if missing:
        print("GATE USAGE ERROR: missing/invalid " + ", ".join(missing))
        print("Required: EXPECTED_BOARD_IMAGE, EXPECTED_BOARD_IMAGE_ID, EXPECTED_REPO_SYNC_IMAGE, "
              "EXPECTED_REPO_SYNC_IMAGE_ID, EXPECTED_RULES_EPOCH, EXPECTED_BRANCH, "
              "EXPECTED_CARD_PATHS_FILE (JSON array of ordered paths from pinned target config), "
              "EXPECTED_EXTERNAL_SYNC_ENABLED=true|false; with true also EXPECTED_SOURCE_MODE.")
        raise SystemExit(64)
    if ext not in ("true", "false"):
        print("GATE USAGE ERROR: EXPECTED_EXTERNAL_SYNC_ENABLED must be true|false")
        raise SystemExit(64)
    try:
        with open(os.environ["EXPECTED_CARD_PATHS_FILE"], "r", encoding="utf-8") as fh:
            paths = json.load(fh)
    except Exception as exc:
        print(f"GATE USAGE ERROR: cannot read EXPECTED_CARD_PATHS_FILE: {exc}")
        raise SystemExit(64)
    if not isinstance(paths, list) or not paths or not all(isinstance(p, str) and p for p in paths):
        print("GATE USAGE ERROR: expected card paths file must be a non-empty JSON array of strings")
        raise SystemExit(64)
    return {
        "board_image": os.environ["EXPECTED_BOARD_IMAGE"],
        "board_image_id": os.environ["EXPECTED_BOARD_IMAGE_ID"],
        "repo_sync_image": os.environ["EXPECTED_REPO_SYNC_IMAGE"],
        "repo_sync_image_id": os.environ["EXPECTED_REPO_SYNC_IMAGE_ID"],
        "rules_epoch": os.environ["EXPECTED_RULES_EPOCH"],
        "branch": os.environ["EXPECTED_BRANCH"],
        "card_paths": paths,
        "external_sync_enabled": ext,
        "source_mode": os.environ.get("EXPECTED_SOURCE_MODE", "") if ext == "true" else None,
    }


def kubectl(*args):
    return subprocess.run(["kubectl", "-n", NS, *args], capture_output=True, text=True)


def kjson(*args):
    p = kubectl(*args, "-o", "json")
    if p.returncode != 0:
        raise RuntimeError(f"kubectl {' '.join(args)} failed: {p.stderr.strip()}")
    return json.loads(p.stdout)


def _env_entries(container):
    return list(container.get("env", []) or [])


def validate_state(state, expected):
    dep = state["deployment"]
    rs_list = state["replicas"]
    pods = state["pods"]
    ep = state["endpoints"]
    reasons = []

    dep_meta = dep.get("metadata", {})
    dep_uid = dep_meta.get("uid")
    gen = dep_meta.get("generation")
    observed = dep.get("status", {}).get("observedGeneration")
    desired = dep.get("spec", {}).get("replicas", 1)
    st = dep.get("status", {})
    if not dep_uid:
        reasons.append("deployment UID missing")
    for key, want in (("updatedReplicas", desired), ("readyReplicas", desired), ("availableReplicas", desired)):
        if st.get(key, 0) != want:
            reasons.append(f"{key}={st.get(key)} != {want}")
    if observed != gen:
        reasons.append(f"observedGeneration={observed} != generation={gen}")
    if st.get("unavailableReplicas", 0) != 0:
        reasons.append(f"unavailableReplicas={st.get('unavailableReplicas')}")

    dep_rev = dep_meta.get("annotations", {}).get("deployment.kubernetes.io/revision")
    target_rs = [r for r in rs_list
                 if r.get("metadata", {}).get("annotations", {}).get("deployment.kubernetes.io/revision") == dep_rev]
    if len(target_rs) != 1:
        reasons.append(f"target RS count={len(target_rs)} for revision={dep_rev}")
        target_rs = target_rs[:1]
    target_hash = None
    target_rs_uid = None
    target_pods = []
    ready_pod_uids = []
    endpoint_uids = []
    if target_rs:
        rs = target_rs[0]
        target_rs_uid = rs.get("metadata", {}).get("uid")
        if not target_rs_uid:
            reasons.append("target RS UID missing")
        if rs.get("spec", {}).get("replicas", 1) != desired:
            reasons.append(f"target RS spec.replicas={rs.get('spec', {}).get('replicas')} != desired {desired}")
        if rs.get("status", {}).get("readyReplicas", 0) != desired:
            reasons.append(f"target RS readyReplicas={rs.get('status', {}).get('readyReplicas')} != {desired}")
        target_hash = rs.get("spec", {}).get("template", {}).get("metadata", {}).get("labels", {}).get("pod-template-hash")
        if not target_hash:
            reasons.append("target RS pod-template-hash missing")
        target_pods = [p for p in pods if p.get("metadata", {}).get("labels", {}).get("pod-template-hash") == target_hash]
        old_pods = [p for p in pods if p.get("metadata", {}).get("labels", {}).get("pod-template-hash") != target_hash]
        if old_pods:
            reasons.append("old-revision pods present: " + ",".join(p.get("metadata", {}).get("name", "?") for p in old_pods))
        if len(target_pods) != desired:
            reasons.append(f"target pods={len(target_pods)} != desired {desired}")

        # Target template containers: separate expectations for board and repo-sync.
        template_containers = {c.get("name"): c for c in rs.get("spec", {}).get("template", {}).get("spec", {}).get("containers", [])}
        board_tpl = template_containers.get("board")
        sync_tpl = template_containers.get("repo-sync")
        if board_tpl is None:
            reasons.append("target spec has no board container")
        if sync_tpl is None:
            reasons.append("target spec has no repo-sync container")
        if board_tpl is not None:
            if board_tpl.get("image") != expected["board_image"]:
                reasons.append(f"target board image={board_tpl.get('image')} != {expected['board_image']}")
            env_entries = _env_entries(board_tpl)
            names = [e.get("name") for e in env_entries]
            dup = sorted({n for n in names if n and names.count(n) > 1})
            if dup:
                reasons.append("duplicate env names: " + ",".join(dup))
            em = {e.get("name"): e.get("value") for e in env_entries}
            for key, want in (("Board__Projects__Chat__RulesEpoch", expected["rules_epoch"]),
                              ("Board__Projects__Chat__Branch", expected["branch"])):
                if em.get(key) != str(want):
                    reasons.append(f"env {key}={em.get(key)!r} != {want!r}")
            if expected["external_sync_enabled"] == "true":
                if em.get("Board__Projects__Chat__ExternalSyncEnabled") != "true":
                    reasons.append("env ExternalSyncEnabled != true")
                if em.get("Board__Projects__Chat__ExternalSyncSourceMode") != expected["source_mode"]:
                    reasons.append(f"env ExternalSyncSourceMode={em.get('Board__Projects__Chat__ExternalSyncSourceMode')!r} != {expected['source_mode']!r}")
            else:
                if em.get("Board__Projects__Chat__ExternalSyncEnabled") not in (None, "", "false", "False", "0"):
                    reasons.append("env ExternalSyncEnabled must be absent/false")
                if em.get("Board__Projects__Chat__ExternalSyncSourceMode") not in (None, ""):
                    reasons.append("env ExternalSyncSourceMode must be absent when disabled")
            # CardPaths: exact ordered values; missing/extra/duplicate/substitution -> FAIL.
            expected_paths = expected["card_paths"]
            if not expected_paths or len(set(expected_paths)) != len(expected_paths):
                reasons.append("expected CardPaths empty or contains duplicates")
            actual_paths = {}
            for e in env_entries:
                n = e.get("name", "")
                if not n.startswith("Board__Projects__Chat__CardPaths__"):
                    continue
                m = CARD_PATH_RE.fullmatch(n)
                if not m:
                    reasons.append(f"unexpected CardPaths key {n}")
                    continue
                idx = int(m.group(1))
                if idx in actual_paths:
                    reasons.append(f"duplicate CardPaths index {idx}")
                    continue
                actual_paths[idx] = e.get("value")
            expected_indices = list(range(len(expected_paths)))
            if sorted(actual_paths) != expected_indices:
                reasons.append(f"CardPaths indices={sorted(actual_paths)} != expected {expected_indices}")
            for idx in expected_indices:
                if idx in actual_paths and actual_paths[idx] != expected_paths[idx]:
                    reasons.append(f"CardPaths[{idx}]={actual_paths[idx]!r} != expected {expected_paths[idx]!r}")
        if sync_tpl is not None and sync_tpl.get("image") != expected["repo_sync_image"]:
            reasons.append(f"target repo-sync image={sync_tpl.get('image')} != {expected['repo_sync_image']}")

        # Target pods: separate images/imageID; readiness; identity sets.
        all_target_pod_uids = []
        for p in target_pods:
            pmeta = p.get("metadata", {})
            name = pmeta.get("name")
            uid = pmeta.get("uid")
            if not uid:
                reasons.append(f"pod {name} UID missing")
            all_target_pod_uids.append(uid)
            if p.get("status", {}).get("phase") != "Running":
                reasons.append(f"pod {name} phase={p.get('status', {}).get('phase')}")
            statuses = {c.get("name"): c for c in p.get("status", {}).get("containerStatuses", [])}
            pod_ready = True
            for cname, exp_image, exp_id in (
                ("board", expected["board_image"], expected["board_image_id"]),
                ("repo-sync", expected["repo_sync_image"], expected["repo_sync_image_id"]),
            ):
                c = statuses.get(cname)
                if c is None:
                    reasons.append(f"pod {name} missing container {cname}")
                    pod_ready = False
                    continue
                if not c.get("ready"):
                    reasons.append(f"pod {name} container {cname} not ready")
                    pod_ready = False
                if c.get("restartCount", 0) != 0:
                    reasons.append(f"pod {name} container {cname} restartCount={c.get('restartCount')}")
                if c.get("image") != exp_image:
                    reasons.append(f"pod {name} {cname} image={c.get('image')} != {exp_image}")
                if c.get("imageID") != exp_id:
                    reasons.append(f"pod {name} {cname} imageID={c.get('imageID')} != {exp_id}")
            if pod_ready and uid:
                ready_pod_uids.append(uid)
        if len(all_target_pod_uids) != len(set(all_target_pod_uids)):
            reasons.append("duplicate target pod UIDs")
        if sorted(ready_pod_uids) != sorted([u for u in all_target_pod_uids if u]):
            reasons.append("not all target pod UIDs are ready")

    # Serving endpoints: must point exactly to ready target pod UIDs.
    for subset in ep.get("subsets", []) or []:
        for addr in subset.get("addresses", []) or []:
            tr = addr.get("targetRef") or {}
            if tr.get("kind") == "Pod":
                endpoint_uids.append(tr.get("uid"))
    if sorted(endpoint_uids) != sorted(ready_pod_uids) or len(endpoint_uids) != desired:
        reasons.append(f"endpoint pod UIDs={sorted(x or '?' for x in endpoint_uids)} != ready target UIDs={sorted(x or '?' for x in ready_pod_uids)} (desired {desired})")

    fingerprint = {
        "deploymentUID": dep_uid,
        "deploymentGeneration": gen,
        "revision": dep_rev,
        "targetReplicaSetUID": target_rs_uid,
        "readyPodUIDs": sorted(x for x in ready_pod_uids if x),
        "endpointPodUIDs": sorted(x for x in endpoint_uids if x),
    }
    summary = {
        "deploymentUID": dep_uid, "generation": gen, "observedGeneration": observed,
        "revision": dep_rev, "updated": st.get("updatedReplicas"), "ready": st.get("readyReplicas"),
        "available": st.get("availableReplicas"), "desired": desired,
        "targetRS": target_rs[0].get("metadata", {}).get("name") if target_rs else None,
        "targetRSUID": target_rs_uid,
        "readyPodUIDs": sorted(x for x in ready_pod_uids if x),
        "endpointPodUIDs": sorted(x for x in endpoint_uids if x),
        "fingerprint": fingerprint,
        "expected": expected,
        "reasons": reasons,
    }
    return summary, not reasons


def make_state(deployment, rs_list, pods, endpoints):
    return {"deployment": deployment, "replicas": rs_list, "pods": pods, "endpoints": endpoints}


def fetch_state():
    return make_state(
        kjson("get", "deployment", DEP),
        kjson("get", "rs", "-l", f"app={DEP}")["items"],
        kjson("get", "pods", "-l", f"app={DEP}")["items"],
        kjson("get", "endpoints", DEP),
    )


def main():
    expected = expected_from_env()
    print(f"gate: ns={NS} deployment={DEP} expected_board={expected['board_image']}/{expected['board_image_id']} "
          f"expected_repo_sync={expected['repo_sync_image']}/{expected['repo_sync_image_id']} "
          f"expected_epoch={expected['rules_epoch']} expected_paths={len(expected['card_paths'])} "
          f"expected_enabled={expected['external_sync_enabled']} expected_sourceMode={expected['source_mode']}")
    r = subprocess.run(["kubectl", "-n", NS, "rollout", "status", f"deployment/{DEP}", f"--timeout={TIMEOUT}s"],
                       capture_output=True, text=True)
    if r.returncode != 0:
        print("GATE FAIL: rollout status timeout/error")
        try:
            summary, _ = validate_state(fetch_state(), expected)
            print(json.dumps(summary, ensure_ascii=False))
        except Exception as exc:
            print("check error:", exc)
        return 2

    deadline = time.time() + TIMEOUT
    last = None
    anchor_fp = None
    anchor_at = None
    while time.time() < deadline:
        try:
            summary, ok = validate_state(fetch_state(), expected)
        except Exception as exc:
            print("GATE FAIL: check error:", exc)
            return 2
        last = summary
        fp = json.dumps(summary["fingerprint"], sort_keys=True)
        if not ok:
            anchor_fp = None
            anchor_at = None
            time.sleep(2)
            continue
        if anchor_fp != fp:
            # First valid sample, or identity changed (revision/RS/pods/endpoints):
            # the old interval is not counted; require a full STABLE interval anew.
            anchor_fp = fp
            anchor_at = time.time()
            time.sleep(2)
            continue
        if time.time() - anchor_at >= STABLE:
            print("GATE PASS:", json.dumps(summary, ensure_ascii=False))
            return 0
        time.sleep(2)
    print("GATE FAIL: bounded checks not satisfied:", json.dumps(last, ensure_ascii=False))
    return 1


if __name__ == "__main__":
    sys.exit(main())
