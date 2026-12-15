#!/usr/bin/env python3
"""Bounded operator rollout gate for a Board deployment revision (read-only).

This is an operator check, NOT an automatic GO and NOT permission to change a
shadow/production deployment. It prints a non-secret JSON summary and exits:
  0 = checks passed and stayed stable
  1 = bounded checks failed
  2 = rollout status timed out/errored or check error
  64 = missing/invalid target expectation arguments
No tokens, kubeconfigs, signing keys or cluster write operations are used.
"""
import json, os, subprocess, sys, time

NS = os.environ.get("NS", "board-extsync-dev")
DEP = os.environ.get("DEP", "extsync-board")
TIMEOUT = int(os.environ.get("TIMEOUT", "120"))
STABLE = int(os.environ.get("STABLE", "5"))

REQUIRED = (
    "EXPECTED_IMAGE",
    "EXPECTED_IMAGE_ID",
    "EXPECTED_RULES_EPOCH",
    "EXPECTED_BRANCH",
    "EXPECTED_CARD_PATHS",
    "EXPECTED_EXTERNAL_SYNC_ENABLED",
)
missing = [name for name in REQUIRED if not os.environ.get(name)]
if missing:
    print("GATE USAGE ERROR: missing " + ", ".join(missing))
    print("Required env (per target rollout): EXPECTED_IMAGE, EXPECTED_IMAGE_ID, EXPECTED_RULES_EPOCH, "
          "EXPECTED_BRANCH, EXPECTED_CARD_PATHS, EXPECTED_EXTERNAL_SYNC_ENABLED=true|false; "
          "with true also EXPECTED_SOURCE_MODE=fetch-status-v1|legacy-marker-only.")
    sys.exit(64)

EXPECTED_IMAGE = os.environ["EXPECTED_IMAGE"]
EXPECTED_IMAGE_ID = os.environ["EXPECTED_IMAGE_ID"]
EXPECTED_RULES_EPOCH = os.environ["EXPECTED_RULES_EPOCH"]
EXPECTED_BRANCH = os.environ["EXPECTED_BRANCH"]
EXPECTED_PATHS = int(os.environ["EXPECTED_CARD_PATHS"])
EXT_RAW = os.environ["EXPECTED_EXTERNAL_SYNC_ENABLED"].strip().lower()
if EXT_RAW not in ("true", "false"):
    print("GATE USAGE ERROR: EXPECTED_EXTERNAL_SYNC_ENABLED must be true|false")
    sys.exit(64)
EXPECTED_ENABLED = "true" if EXT_RAW == "true" else "false"
EXPECTED_SOURCE_MODE = os.environ.get("EXPECTED_SOURCE_MODE", "")
if EXT_RAW == "true" and EXPECTED_SOURCE_MODE not in ("fetch-status-v1", "legacy-marker-only"):
    print("GATE USAGE ERROR: EXPECTED_SOURCE_MODE required for enabled target")
    sys.exit(64)


def kubectl(*args):
    return subprocess.run(["kubectl", "-n", NS, *args], capture_output=True, text=True)


def kjson(*args):
    p = kubectl(*args, "-o", "json")
    if p.returncode != 0:
        raise RuntimeError(f"kubectl {' '.join(args)} failed: {p.stderr.strip()}")
    return json.loads(p.stdout)


def envmap(container):
    return {e["name"]: e.get("value") for e in container.get("env", [])}


def check():
    dep = kjson("get", "deployment", DEP)
    rs_list = kjson("get", "rs", "-l", f"app={DEP}")["items"]
    pods = kjson("get", "pods", "-l", f"app={DEP}")["items"]
    ep = kjson("get", "endpoints", DEP)
    reasons = []
    gen = dep["metadata"].get("generation")
    observed = dep.get("status", {}).get("observedGeneration")
    desired = dep["spec"].get("replicas", 1)
    st = dep.get("status", {})
    for k, want in (("updatedReplicas", desired), ("readyReplicas", desired), ("availableReplicas", desired)):
        if st.get(k, 0) != want:
            reasons.append(f"{k}={st.get(k)} != {want}")
    if observed != gen:
        reasons.append(f"observedGeneration={observed} != generation={gen}")
    if st.get("unavailableReplicas", 0) != 0:
        reasons.append(f"unavailableReplicas={st.get('unavailableReplicas')}")
    dep_rev = dep["metadata"].get("annotations", {}).get("deployment.kubernetes.io/revision")
    target_rs = [r for r in rs_list if r["metadata"].get("annotations", {}).get("deployment.kubernetes.io/revision") == dep_rev]
    if len(target_rs) != 1:
        reasons.append(f"target RS count={len(target_rs)} for revision={dep_rev}")
        target_rs = target_rs[:1]
    target_pods = []
    if target_rs:
        rs = target_rs[0]
        if rs["spec"].get("replicas", 1) != desired:
            reasons.append(f"target RS spec.replicas={rs['spec'].get('replicas')} != desired {desired}")
        if rs.get("status", {}).get("readyReplicas", 0) != desired:
            reasons.append(f"target RS readyReplicas={rs.get('status', {}).get('readyReplicas')} != {desired}")
        hash_ = rs["spec"]["template"]["metadata"]["labels"].get("pod-template-hash")
        target_pods = [p for p in pods if p["metadata"].get("labels", {}).get("pod-template-hash") == hash_]
        old_pods = [p for p in pods if p["metadata"].get("labels", {}).get("pod-template-hash") != hash_]
        if old_pods:
            reasons.append("old-revision pods present: " + ",".join(p["metadata"]["name"] for p in old_pods))
        if len(target_pods) != desired:
            reasons.append(f"target pods={len(target_pods)} != desired {desired}")
        board = next((c for c in rs["spec"]["template"]["spec"]["containers"] if c["name"] == "board"), None)
        if board is None:
            reasons.append("target spec has no board container")
        else:
            if board["image"] != EXPECTED_IMAGE:
                reasons.append(f"target board image={board['image']} != {EXPECTED_IMAGE}")
            em = envmap(board)
            for key, want in (("Board__Projects__Chat__RulesEpoch", EXPECTED_RULES_EPOCH),
                              ("Board__Projects__Chat__Branch", EXPECTED_BRANCH),
                              ("Board__Projects__Chat__ExternalSyncEnabled", EXPECTED_ENABLED)):
                actual = em.get(key)
                if key.endswith("ExternalSyncEnabled") and EXPECTED_ENABLED == "false":
                    if actual not in (None, "", "false", "False", "0"):
                        reasons.append(f"env {key}={actual!r} but disabled expected")
                elif actual != str(want):
                    reasons.append(f"env {key}={actual!r} != {want!r}")
            if EXPECTED_ENABLED == "true":
                actual_mode = em.get("Board__Projects__Chat__ExternalSyncSourceMode")
                if actual_mode != EXPECTED_SOURCE_MODE:
                    reasons.append(f"env ExternalSyncSourceMode={actual_mode!r} != {EXPECTED_SOURCE_MODE!r}")
            else:
                actual_mode = em.get("Board__Projects__Chat__ExternalSyncSourceMode")
                if actual_mode not in (None, ""):
                    reasons.append(f"env ExternalSyncSourceMode={actual_mode!r} but disabled expected")
            if sum(1 for k in em if k.startswith("Board__Projects__Chat__CardPaths__")) != EXPECTED_PATHS:
                reasons.append(f"CardPaths count != {EXPECTED_PATHS}")
        for p in target_pods:
            name = p["metadata"]["name"]
            if p.get("status", {}).get("phase") != "Running":
                reasons.append(f"pod {name} phase={p.get('status', {}).get('phase')}")
            statuses = {c["name"]: c for c in p.get("status", {}).get("containerStatuses", [])}
            for cname in ("board", "repo-sync"):
                c = statuses.get(cname)
                if c is None:
                    reasons.append(f"pod {name} missing container {cname}")
                    continue
                if not c.get("ready"):
                    reasons.append(f"pod {name} container {cname} not ready")
                if c.get("restartCount", 0) != 0:
                    reasons.append(f"pod {name} container {cname} restartCount={c.get('restartCount')}")
                if c.get("image") != EXPECTED_IMAGE:
                    reasons.append(f"pod {name} {cname} image={c.get('image')} != {EXPECTED_IMAGE}")
                if c.get("imageID") != EXPECTED_IMAGE_ID:
                    reasons.append(f"pod {name} {cname} imageID={c.get('imageID')} != {EXPECTED_IMAGE_ID}")
    ep_pods = []
    for subset in ep.get("subsets", []) or []:
        for addr in subset.get("addresses", []) or []:
            tr = addr.get("targetRef") or {}
            if tr.get("kind") == "Pod":
                ep_pods.append(tr.get("name"))
    target_names = sorted(p["metadata"]["name"] for p in target_pods)
    if sorted(ep_pods) != target_names or len(ep_pods) != desired:
        reasons.append(f"endpoints pods={sorted(ep_pods)} != target pods={target_names} (desired {desired})")
    summary = {
        "generation": gen, "observedGeneration": observed, "revision": dep_rev,
        "updated": st.get("updatedReplicas"), "ready": st.get("readyReplicas"),
        "available": st.get("availableReplicas"), "desired": desired,
        "targetPods": target_names, "endpointPods": sorted(ep_pods),
        "targetRS": [r["metadata"]["name"] for r in target_rs],
        "expected": {"image": EXPECTED_IMAGE, "imageID": EXPECTED_IMAGE_ID,
                     "rulesEpoch": EXPECTED_RULES_EPOCH, "branch": EXPECTED_BRANCH,
                     "cardPaths": EXPECTED_PATHS, "externalSyncEnabled": EXPECTED_ENABLED,
                     "sourceMode": EXPECTED_SOURCE_MODE if EXPECTED_ENABLED == "true" else None},
        "reasons": reasons,
    }
    return summary, not reasons


def main():
    print(f"gate: ns={NS} deployment={DEP} expected_image={EXPECTED_IMAGE} expected_imageID={EXPECTED_IMAGE_ID} expected_epoch={EXPECTED_RULES_EPOCH} expected_paths={EXPECTED_PATHS} expected_enabled={EXPECTED_ENABLED} expected_sourceMode={EXPECTED_SOURCE_MODE if EXPECTED_ENABLED == 'true' else None}")
    r = subprocess.run(["kubectl", "-n", NS, "rollout", "status", f"deployment/{DEP}", f"--timeout={TIMEOUT}s"], capture_output=True, text=True)
    if r.returncode != 0:
        print("GATE FAIL: rollout status timeout/error")
        try:
            summary, _ = check()
            print(json.dumps(summary, ensure_ascii=False))
        except Exception as e:
            print("check error:", e)
        return 2
    deadline = time.time() + TIMEOUT
    last = None
    while time.time() < deadline:
        try:
            summary, ok = check()
        except Exception as e:
            print("GATE FAIL: check error:", e)
            return 2
        last = summary
        if ok:
            time.sleep(STABLE)
            try:
                summary2, ok2 = check()
            except Exception as e:
                print("GATE FAIL: second check error:", e)
                return 2
            last = summary2
            if ok2:
                print("GATE PASS:", json.dumps(summary2, ensure_ascii=False))
                return 0
        time.sleep(2)
    print("GATE FAIL: bounded checks not satisfied:", json.dumps(last, ensure_ascii=False))
    return 1

if __name__ == "__main__":
    sys.exit(main())
