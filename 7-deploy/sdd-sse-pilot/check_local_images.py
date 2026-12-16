#!/usr/bin/env python3
"""Read-only preflight on the pilot ARM64 node; never pull, import or run."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
import re
import selectors
import socket
import subprocess
import sys
import time

from render import IMAGES, NODE

CTR = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "content", "get")
CONTENT = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "content", "ls", "-q")
STORE = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "images", "ls")
CRI = ("sudo", "-n", "k3s", "crictl", "inspecti")
READY = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "images", "check")
MANIFEST_TYPES = {"application/vnd.oci.image.manifest.v1+json",
                  "application/vnd.docker.distribution.manifest.v2+json"}
DIGEST = re.compile(r"sha256:[a-f0-9]{64}")
SNAPSHOTTER = re.compile(r"[a-z][a-z0-9-]{0,63}")
MAX_METADATA = 4 * 1024**2
LAYER_TIMEOUT = 90
CHUNK = 1024**2


def load(*command):
    result = subprocess.run(command, capture_output=True, check=True, timeout=15)
    return result.stdout


def checked_metadata(read, digest, size=None):
    data = read(*CTR, digest)
    if not isinstance(data, bytes) or len(data) > MAX_METADATA or (size is not None and len(data) != size):
        raise ValueError("unexpected metadata size")
    if "sha256:" + hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("metadata bytes do not match digest")
    return json.loads(data)


def checked_blob(digest, size, read):
    hasher = hashlib.sha256()
    remaining = size
    while True:
        chunk = read(min(remaining + 1, CHUNK))
        if not chunk:
            break
        remaining -= len(chunk)
        if remaining < 0:
            raise ValueError("unexpected layer size")
        hasher.update(chunk)
    if remaining != 0 or "sha256:" + hasher.hexdigest() != digest:
        raise ValueError("layer bytes do not match descriptor")


def verify_layer_stream(digest, size, *, start=subprocess.Popen, timeout=LAYER_TIMEOUT):
    if not DIGEST.fullmatch(digest) or type(size) is not int or size < 0:
        raise ValueError("invalid layer descriptor")
    if sys.platform != "linux":
        raise ValueError("layer streaming requires Linux")
    # Only content-get is allowed here. Bound the total read, including trickle
    # output and waiting for process exit; never buffer a complete layer.
    with selectors.DefaultSelector() as selector:
        deadline = time.monotonic() + timeout
        proc = start((*CTR, digest), stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL)
        try:
            pipe = proc.stdout
            selector.register(pipe, selectors.EVENT_READ)

            def read(length):
                left = deadline - time.monotonic()
                if left <= 0 or not selector.select(left):
                    raise TimeoutError("layer check exceeded deadline")
                return os.read(pipe.fileno(), length)

            checked_blob(digest, size, read)
            if proc.wait(timeout=max(0, deadline - time.monotonic())) != 0:
                raise ValueError("content-get did not exit successfully")
        finally:
            proc.stdout.close()
            if proc.poll() is None:
                try:
                    proc.terminate()
                    proc.wait(timeout=2)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=2)


def store_target(ref, listing):
    rows = [fields for line in listing.splitlines()
            if (fields := line.split()) and fields[0] == ref]
    if not rows:
        return None
    if len(rows) != 1 or len(rows[0]) < 3 or not DIGEST.fullmatch(rows[0][2]):
        raise ValueError("ambiguous runtime image store target")
    return tuple(rows[0][1:3])


def require_ready_snapshot(read, ref, snapshotter):
    # Quiet output is the set of ready refs, not a boolean or an exit code.
    if not SNAPSHOTTER.fullmatch(snapshotter) or ref not in IMAGES.values():
        raise ValueError("snapshotter or image is not in verified pilot scope")
    try:
        result = read(*READY, "--snapshotter", snapshotter, "--quiet", "name==" + ref)
        if not isinstance(result, bytes) or len(result) > 4096:
            raise ValueError("unexpected snapshot readiness output")
        decoded = result.decode('ascii').splitlines()
    except (subprocess.SubprocessError, OSError, ValueError):
        raise ValueError("could not read snapshotter readiness") from None
    if decoded != [ref]:
        raise ValueError("no unique ready exact reference in the selected snapshotter")


def inspect_reference(ref, listing, content, read=load, *, layer_reader=None, snapshotter=None):
    # Check the immutable platform manifest, not the digest of a tag's index.
    digest = ref.rsplit("@", 1)[1]
    try:
        target = store_target(ref, listing)
    except ValueError:
        raise ValueError("ambiguous or invalid containerd image record") from None
    if target is None:
        raise ValueError("exact digest reference missing from containerd image store")
    media_type, target_digest = target
    if media_type not in MANIFEST_TYPES or target_digest != digest:
        raise ValueError("containerd target is not the pinned platform manifest")
    try:
        manifest = checked_metadata(read, digest)
        if manifest["schemaVersion"] != 2 or manifest.get("mediaType", media_type) != media_type:
            raise ValueError("wrong platform manifest schema or media type")
        descriptor = manifest["config"]
        config_digest, config_size = descriptor["digest"], descriptor["size"]
        if not DIGEST.fullmatch(config_digest) or type(config_size) is not int or not 0 < config_size <= MAX_METADATA:
            raise ValueError("invalid config descriptor")
        config = checked_metadata(read, config_digest, config_size)
        platform = config["os"], config["architecture"]
    except (subprocess.SubprocessError, OSError, ValueError, KeyError, TypeError, RecursionError):
        raise ValueError("manifest or config unavailable or not byte-verified") from None
    if platform != ("linux", "arm64"):
        raise ValueError("not a linux/arm64 manifest")
    try:
        layers = manifest["layers"]
        if not isinstance(layers, list) or not layers:
            raise ValueError("no layer descriptors")
        layer_digests = [layer["digest"] for layer in layers]
        layer_sizes = [layer['size'] for layer in layers]
        diff_ids = config["rootfs"]["diff_ids"]
        if (not all(DIGEST.fullmatch(item) for item in layer_digests) or config["rootfs"]["type"] != "layers"
                or not isinstance(diff_ids, list) or len(diff_ids) != len(layer_digests)
                or not all(DIGEST.fullmatch(item) for item in diff_ids)
                or not all(type(size) is int and size >= 0 for size in layer_sizes)):
            raise ValueError("invalid layer digest")
    except (KeyError, TypeError, ValueError):
        raise ValueError("missing or malformed layer descriptors") from None
    if not all(item in content for item in layer_digests):
        raise ValueError("one or more pinned layers missing from containerd content listing")
    if layer_reader is not None:
        try:
            for layer, size in zip(layer_digests, layer_sizes):
                layer_reader(layer, size)
        except (OSError, ValueError, subprocess.SubprocessError):
            raise ValueError("one or more pinned layer blobs unavailable or not byte-verified") from None
    try:
        resolved = json.loads(read(*CRI, ref))["status"]["id"]
    except (subprocess.SubprocessError, OSError, ValueError, KeyError, TypeError, RecursionError):
        raise ValueError("exact digest reference not resolved by CRI") from None
    if resolved != config_digest:
        raise ValueError("CRI image ID does not match pinned manifest config")
    if snapshotter is not None:
        require_ready_snapshot(read, ref, snapshotter)
    return {"result": "PASS", "reference": ref, "targetMediaType": media_type,
             "targetDigest": target_digest, "configDigest": config_digest, "criImageId": resolved,
             "metadataDigestsVerified": True, "layersListed": len(layer_digests),
             "layerBlobsVerified": len(layer_digests) if layer_reader is not None else 0,
             "snapshotterReadiness": "ready" if snapshotter is not None else "not-checked"}


def read_store():
    return subprocess.run(STORE, capture_output=True, check=True, timeout=15, text=True).stdout


def read_content():
    listing = subprocess.run(CONTENT, capture_output=True, check=True, timeout=15, text=True).stdout
    # Treat a changed output format as unverified, not as an empty content store.
    lines = [line.strip() for line in listing.splitlines() if line.strip()]
    if not all(DIGEST.fullmatch(line) for line in lines):
        raise ValueError("unexpected content listing format")
    return set(lines)


def capture(host, *, list_store=read_store, list_content=read_content, read=load, layer_reader=None, snapshotter=None):
    receipt = {"scope": "DO-168/local-image-preflight-only", "expectedNode": NODE,
               "layerVerification": "bytes" if layer_reader is not None else "listing-only"}
    if host != NODE:
        return {**receipt, "result": "STOP", "reason": "not the designated pilot node"}
    receipt["node"] = host
    if snapshotter is not None:
        if layer_reader is None or not SNAPSHOTTER.fullmatch(snapshotter):
            return {**receipt, "result": "STOP", "reason": "explicit snapshotter needs layer-byte verification"}
        receipt["snapshotter"] = snapshotter
    try:
        listing = list_store()
    except (subprocess.SubprocessError, OSError, UnicodeError):
        return {**receipt, "result": "STOP", "reason": "could not read local containerd image records"}
    try:
        content = list_content()
    except (subprocess.SubprocessError, OSError, ValueError):
        return {**receipt, "result": "STOP", "reason": "could not verify local containerd content listing"}
    images = {}
    for name, ref in IMAGES.items():
        try:
            images[name] = inspect_reference(ref, listing, content, read, layer_reader=layer_reader,
                                             snapshotter=snapshotter)
        except ValueError as exc:
            images[name] = {"result": "FAIL", "reference": ref, "reason": str(exc)}
    return {**receipt, "observedAt": datetime.now(timezone.utc).isoformat(), "images": images,
            "result": "PASS" if all(img["result"] == "PASS" for img in images.values()) else "STOP"}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--json", action="store_true", help="print a scoped receipt without raw runtime metadata")
    p.add_argument("--verify-layer-bytes", action="store_true",
                   help="stream and hash all pinned layer blobs, without writing or unpacking")
    p.add_argument("--snapshotter", help="explicit, independently reviewed CRI snapshotter; check only, never unpack")
    args = p.parse_args()
    receipt = capture(socket.gethostname(), layer_reader=verify_layer_stream if args.verify_layer_bytes else None,
                      snapshotter=args.snapshotter)
    if args.json:
        print(json.dumps(receipt, separators=(",", ":")))
    elif "reason" in receipt:
        print(f"STOP: {receipt['reason']}")
    else:
        for name, image in receipt["images"].items():
            mode = "layer bytes verified" if args.verify_layer_bytes else "layers listed, bytes not verified"
            snapshot = image.get("snapshotterReadiness", "not-checked")
            reason = image.get("reason", f"manifest/config bytes and CRI config match; {mode}; snapshotter {snapshot}")
            print(f"{image['result']} {name}: {reason}")
    return int(receipt["result"] != "PASS")


if __name__ == "__main__":
    sys.exit(main())
