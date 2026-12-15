#!/usr/bin/env python3
"""Read-only preflight on the pilot ARM64 node; never pull, import or run."""

import json
import re
import subprocess
import sys

from render import IMAGES

CTR = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "content", "get")
STORE = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "images", "ls")
CRI = ("sudo", "-n", "k3s", "crictl", "inspecti")
MANIFEST_TYPES = {"application/vnd.oci.image.manifest.v1+json",
                  "application/vnd.docker.distribution.manifest.v2+json"}


def load(*command):
    result = subprocess.run(command, capture_output=True, check=True, timeout=15)
    return json.loads(result.stdout)


def store_target(ref, listing):
    rows = [fields for line in listing.splitlines()
            if (fields := line.split()) and fields[0] == ref]
    if not rows:
        return None
    if len(rows) != 1 or len(rows[0]) < 3 or not re.fullmatch(r"sha256:[a-f0-9]{64}", rows[0][2]):
        raise ValueError("ambiguous runtime image store target")
    return tuple(rows[0][1:3])


def check(ref, listing, read=load):
    # Check the immutable platform manifest, not the digest of a tag's index.
    digest = ref.rsplit("@", 1)[1]
    try:
        target = store_target(ref, listing)
    except ValueError:
        return "ambiguous or invalid containerd image record"
    if target is None:
        return "exact digest reference missing from containerd image store"
    media_type, target_digest = target
    if media_type not in MANIFEST_TYPES or target_digest != digest:
        return "containerd target is not the pinned platform manifest"
    try:
        config_digest = read(*CTR, digest)["config"]["digest"]
        config = read(*CTR, config_digest)
    except (subprocess.SubprocessError, OSError, ValueError, KeyError, TypeError):
        return "manifest or config unavailable"
    if (config.get("os"), config.get("architecture")) != ("linux", "arm64"):
        return "not a linux/arm64 manifest"
    try:
        resolved = read(*CRI, ref)["status"]["id"]
    except (subprocess.SubprocessError, OSError, ValueError, KeyError, TypeError):
        return "exact digest reference not resolved by CRI"
    if resolved != config_digest:
        return "CRI image ID does not match pinned manifest config"
    return None


def main():
    try:
        listing = subprocess.run(STORE, capture_output=True, check=True, timeout=15, text=True).stdout
    except (subprocess.SubprocessError, OSError, UnicodeError):
        print("STOP: could not read local containerd image records")
        return 1
    failed = False
    for name, ref in IMAGES.items():
        error = check(ref, listing)
        if error:
            failed = True
            print(f"FAIL {name}: {error}")
        else:
            print(f"PASS {name}: exact containerd target and CRI config match the pin")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
