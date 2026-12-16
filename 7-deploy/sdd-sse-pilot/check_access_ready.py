#!/usr/bin/env python3
"""DO-P2 machine identity: fixed local AccessControl CanWrite, no mutations."""

import argparse
import http.client
import json
import os
import time
from urllib.parse import urlencode

from check_sse_ready import CONTROL_PRODUCT, HOST, PRODUCT, ROLE, pilot_claims, pilot_token, unique_members
from prepare_pilot_credentials import SERVICE_TTL

PORT = 18182
MAX_JSON = 4096
SCOPE = 'DO-P2/access-canwrite-only'


def verdict_path(target_product):
    return '/access/can-write?' + urlencode(dict(
        product=PRODUCT, role=ROLE, target='@SDDRecipient@' + target_product))


def get_verdict(path, token, *, port=PORT):
    headers = {'Accept': 'application/json', 'Connection': 'close'}
    if token:
        headers['Authorization'] = 'Bearer ' + token
    conn = http.client.HTTPConnection(HOST, port, timeout=5)
    try:
        conn.request('GET', path, headers=headers)
        with conn.getresponse() as r:
            if r.status != 200:
                return r.status, None
            types = r.headers.get_all('Content-Type', [])
            if (len(types) != 1 or ',' in types[0]
                    or types[0].split(';', 1)[0].strip().lower() != 'application/json'):
                return r.status, None
            payload = r.read(MAX_JSON + 1)
            if len(payload) > MAX_JSON:
                return r.status, None
            data = json.loads(payload.decode('utf-8'), object_pairs_hook=unique_members)
            return r.status, data.get('allowed') if isinstance(data, dict) else None
    finally:
        conn.close()


def preflight(service, control, *, min_service_seconds=1, read=get_verdict, now=None, clock=time.time):
    start = clock() if now is None else now
    stop = {'result': 'STOP', 'scope': SCOPE}
    if type(min_service_seconds) is not int or not 1 <= min_service_seconds <= SERVICE_TTL:
        return {**stop, 'reason': 'invalid remaining service JWT budget'}
    claims = pilot_claims(service, PRODUCT, start, role='@service', kind='service', ttl=SERVICE_TTL)
    if claims is None or not pilot_token(control, CONTROL_PRODUCT, start):
        return {**stop, 'reason': 'invalid or missing synthetic JWTs'}
    if claims['exp'] - start < min_service_seconds:
        return {**stop, 'reason': 'insufficient remaining service JWT lifetime'}
    checks = []
    for label, token, scope, status_expected, allowed_expected in (
            ('no-token', None, PRODUCT, 401, None),
            ('other-product-agent', control, PRODUCT, 403, None),
            ('service-same-product', service, PRODUCT, 200, True),
            ('service-cross-product', service, CONTROL_PRODUCT, 200, False)):
        try:
            status, allowed = read(verdict_path(scope), token)
        except (OSError, ValueError, http.client.HTTPException, RecursionError):
            checks.append({'check': label, 'error': 'transport or JSON failure'})
            return {**stop, 'checks': checks}
        checks.append({'check': label, 'status': status, 'allowed': allowed if type(allowed) is bool else None})
        if status != status_expected or allowed is not allowed_expected:
            return {**stop, 'checks': checks}
    finish = clock() if now is None else now
    if finish < start or claims['exp'] - finish < min_service_seconds:
        return {**stop, 'reason': 'service JWT budget not met after HTTP checks', 'checks': checks}
    return {'result': 'PASS', 'scope': SCOPE, 'checks': checks, 'requiredServiceSeconds': min_service_seconds,
            'remainingServiceSeconds': int(claims['exp'] - finish)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--min-service-seconds', type=int, required=True, help='reviewed remaining pilot budget')
    args = parser.parse_args()
    result = preflight(os.environ.get('SDD_ACCESS_SERVICE_JWT'), os.environ.get('SDD_OTHER_PRODUCT_JWT'),
                       min_service_seconds=args.min_service_seconds)
    print(json.dumps(result, separators=(',', ':')))
    return int(result['result'] != 'PASS')


if __name__ == '__main__':
    raise SystemExit(main())
