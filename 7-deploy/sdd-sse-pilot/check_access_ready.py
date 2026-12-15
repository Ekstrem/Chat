#!/usr/bin/env python3
"""DO-P2 machine identity: fixed local AccessControl CanWrite, no mutations."""

import http.client
import json
import os
import time
from urllib.parse import urlencode

from check_sse_ready import CONTROL_PRODUCT, HOST, PRODUCT, ROLE, pilot_token

PORT = 18182
MAX_JSON = 4096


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
            media = (r.getheader('Content-Type') or '').split(';', 1)[0].strip().lower()
            if media != 'application/json':
                return r.status, None
            payload = r.read(MAX_JSON + 1)
            if len(payload) > MAX_JSON:
                return r.status, None
            data = json.loads(payload)
            return r.status, data.get('allowed') if isinstance(data, dict) else None
    finally:
        conn.close()


def preflight(service, control, *, read=get_verdict, now=None):
    now = time.time() if now is None else now
    if not (pilot_token(service, PRODUCT, now, role='@service', kind='service', ttl=7200)
            and pilot_token(control, CONTROL_PRODUCT, now)):
        return {'result': 'STOP', 'reason': 'invalid or missing synthetic JWTs'}
    checks = []
    for label, token, scope, status_expected, allowed_expected in (
            ('no-token', None, PRODUCT, 401, None),
            ('other-product-agent', control, PRODUCT, 403, None),
            ('service-same-product', service, PRODUCT, 200, True),
            ('service-cross-product', service, CONTROL_PRODUCT, 200, False)):
        try:
            status, allowed = read(verdict_path(scope), token)
        except (OSError, ValueError, http.client.HTTPException):
            checks.append({'check': label, 'error': 'transport or JSON failure'})
            return {'result': 'STOP', 'checks': checks}
        checks.append({'check': label, 'status': status, 'allowed': allowed if type(allowed) is bool else None})
        if status != status_expected or allowed is not allowed_expected:
            return {'result': 'STOP', 'checks': checks}
    return {'result': 'PASS', 'checks': checks}


def main():
    result = preflight(os.environ.get('SDD_ACCESS_SERVICE_JWT'), os.environ.get('SDD_OTHER_PRODUCT_JWT'))
    print(json.dumps(result, separators=(',', ':')))
    return int(result['result'] != 'PASS')


if __name__ == '__main__':
    raise SystemExit(main())
