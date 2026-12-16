#!/usr/bin/env python3
"""Read-only arithmetic planning check, not an import or namespace operation."""

import argparse
import json
import os
from pathlib import Path
import socket
import subprocess

from render import NODE

ARCHIVE_BYTES = 394_967_225
CONTAINERD_BYTES = 737_806_949 + 1_161_953_280
PVC_BYTES = 2 * 1024**3
DISK_TYPES = {'ext4', 'xfs'}  # Conservative pilot scope: never accept tmpfs or overlay.


def inspect(path):
    st = path.stat()
    fs = os.statvfs(path)
    fmt = subprocess.check_output(['findmnt', '-n', '-T', str(path), '-o', 'FSTYPE'],
                                  text=True, timeout=5).strip()
    return {'device': st.st_dev, 'filesystem': fmt,
            'availableBytes': fs.f_bavail * fs.f_frsize, 'availableInodes': fs.f_favail}


def capacity(host, paths, staging_bytes, headroom_bytes, *, sample=inspect):
    report = {'scope': 'DO-168/staging-capacity-estimate-only', 'result': 'STOP'}
    if host != NODE:
        return {**report, 'reason': 'not the designated pilot node'}
    if (type(staging_bytes) is not int or staging_bytes < ARCHIVE_BYTES
            or type(headroom_bytes) is not int or headroom_bytes <= 0):
        return {**report, 'reason': 'insufficient archive budget or missing headroom'}
    budgets = {'staging': staging_bytes, 'containerd': CONTAINERD_BYTES, 'localPath': PVC_BYTES}
    locations, groups = {}, {}
    canonical = {}
    for name in budgets:
        try:
            path = paths[name].resolve(strict=True)
            if not paths[name].is_absolute() or not path.is_dir():
                raise ValueError('not an absolute existing directory')
            canonical[name] = path
            facts = sample(path)
            fmt = facts['filesystem']
            if fmt not in DISK_TYPES:
                locations[name] = {'result': 'STOP', 'reason': 'tmpfs is not disk capacity' if fmt == 'tmpfs'
                                   else 'filesystem not in ext4/xfs pilot scope'}
                continue
            if (type(facts['availableBytes']) is not int or facts['availableBytes'] < 0
                    or type(facts['availableInodes']) is not int or facts['availableInodes'] <= 0):
                raise ValueError('no usable free space or inode count')
        except PermissionError:
            locations[name] = {'result': 'NOT VERIFIED', 'reason': 'permission denied'}
            continue
        except (OSError, ValueError, RuntimeError, subprocess.SubprocessError):
            locations[name] = {'result': 'NOT VERIFIED', 'reason': 'could not measure existing directory'}
            continue
        locations[name] = {'result': 'MEASURED', 'filesystem': fmt, 'availableBytes': facts['availableBytes'],
                           'availableInodes': facts['availableInodes']}
        groups.setdefault(facts['device'], []).append(name)

    for role, path in canonical.items():
        if any(other != role and (other_path == path or other_path in path.parents or path in other_path.parents)
               for other, other_path in canonical.items()):
            locations[role] = {'result': 'STOP', 'reason': 'directory overlaps another pilot filesystem role'}

    checks = []
    for group in groups.values():
        if any(locations[name]['result'] != 'MEASURED' for name in group):
            continue
        required = sum(budgets[name] for name in group) + headroom_bytes
        available = min(locations[name]['availableBytes'] for name in group)
        checks.append({'roles': group, 'requiredBytes': required, 'availableBytes': available,
                       'result': 'PASS' if available >= required else 'STOP'})
    if (all(x['result'] == 'MEASURED' for x in locations.values())
            and all(x['result'] == 'PASS' for x in checks)):
        report['result'] = 'PASS'
    return {**report, 'node': NODE, 'locations': locations, 'filesystems': checks}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--staging', type=Path, required=True)
    p.add_argument('--containerd', type=Path, required=True)
    p.add_argument('--local-path', type=Path, required=True)
    p.add_argument('--staging-bytes', type=int, required=True)
    p.add_argument('--headroom-bytes', type=int, required=True)
    a = p.parse_args()
    result = capacity(socket.gethostname(), {'staging': a.staging, 'containerd': a.containerd,
                                            'localPath': a.local_path}, a.staging_bytes, a.headroom_bytes)
    print(json.dumps(result, separators=(',', ':')))
    return int(result['result'] != 'PASS')


if __name__ == '__main__':
    raise SystemExit(main())
