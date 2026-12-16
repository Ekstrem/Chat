#!/usr/bin/env python3
"""Validate saved dig output for one NET-04 probe. Never send a DNS query."""

import argparse
from ipaddress import ip_address
import json
from pathlib import Path
import re

from render import NS

SCOPE = 'DO-P2/dig-output-only'
MAX_OUTPUT = 16 * 1024
DNS_LABEL = re.compile(r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?')


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def matching(lines, pattern, reason):
    matches = [m for line in lines if (m := re.fullmatch(pattern, line))]
    require(len(matches) == 1, reason)
    return matches[0]


def verify(text, *, service_name, service_ip, dns_ip, protocol, port=53):
    labels = service_name.rstrip('.').split('.')
    require(service_name.endswith('.') and len(service_name) <= 254 and len(labels) >= 4
            and all(DNS_LABEL.fullmatch(label) for label in labels)
            and labels[0] in ('messages', 'access', 'postgres') and labels[1:3] == [NS, 'svc'],
            'not a fully qualified pilot Service')
    service, resolver = ip_address(service_ip), ip_address(dns_ip)
    require(all(not (ip.is_multicast or ip.is_unspecified or getattr(ip, 'scope_id', None)) for ip in (service, resolver))
            and protocol in ('UDP', 'TCP') and type(port) is int and 0 < port <= 65535, 'invalid query binding')
    query_type = 'A' if service.version == 4 else 'AAAA'
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    require(not any('retrying' in line.lower() or 'truncated' in line.lower() for line in lines),
            'dig reported truncation or a retry')
    header = matching(lines, r';; ->>HEADER<<- opcode: (\w+), status: (\w+), id: ([0-9]{1,5})', 'ambiguous DNS header')
    require(header.groups()[:2] == ('QUERY', 'NOERROR') and int(header[3]) <= 65535, 'DNS reply is not NOERROR')
    flags = matching(lines, r';; flags: ([a-z ]+); QUERY: (\d+), ANSWER: (\d+), AUTHORITY: \d+, ADDITIONAL: \d+',
                     'missing or ambiguous DNS flags')
    require('qr' in flags[1].split() and 'tc' not in flags[1].split() and flags.groups()[1:] == ('1', '1'),
            'truncated or unexpected DNS record counts')
    server = matching(lines, r';; SERVER: ([^# ]+)#([0-9]{1,5})\(([^() ]+)\) \((UDP|TCP)\)',
                      'missing or ambiguous reported DNS server')
    require(ip_address(server[1]) == ip_address(server[3]) == resolver and int(server[2]) == port
            and server[4] == protocol, 'unexpected DNS server or transport')
    question = matching(lines, r';([^;\s]+)\s+IN\s+(\S+)', 'missing or ambiguous DNS question')
    require((question[1].lower(), question[2]) == (service_name, query_type), 'unexpected DNS question')
    answer, = [line for line in lines if not line.startswith(';')]
    fields = answer.split()
    require(len(fields) == 5 and fields[0].lower() == service_name and fields[1].isascii() and fields[1].isdigit()
            and fields[2:4] == ['IN', query_type] and ip_address(fields[4]) == service, 'unexpected pilot Service answer')
    return {'result': 'PASS', 'scope': SCOPE, 'serviceName': service_name, 'serviceIp': str(service),
            'dnsIp': str(resolver), 'port': port, 'transport': protocol}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path, help='stdout from one successfully executed, separately reviewed dig probe')
    parser.add_argument('--service-name', required=True)
    parser.add_argument('--service-ip', required=True)
    parser.add_argument('--dns-ip', required=True)
    parser.add_argument('--protocol', choices=('UDP', 'TCP'), required=True)
    args = parser.parse_args()
    try:
        require(all(not (ip_address(value).is_loopback or ip_address(value).is_link_local)
                    for value in (args.service_ip, args.dns_ip)), 'not pilot network addresses')
        with args.output.open('rb') as stream:
            data = stream.read(MAX_OUTPUT + 1)
        require(len(data) <= MAX_OUTPUT, 'dig output exceeds receipt limit')
        report = verify(data.decode('ascii'), service_name=args.service_name, service_ip=args.service_ip,
                        dns_ip=args.dns_ip, protocol=args.protocol)
    except (OSError, ValueError, UnicodeError):
        print(json.dumps({'result': 'STOP', 'scope': SCOPE, 'reason': 'invalid or inconclusive dig output'}))
        return 1
    print(json.dumps(report, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
