#!/usr/bin/env python3
"""Opt-in dig regression; only a disposable synthetic loopback DNS server."""

import argparse
from pathlib import Path
import socketserver
import struct
import subprocess
import threading

from check_dns_reply import verify

NAME = 'messages.chat-sdd-pilot.svc.cluster.local.'
HOST = '127.0.0.1'
ADDRESS = '192.0.2.7'


def encoded_question():
    labels = [piece.encode('ascii') for piece in NAME.rstrip('.').split('.')]
    return b''.join(bytes([len(label)]) + label for label in labels) + b'\x00' + struct.pack('!HH', 1, 1)


def response(request, truncate):
    q = encoded_question()
    if len(request) < 12 + len(q) or request[12:12 + len(q)] != q:
        raise ValueError('unexpected DNS fixture question')
    txid, flags, questions = struct.unpack_from('!HHH', request)
    if questions != 1 or flags & 0x8000:
        raise ValueError('not a single DNS request')
    reply_flags = (flags & 0x0100) | 0x8080 | (0x0200 if truncate else 0)
    head = struct.pack('!HHHHHH', txid, reply_flags, 1, int(not truncate), 0, 0)
    answer = b'' if truncate else b'\xc0\x0c' + struct.pack('!HHIH', 1, 1, 1, 4) + bytes([192, 0, 2, 7])
    return head + q + answer


def exercise(dig):
    controls = {'truncate': False}
    seen = []

    class Udp(socketserver.BaseRequestHandler):
        def handle(self):
            data, sock = self.request
            seen.append('UDP')
            sock.sendto(response(data, controls['truncate']), self.client_address)

    class Tcp(socketserver.StreamRequestHandler):
        def handle(self):
            self.connection.settimeout(3)
            (length,) = struct.unpack('!H', self.rfile.read(2))
            seen.append('TCP')
            reply = response(self.rfile.read(length), False)
            self.wfile.write(struct.pack('!H', len(reply)) + reply)

    with socketserver.TCPServer((HOST, 0), Tcp) as tcp, socketserver.UDPServer(tcp.server_address, Udp) as udp:
        threads = [threading.Thread(target=server.serve_forever, kwargs={'poll_interval': 0.05}, daemon=True)
                   for server in (tcp, udp)]
        for thread in threads:
            thread.start()
        try:
            def lookup(transport):
                cmd = [str(dig), '-r', '@' + HOST, '-p', str(tcp.server_address[1]), '-q', NAME, '-t', 'A',
                       '+noall', '+comments', '+question', '+answer', '+stats', '+tries=1', '+time=2', *transport]
                return subprocess.run(cmd, check=True, capture_output=True, text=True, timeout=5).stdout

            def validate(output, protocol, expected):
                try:
                    result = verify(output, service_name=NAME, service_ip=ADDRESS, dns_ip=HOST, protocol=protocol,
                                    port=tcp.server_address[1])
                except ValueError:
                    assert not expected, 'valid fixture was rejected'
                else:
                    assert expected and result['transport'] == protocol, 'invalid fixture was accepted'

            udp_result = lookup(('+notcp', '+ignore'))
            assert seen == ['UDP'] and 'status: NOERROR' in udp_result and ADDRESS in udp_result
            validate(udp_result, 'UDP', True)
            seen.clear()
            tcp_result = lookup(('+tcp',))
            assert seen == ['TCP'] and 'status: NOERROR' in tcp_result and ADDRESS in tcp_result
            validate(tcp_result, 'TCP', True)
            controls['truncate'] = True
            seen.clear()
            truncated = lookup(('+notcp', '+ignore'))
            assert seen == ['UDP'] and ' tc ' in truncated and ADDRESS not in truncated
            validate(truncated, 'UDP', False)
            # Positive fallback control proves the fake TCP endpoint was able to answer.
            seen.clear()
            fallback = lookup(('+notcp', '+noignore'))
            assert seen == ['UDP', 'TCP'] and ADDRESS in fallback
            validate(fallback, 'UDP', False)
        finally:
            for server in (tcp, udp):
                server.shutdown()
            for thread in threads:
                thread.join(2)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dig', required=True, type=Path, help='trusted local dig executable')
    args = parser.parse_args()
    if not __debug__:
        parser.error('run the fixture with assertions enabled')
    exercise(args.dig.resolve(strict=True))
    print('PASS: separate UDP/TCP, truncated UDP never counted via fallback; synthetic loopback only')


if __name__ == '__main__':
    main()
