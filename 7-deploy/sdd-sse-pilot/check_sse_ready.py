#!/usr/bin/env python3
"""DO-P2 HTTP readiness only: fixed isolated loopback forward, no send or replay."""

import argparse
import base64
from datetime import datetime, timezone
import hashlib
import http.client
from ipaddress import ip_address
import json
import os
from pathlib import Path
import re
import socket
import sys
from threading import Event, Timer
import time

from check_messages_endpoint import matches_image_id
from check_network_objects import canonical_uid, validate_receipt as validate_network
from pilot_time import observed_utc
from render import IMAGES, NS

HOST = "127.0.0.1"
PORT = 18180
PRODUCT = "SddReplayPilot"
CONTROL_PRODUCT = "SddReplayControl"
ROLE = "@SDDProbe"
STREAM = "/notifications/stream?product=" + PRODUCT
MAX_ISSUER_CLOCK_AHEAD_SECONDS = 5
MAX_ADMISSION_SECONDS = 45  # Four request budgets total 40 s, plus observation overhead.
TOKEN_EXPIRY_MARGIN_SECONDS = 5
ADMISSION_TIME_PROFILE = 'monotonic-jwt-reserve-v1'
MICROSECONDS_PER_SECOND = 1_000_000
MAX_RECHECK_SECONDS = 30
PILOT_HEADER = {"alg": "HS256", "typ": "JWT"}
PILOT_CLAIMS = {"iss", "aud", "product", "role", "kind", "iat", "exp"}
OBSERVED_SCOPE = 'DO-P2/sse-headers-observation-only'
SCOPE = 'DO-P2/sse-admission-only'
CHECKS = [{'check': 'health', 'status': 200}, {'check': 'no-token', 'status': 401},
          {'check': 'other-product', 'status': 403}, {'check': 'own-product', 'status': 200, 'eventStream': True}]
ENDPOINT_FIELDS = ('phase', 'deploymentUid', 'generation', 'podUid', 'pod', 'podIp', 'imageRef', 'imageID', 'port')


def canonical_segment(part):
    raw = base64.urlsafe_b64decode(part + "=" * (-len(part) % 4))
    if base64.urlsafe_b64encode(raw).decode("ascii").rstrip("=") != part:
        raise ValueError("noncanonical base64url")
    return raw


def unique_members(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("duplicate JSON member")
        result[key] = value
    return result


def pilot_claims(token, product, now, *, role=ROLE, kind="agent", ttl=900):
    # This is a local misuse guard, not signature verification. The server
    # validates the signature. Do not send unknown or operational identities.
    if not token or len(token) > 4096 or not re.fullmatch(r"[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+){2}", token):
        return None
    try:
        header_bytes, payload_bytes, signature = (canonical_segment(part) for part in token.split("."))
        header = json.loads(header_bytes.decode("utf-8"), object_pairs_hook=unique_members)
        payload = json.loads(payload_bytes.decode("utf-8"), object_pairs_hook=unique_members)
    except (ValueError, RecursionError):
        return None
    if header != PILOT_HEADER or len(signature) != 32 or not isinstance(payload, dict) or payload.keys() != PILOT_CLAIMS:
        return None
    issued, exp = payload.get("iat"), payload.get("exp")
    valid = (payload.get("iss") == payload.get("aud") == "chat"
             and payload.get("product") == product and payload.get("role") == role
             and payload.get("kind") == kind and type(issued) is int and type(exp) is int
             and 0 < issued <= now + MAX_ISSUER_CLOCK_AHEAD_SECONDS
             and 0 < exp - issued <= ttl and now < exp)
    return payload if valid else None


def pilot_token(token, product, now, *, role=ROLE, kind="agent", ttl=900):
    return pilot_claims(token, product, now, role=role, kind=kind, ttl=ttl) is not None


def headers_only(path, token, timeout, *, port=PORT):
    headers = {"Accept": "text/event-stream", "Connection": "close"}
    if token:
        headers["Authorization"] = "Bearer " + token
    # No redirect following or proxy lookup; status and media type only.
    conn = http.client.HTTPConnection(HOST, port, timeout=timeout)
    deadline = time.monotonic() + timeout
    timer = None
    expired = Event()
    try:
        conn.connect()
        sock = conn.sock
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError('HTTP header deadline exceeded during connect')
        sock.settimeout(remaining)

        def interrupt_read():
            # A socket timeout alone is per operation: partial headers can keep
            # resetting it. Shutdown also interrupts http.client's file reader.
            expired.set()
            try:
                sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass  # The connection may already have closed.

        timer = Timer(remaining, interrupt_read)
        timer.daemon = True
        timer.start()
        conn.request("GET", path, headers=headers)
        with conn.getresponse() as r:
            if expired.is_set() or time.monotonic() >= deadline:
                raise TimeoutError('HTTP header deadline exceeded')
            content_types = r.headers.get_all("Content-Type", [])
            # A combined header can hide a second type after charset=... .
            # Require one unambiguous media type for the positive SSE check.
            media = (content_types[0].split(";", 1)[0].strip().lower()
                      if len(content_types) == 1 and ',' not in content_types[0] else "")
            return r.status, media
    except (OSError, http.client.HTTPException) as exc:
        # Windows can report an aborted connection instead of EOF when the
        # watchdog interrupts recv. Both are a deadline failure in this case.
        if expired.is_set() or time.monotonic() >= deadline:
            raise TimeoutError('HTTP header deadline exceeded') from exc
        raise
    finally:
        if timer is not None:
            timer.cancel()
        conn.close()


def preflight(own, control, *, read=headers_only, now=None, token_clock=time.time, elapsed_clock=time.monotonic):
    utc_seconds = token_clock if now is None else lambda: now
    origin = elapsed_clock()
    begin = utc_seconds()
    claims = {'own-product': pilot_claims(own, PRODUCT, begin),
              'other-product': pilot_claims(control, CONTROL_PRODUCT, begin)}
    if any(value is None for value in claims.values()):
        return {"result": "STOP", "reason": "invalid or missing short-lived synthetic probe tokens"}
    if any(value['exp'] - begin < MAX_ADMISSION_SECONDS + TOKEN_EXPIRY_MARGIN_SECONDS for value in claims.values()):
        return {"result": "STOP", "reason": "insufficient synthetic JWT reserve for the admission window"}
    utc_origin = begin

    def conservative_utc(elapsed):
        # A wall-clock correction must not give a previously observed JWT more remaining time.
        nonlocal utc_origin
        utc_origin = max(utc_origin, utc_seconds() - elapsed)
        return utc_origin + elapsed

    checks = []
    for label, path, token, timeout, expect in (
            ("health", "/hc", None, 5, 200),
            ("no-token", STREAM, None, 5, 401),
            ("other-product", STREAM, control, 5, 403),
            ("own-product", STREAM, own, 25, 200)):
        elapsed = elapsed_clock() - origin
        if not 0 <= elapsed < MAX_ADMISSION_SECONDS:
            checks.append({"check": label, "error": "overall SSE admission deadline exceeded before request"})
            return {"result": "STOP", "checks": checks}
        budget = min(timeout, MAX_ADMISSION_SECONDS - elapsed)
        exp = claims[label]['exp'] if token else None
        if exp is not None and exp - conservative_utc(elapsed) <= budget + TOKEN_EXPIRY_MARGIN_SECONDS:
            checks.append({"check": label, "error": "insufficient synthetic JWT reserve before request"})
            return {"result": "STOP", "checks": checks}
        try:
            status, media = read(path, token, budget)
        except (OSError, ValueError, http.client.HTTPException):
            checks.append({"check": label, "error": "transport or header failure"})
            return {"result": "STOP", "checks": checks}
        elapsed = elapsed_clock() - origin
        if not 0 <= elapsed < MAX_ADMISSION_SECONDS:
            checks.append({"check": label, "error": "overall SSE admission deadline exceeded before headers"})
            return {"result": "STOP", "checks": checks}
        if exp is not None and exp - conservative_utc(elapsed) <= TOKEN_EXPIRY_MARGIN_SECONDS:
            checks.append({"check": label, "error": "synthetic JWT reserve exhausted before headers"})
            return {"result": "STOP", "checks": checks}
        entry = {"check": label, "status": status}
        checks.append(entry)
        if label == "own-product":
            entry["eventStream"] = media == "text/event-stream"
        if status != expect or (label == "own-product" and not entry["eventStream"]):
            return {"result": "STOP", "checks": checks}
    return {"result": "PASS", "checks": checks,
            "timing": {"profile": ADMISSION_TIME_PROFILE, "elapsedUs": int(elapsed * MICROSECONDS_PER_SECOND)}}


def endpoint_identity(endpoint, phase):
    if (phase not in ('rust', 'dotnet') or (endpoint['result'], endpoint['phase'], endpoint['namespace'],
                                           endpoint['imageRef'], endpoint['port'])
            != ('PASS', phase, NS, IMAGES[phase], 8080) or not matches_image_id(phase, endpoint['imageID'])
            or type(endpoint['generation']) is not int or endpoint['generation'] <= 0
             or not all(isinstance(endpoint[k], str) and endpoint[k] for k in ('deploymentUid', 'podUid', 'pod', 'podIp'))):
        raise ValueError('invalid ready Messages endpoint')
    ip = ip_address(endpoint['podIp'])
    if ip.is_loopback or ip.is_unspecified or ip.is_multicast or ip.is_link_local or getattr(ip, 'scope_id', None):
        raise ValueError('invalid pilot Messages pod IP')
    return {key: endpoint[key] for key in ENDPOINT_FIELDS}


def utc_now():
    return datetime.now(timezone.utc).isoformat()


def network_binding(network):
    data = json.dumps(network, sort_keys=True, separators=(',', ':'), allow_nan=False).encode('ascii')
    return {'observedAt': network['observedAt'], 'sha256': hashlib.sha256(data).hexdigest()}


def admission(endpoint, phase, run_id, namespace_uid, own, control, *, network, read=headers_only, now=None, clock=utc_now):
    if not canonical_uid(run_id) or not canonical_uid(namespace_uid):
        raise ValueError('invalid pilot run or namespace UID')
    identity = endpoint_identity(endpoint, phase)
    start = clock()
    start_time = observed_utc(start)
    if start_time < observed_utc(endpoint['observedAt']):
        raise ValueError('admission starts before confirmed endpoint readiness')
    network_time = validate_network(network, phase=phase, run_id=run_id, namespace_uid=namespace_uid)
    if not observed_utc(endpoint['observedAt']) <= network_time <= start_time:
        raise ValueError('phase network capture must follow readiness and precede SSE admission')
    binding = network_binding(network)
    result = preflight(own, control, read=read, now=now)
    finish = clock()
    if not 0 <= (observed_utc(finish)-start_time).total_seconds() <= MAX_ADMISSION_SECONDS:
        raise ValueError('invalid admission duration')
    return {**result, **identity, 'scope': OBSERVED_SCOPE, 'runId': run_id, 'namespaceUid': namespace_uid,
             'endpointObservedAt': endpoint['observedAt'], 'startedAt': start, 'finishedAt': finish,
             'networkWitness': binding}


def header_interval(receipt, *, scope, phase, run_id, namespace_uid, deployment_uid, generation, pod_uid):
    if ((receipt['result'], receipt['scope'], receipt['runId'], receipt['namespaceUid'], receipt['phase'],
         receipt['deploymentUid'], receipt['generation'], receipt['podUid'], receipt['imageRef'], receipt['port'])
             != ('PASS', scope, run_id, namespace_uid, phase, deployment_uid, generation, pod_uid, IMAGES[phase], 8080)
            or type(receipt['generation']) is not int or not matches_image_id(phase, receipt['imageID'])
            or receipt['checks'] != CHECKS or receipt['checks'][-1]['eventStream'] is not True):
        raise ValueError('admission receipt is for another endpoint or not a complete PASS')
    timing = receipt.get('timing')
    if (not isinstance(timing, dict) or timing.keys() != {'profile', 'elapsedUs'}
            or timing['profile'] != ADMISSION_TIME_PROFILE or type(timing['elapsedUs']) is not int
            or not 0 <= timing['elapsedUs'] < MAX_ADMISSION_SECONDS * MICROSECONDS_PER_SECOND):
        raise ValueError('admission receipt lacks current monotonic timing evidence')
    start, finish = observed_utc(receipt['startedAt']), observed_utc(receipt['finishedAt'])
    if (observed_utc(receipt['endpointObservedAt']) > start
             or not 0 <= (finish-start).total_seconds() <= MAX_ADMISSION_SECONDS):
        raise ValueError('invalid admission interval or duration')
    binding = receipt.get('networkWitness')
    if (not isinstance(binding, dict) or binding.keys() != {'observedAt', 'sha256'}
            or not isinstance(binding['sha256'], str) or not re.fullmatch(r'[0-9a-f]{64}', binding['sha256'])
            or not observed_utc(receipt['endpointObservedAt']) <= observed_utc(binding['observedAt']) <= start):
        raise ValueError('admission receipt lacks current phase network evidence')
    return start, finish


def checked_recheck_time(finish, value):
    rechecked = observed_utc(value)
    if not 0 <= (rechecked - finish).total_seconds() <= MAX_RECHECK_SECONDS:
        raise ValueError('endpoint recheck did not follow the probe within its budget')
    return rechecked


def confirm_admission(observed, endpoint, phase, run_id, namespace_uid, *, network):
    if not canonical_uid(run_id) or not canonical_uid(namespace_uid):
        raise ValueError('invalid pilot run or namespace UID')
    identity = endpoint_identity(endpoint, phase)
    _, finish = header_interval(observed, scope=OBSERVED_SCOPE, phase=phase, run_id=run_id,
                                namespace_uid=namespace_uid, deployment_uid=identity['deploymentUid'],
                                generation=identity['generation'], pod_uid=identity['podUid'])
    if any(observed[k] != expected for k, expected in identity.items()):
        raise ValueError('endpoint identity changed after the probe')
    checked_recheck_time(finish, endpoint['observedAt'])
    validate_network(network, phase=phase, run_id=run_id, namespace_uid=namespace_uid)
    binding = network_binding(network)
    if binding != observed['networkWitness']:
        raise ValueError('network receipt differs from the one used before SSE admission')
    return {**identity, 'result': 'PASS', 'scope': SCOPE, 'runId': run_id, 'namespaceUid': namespace_uid,
             'checks': observed['checks'], 'endpointObservedAt': observed['endpointObservedAt'],
             'startedAt': observed['startedAt'], 'finishedAt': observed['finishedAt'],
             'endpointRecheckedAt': endpoint['observedAt'], 'timing': dict(observed['timing']),
             'networkWitness': binding}


def check_admission(receipt, *, phase, run_id, namespace_uid, deployment_uid, generation, pod_uid):
    start, finish = header_interval(receipt, scope=SCOPE, phase=phase, run_id=run_id, namespace_uid=namespace_uid,
                                    deployment_uid=deployment_uid, generation=generation, pod_uid=pod_uid)
    if 'endpointRecheckedAt' not in receipt or not receipt.get('pod') or not receipt.get('podIp'):
        raise ValueError('endpoint recheck evidence is missing')
    return start, checked_recheck_time(finish, receipt['endpointRecheckedAt'])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('phase', choices=('rust', 'dotnet'))
    parser.add_argument('endpoint', type=Path)
    parser.add_argument('--run-id', required=True)
    parser.add_argument('--namespace-uid', required=True)
    parser.add_argument('--confirm-after', type=Path, metavar='HEADERS_JSON',
                        help='offline: confirm earlier headers using a fresh ready endpoint snapshot')
    parser.add_argument('--network-receipt', type=Path, metavar='PHASE_NETWORK_JSON', required=True,
                        help='checked inventory for this run and phase; reuse it during offline confirmation')
    args = parser.parse_args()
    try:
        endpoint = json.loads(args.endpoint.read_text(encoding='utf-8-sig'))
        network = json.loads(args.network_receipt.read_text(encoding='utf-8-sig'), object_pairs_hook=unique_members)
        if args.confirm_after:
            observed = json.loads(args.confirm_after.read_text(encoding='utf-8-sig'))
            result = confirm_admission(observed, endpoint, args.phase, args.run_id, args.namespace_uid, network=network)
        else:
            result = admission(endpoint, args.phase, args.run_id, args.namespace_uid,
                               os.environ.get('SDD_PROBE_JWT'), os.environ.get('SDD_OTHER_PRODUCT_JWT'), network=network)
    except (OSError, KeyError, TypeError, ValueError, AttributeError, RecursionError):
        result = {'result': 'STOP', 'scope': SCOPE, 'reason': 'invalid endpoint or admission observation'}
    print(json.dumps(result, separators=(",", ":")))
    return int(result["result"] != "PASS")


if __name__ == "__main__":
    sys.exit(main())
