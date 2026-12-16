"""Offline AR-002 counterexample for the shipped TPS selector, not a PromQL engine."""

import json
import re
from pathlib import Path


def main():
    root = Path(__file__).resolve().parents[2]
    path = root / '7-deploy/monitoring/dashboards/chat-microservice-overview.json'
    dashboard = json.loads(path.read_text(encoding='utf-8-sig'))
    (expr,) = [t['expr'] for p in dashboard['panels'] for t in p.get('targets', [])
               if t.get('legendFormat') == 'TPS']
    # Refuse to model an unfamiliar expression. Only check series membership,
    # not rate(), time ranges, scrape success or actual dashboard rendering.
    metric = 'http_server_request_duration_seconds_count'
    m = re.fullmatch(r'sum\(rate\(' + metric + r'\{([^{}]+)\}\[5m\]\)\) or vector\(0\)', expr)
    if not m:
        raise ValueError('TPS expression changed; review oracle')
    filters = []
    for token in m[1].split(','):
        part = re.fullmatch(r'\s*(\w+)(=~|=)"([^"\\]*)"\s*', token)
        if not part:
            raise ValueError(f'Unsupported matcher: {token}')
        filters.append(part.groups())

    def selected(rows, service):
        values = {'$service': service, '$env': 'dev', '$pod': 'rust-0'}
        def matches(row, label, op, value):
            value = values.get(value, value)
            if '$' in value:
                raise ValueError('Unexpected template variable')
            actual = row.get(label, '')
            return actual == value if op == '=' else re.fullmatch(value, actual) is not None
        return [r['pod'] for r in rows if all(matches(r, *f) for f in filters)]

    base = dict(product='chat', env='dev', service='messages', http_route='messages/send',
                http_request_method='POST', http_response_status_code='200')
    dotnet, rust = dict(base, pod='dotnet-0'), dict(base, pod='rust-0')
    checks = [
        ('dotnet only, shared service', [dotnet], 'messages', ['dotnet-0']),
        ('both pods, shared service', [dotnet, rust], 'messages', ['dotnet-0', 'rust-0']),
        ('rust-only service selector', [dotnet, dict(rust, service='messages-rust')],
         'messages-rust', ['rust-0']),
        ('rust absent, rust-only service selector', [dotnet], 'messages-rust', []),
    ]
    for name, rows, service, expected in checks:
        actual = selected(rows, service)
        if actual != expected:
            raise AssertionError(f'{name}: got {actual}, expected {expected}')
        print(f'{name}: {actual}')


if __name__ == '__main__':
    main()
