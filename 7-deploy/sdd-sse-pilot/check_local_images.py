#!/usr/bin/env python3
"""Read-only preflight on the pilot ARM64 node; never pull, import or run."""

import json
import subprocess
import sys

from render import IMAGES

CTR = ("sudo", "-n", "k3s", "ctr", "-n", "k8s.io", "content", "get")
CRI = ("sudo", "-n", "k3s", "crictl", "inspecti")


def load(*command):
    result = subprocess.run(command, capture_output=True, check=True, timeout=15)
    return json.loads(result.stdout)


def check(ref, read=load):
    # Check the immutable platform manifest, not the digest of a tag's index.
    digest = ref.rsplit("@", 1)[1]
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
    failed = False
    for name, ref in IMAGES.items():
        error = check(ref)
        if error:
            failed = True
            print(f"FAIL {name}: {error}")
        else:
            print(f"PASS {name}: CRI image ID matches pinned manifest config")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
