#!/usr/bin/env python3
"""Read-only preflight on the pilot ARM64 node; never pull, import or run."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import re
import socket
import subprocess
import sys

from render import IMAGES, NODE

CTR = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "content", "get")
CONTENT = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "content", "ls", "-q")
STORE = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "images", "ls")
CRI = ("sudo", "-n", "k3s", "crictl", "inspecti")
MANIFEST_TYPES = {"application/vnd.oci.image.manifest.v1+json",
                  "application/vnd.docker.distribution.manifest.v2+json"}
DIGEST = re.compile(r"sha256:[a-f0-9]{64}")
MAX_METADATA = 4 * 1024**2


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


def store_target(ref, listing):
    rows = [fields for line in listing.splitlines()
            if (fields := line.split()) and fields[0] == ref]
    if not rows:
        return None
    if len(rows) != 1 or len(rows[0]) < 3 or not DIGEST.fullmatch(rows[0][2]):
        raise ValueError("ambiguous runtime image store target")
    return tuple(rows[0][1:3])


def inspect_reference(ref, listing, content, read=load):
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
        diff_ids = config["rootfs"]["diff_ids"]
        if (not all(DIGEST.fullmatch(item) for item in layer_digests) or config["rootfs"]["type"] != "layers"
                or not isinstance(diff_ids, list) or len(diff_ids) != len(layer_digests)
                or not all(DIGEST.fullmatch(item) for item in diff_ids)):
            raise ValueError("invalid layer digest")
    except (KeyError, TypeError, ValueError):
        raise ValueError("missing or malformed layer descriptors") from None
    if not all(item in content for item in layer_digests):
        raise ValueError("one or more pinned layers missing from containerd content listing")
    try:
        resolved = json.loads(read(*CRI, ref))["status"]["id"]
    except (subprocess.SubprocessError, OSError, ValueError, KeyError, TypeError, RecursionError):
        raise ValueError("exact digest reference not resolved by CRI") from None
    if resolved != config_digest:
        raise ValueError("CRI image ID does not match pinned manifest config")
    return {"result": "PASS", "reference": ref, "targetMediaType": media_type,
             "targetDigest": target_digest, "configDigest": config_digest, "criImageId": resolved,
             "metadataDigestsVerified": True, "layersListed": len(layer_digests)}


def read_store():
    return subprocess.run(STORE, capture_output=True, check=True, timeout=15, text=True).stdout


def read_content():
    listing = subprocess.run(CONTENT, capture_output=True, check=True, timeout=15, text=True).stdout
    # Treat a changed output format as unverified, not as an empty content store.
    lines = [line.strip() for line in listing.splitlines() if line.strip()]
    if not all(DIGEST.fullmatch(line) for line in lines):
        raise ValueError("unexpected content listing format")
    return set(lines)


def capture(host, *, list_store=read_store, list_content=read_content, read=load):
    receipt = {"scope": "DO-168/local-image-preflight-only", "expectedNode": NODE}
    if host != NODE:
        return {**receipt, "result": "STOP", "reason": "not the designated pilot node"}
    receipt["node"] = host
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
            images[name] = inspect_reference(ref, listing, content, read)
        except ValueError as exc:
            images[name] = {"result": "FAIL", "reference": ref, "reason": str(exc)}
    return {**receipt, "observedAt": datetime.now(timezone.utc).isoformat(), "images": images,
            "result": "PASS" if all(img["result"] == "PASS" for img in images.values()) else "STOP"}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--json", action="store_true", help="print a scoped receipt without raw runtime metadata")
    args = p.parse_args()
    receipt = capture(socket.gethostname())
    if args.json:
        print(json.dumps(receipt, separators=(",", ":")))
    elif "reason" in receipt:
        print(f"STOP: {receipt['reason']}")
    else:
        for name, image in receipt["images"].items():
            reason = image.get("reason", "manifest/config bytes and CRI config match; pinned layers listed")
            print(f"{image['result']} {name}: {reason}")
    return int(receipt["result"] != "PASS")


if __name__ == "__main__":
    sys.exit(main())
