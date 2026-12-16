#!/usr/bin/env python3
"""DO-P2 machine identity: fixed local AccessControl CanWrite, no mutations."""

import argparse
import http.client
import json
import os
import re
import time
from urllib.parse import urlencode

from check_network_objects import canonical_uid
from check_sse_ready import CONTROL_PRODUCT, HOST, PRODUCT, ROLE, pilot_claims, pilot_token, unique_members
from compare_journal import REPLAY_PRODUCT
from prepare_pilot_credentials import SERVICE_TTL

PORT = 18182
MAX_JSON = 4096
SCOPE = 'DO-P2/access-canwrite-only'
REPLAY_SCOPE = 'DO-P2/access-chat-pair-canwrite-only'
SYNTHETIC_ROLE = re.compile(r'@SDD[A-Za-z0-9_-]{1,28}')
PROBE_CHECKS = (('no-token', 401, None), ('other-product-agent', 403, None),
                ('service-same-product', 200, True), ('service-cross-product', 200, False))
CHAT_CHECKS = (('chat-no-token', 401, None), ('chat-other-product-agent', 403, None),
               ('chat-service-verdict', 200, True))


def verdict_path(target_product):
    return '/access/can-write?' + urlencode(dict(
        product=PRODUCT, role=ROLE, target='@SDDRecipient@' + target_product))


def replay_verdict_path(sender, recipient):
    if not all(isinstance(role, str) and SYNTHETIC_ROLE.fullmatch(role) for role in (sender, recipient)):
        raise ValueError('Chat pair requires two synthetic @SDD roles')
    if sender.casefold() == recipient.casefold():
        raise ValueError('Chat sender and recipient must be distinct')
    return '/access/can-write?' + urlencode(dict(
        product=REPLAY_PRODUCT, role=sender, target=f'{recipient}@{REPLAY_PRODUCT}'))


def require_chat_canwrite(receipt, *, run_id, sender, recipient):
    role, separator, product = recipient.rpartition('@')
    if not separator or product != REPLAY_PRODUCT:
        raise ValueError('journal recipient is not an explicit Chat agent')
    replay_verdict_path(sender, role)
    if (receipt['result'], receipt['scope'], receipt['runId'], receipt['replayProduct'],
        receipt['senderRole'], receipt['recipient']) != ('PASS', REPLAY_SCOPE, run_id, REPLAY_PRODUCT, sender, recipient):
        raise ValueError('CanWrite receipt is for another run or Chat pair')
    checks = receipt['checks']
    expected = (*PROBE_CHECKS, *CHAT_CHECKS)
    if (not isinstance(checks, list) or len(checks) != len(expected)
            or any(not isinstance(item, dict) or item.keys() != {'check', 'status', 'allowed'}
                   or item['check'] != name or type(item['status']) is not int or item['status'] != status
                   or item['allowed'] is not allowed for item, (name, status, allowed) in zip(checks, expected))):
        raise ValueError('incomplete Chat CanWrite controls')
    required, remaining = receipt['requiredServiceSeconds'], receipt['remainingServiceSeconds']
    if type(required) is not int or type(remaining) is not int or not 1 <= required <= remaining <= SERVICE_TTL:
        raise ValueError('invalid Chat CanWrite service JWT reserve')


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


def preflight(service, control, *, min_service_seconds=1, run_id=None, chat_sender=None, chat_recipient=None,
              read=get_verdict, now=None, clock=time.time):
    start = clock() if now is None else now
    replay = any(value is not None for value in (run_id, chat_sender, chat_recipient))
    scope = REPLAY_SCOPE if replay else SCOPE
    stop = {'result': 'STOP', 'scope': scope}
    if replay:
        try:
            if not isinstance(run_id, str) or not canonical_uid(run_id):
                raise ValueError('invalid pilot run UUID')
            chat_path = replay_verdict_path(chat_sender, chat_recipient)
        except ValueError:
            return {**stop, 'reason': 'invalid synthetic Chat pair or run UUID'}
    if type(min_service_seconds) is not int or not 1 <= min_service_seconds <= SERVICE_TTL:
        return {**stop, 'reason': 'invalid remaining service JWT budget'}
    claims = pilot_claims(service, PRODUCT, start, role='@service', kind='service', ttl=SERVICE_TTL)
    if claims is None or not pilot_token(control, CONTROL_PRODUCT, start):
        return {**stop, 'reason': 'invalid or missing synthetic JWTs'}
    if claims['exp'] - start < min_service_seconds:
        return {**stop, 'reason': 'insufficient remaining service JWT lifetime'}
    expected = PROBE_CHECKS
    requests = [(None, verdict_path(PRODUCT)), (control, verdict_path(PRODUCT)),
                (service, verdict_path(PRODUCT)), (service, verdict_path(CONTROL_PRODUCT))]
    if replay:
        expected += CHAT_CHECKS
        requests += [(None, chat_path), (control, chat_path), (service, chat_path)]
    checks = []
    for (label, status_expected, allowed_expected), (token, path) in zip(expected, requests):
        try:
            status, allowed = read(path, token)
        except (OSError, ValueError, http.client.HTTPException, RecursionError):
            checks.append({'check': label, 'error': 'transport or JSON failure'})
            return {**stop, 'checks': checks}
        checks.append({'check': label, 'status': status, 'allowed': allowed if type(allowed) is bool else None})
        if status != status_expected or allowed is not allowed_expected:
            return {**stop, 'checks': checks}
    finish = clock() if now is None else now
    if finish < start or claims['exp'] - finish < min_service_seconds:
        return {**stop, 'reason': 'service JWT budget not met after HTTP checks', 'checks': checks}
    report = {'result': 'PASS', 'scope': scope, 'checks': checks, 'requiredServiceSeconds': min_service_seconds,
              'remainingServiceSeconds': int(claims['exp'] - finish)}
    if replay:
        report.update(runId=run_id, replayProduct=REPLAY_PRODUCT, senderRole=chat_sender,
                      recipient=f'{chat_recipient}@{REPLAY_PRODUCT}')
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--min-service-seconds', type=int, required=True, help='reviewed remaining pilot budget')
    parser.add_argument('--run-id', help='required with the synthetic Chat pair')
    parser.add_argument('--chat-sender', metavar='@SDD_ROLE', help='reviewed synthetic Chat sender role')
    parser.add_argument('--chat-recipient', metavar='@SDD_ROLE', help='reviewed synthetic Chat recipient role')
    args = parser.parse_args()
    result = preflight(os.environ.get('SDD_ACCESS_SERVICE_JWT'), os.environ.get('SDD_OTHER_PRODUCT_JWT'),
                        min_service_seconds=args.min_service_seconds, run_id=args.run_id,
                        chat_sender=args.chat_sender, chat_recipient=args.chat_recipient)
    print(json.dumps(result, separators=(',', ':')))
    return int(result['result'] != 'PASS')


if __name__ == '__main__':
    raise SystemExit(main())
