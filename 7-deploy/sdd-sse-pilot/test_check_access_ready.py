import json
from http.server import BaseHTTPRequestHandler, HTTPServer
import threading
import unittest
from urllib.parse import parse_qs, urlsplit

import check_access_ready as access
from test_check_sse_ready import encoded, fixture


class TestAccessReadiness(unittest.TestCase):
    service = fixture(access.PRODUCT, role='@service', kind='service', exp=4600)
    control = fixture(access.CONTROL_PRODUCT)
    pair = {'run_id': '00000000-0000-0000-0000-000000000022',
            'chat_sender': '@SDDSyntheticSender', 'chat_recipient': '@SDDSyntheticRecipient'}

    def test_scope_and_machine_kind_before_network(self):
        for token in (None, fixture(access.PRODUCT), fixture('Chat', role='@service', kind='service')):
            result = access.preflight(token, self.control, now=1000, read=lambda *_: self.fail('unexpected request'))
            self.assertEqual(result['result'], 'STOP')

    def test_requires_pilot_jwt_profile_for_either_token(self):
        def unexpected_header(token):
            return encoded(b'{"alg":"HS256","typ":"JWT","kid":"not-the-pilot-issuer"}') + '.' + token.split('.', 1)[1]

        for service, control in ((unexpected_header(self.service), self.control),
                                 (self.service, unexpected_header(self.control))):
            result = access.preflight(service, control, now=1000, read=lambda *_: self.fail('unexpected request'))
            self.assertEqual(result['result'], 'STOP')

    def test_wrong_anonymous_status_stops_without_sending_tokens(self):
        seen = []

        def fake(path, token):
            seen.append(token)
            return 200, True

        self.assertEqual(access.preflight(self.service, self.control, now=1000, read=fake)['result'], 'STOP')
        self.assertEqual(seen, [None])

    def test_short_service_lifetime_stops_before_any_request(self):
        for seconds in (3601, 0, True, 7201):
            got = access.preflight(self.service, self.control, min_service_seconds=seconds, now=1000,
                                   read=lambda *_: self.fail('unexpected request'))
            self.assertEqual(got['result'], 'STOP')

    def test_lifetime_checked_again_after_requests_and_clock_jump_stops(self):
        for end, outcome in ((1000, 'PASS'), (1000.25, 'STOP'), (999, 'STOP')):
            with self.subTest(end=end):
                times = iter((1000, end))
                replies = iter(((401, None), (403, None), (200, True), (200, False)))
                got = access.preflight(self.service, self.control, min_service_seconds=3600,
                                       clock=lambda: next(times), read=lambda *_: next(replies))
                self.assertEqual(got['result'], outcome)
                if outcome == 'PASS':
                    self.assertEqual((got['remainingServiceSeconds'],got['requiredServiceSeconds']), (3600,3600))
                else:
                    self.assertEqual(len(got['checks']), 4)

    def test_rejects_non_boolean_and_unexpected_allow(self):
        for verdict in ((200, 'true'), (200, 1), (200, None)):
            replies = iter([(401, None), (403, None), verdict])
            self.assertEqual(access.preflight(self.service, self.control, now=1000,
                                              read=lambda *_: next(replies))['result'], 'STOP')
        replies = iter([(401, None), (403, None), (200, True), (200, True)])
        self.assertEqual(access.preflight(self.service, self.control, now=1000,
                                          read=lambda *_: next(replies))['result'], 'STOP')

    def test_chat_mode_rejects_missing_or_unsuitable_pair_before_http(self):
        for field, value in (('run_id', None), ('run_id', 'not-a-uuid'), ('chat_sender', '@LM'),
                             ('chat_recipient', None), ('chat_recipient', '@SDDTarget@Chat'),
                             ('chat_recipient', '@SDDTarget&product=Other'),
                             ('chat_recipient', '@SDDsyntheticsender')):
            with self.subTest(field=field, value=value):
                result = access.preflight(self.service, self.control, now=1000,
                                          read=lambda *_: self.fail('unexpected request'),
                                          **dict(self.pair, **{field: value}))
                self.assertEqual((result['result'], result['scope']), ('STOP', access.REPLAY_SCOPE))

    def test_probe_pass_cannot_stand_in_for_chat_canwrite(self):
        for final, expected in (((200, True), 'PASS'), ((200, False), 'STOP'), ((403, None), 'STOP'),
                                ((200, 'true'), 'STOP')):
            replies = iter(((401, None), (403, None), (200, True), (200, False),
                            (401, None), (403, None), final))
            calls = []

            def read(path, token):
                calls.append((path, token))
                return next(replies)

            result = access.preflight(self.service, self.control, now=1000, read=read, **self.pair)
            self.assertEqual((result['result'], result['scope']), (expected, access.REPLAY_SCOPE))
            self.assertEqual(len(result['checks']), 7)
            self.assertEqual([token for _, token in calls[4:]], [None, self.control, self.service])
            for path, _ in calls[4:]:
                self.assertEqual(urlsplit(path).path, '/access/can-write')
                self.assertEqual(parse_qs(urlsplit(path).query), dict(product=['Chat'],
                                 role=['@SDDSyntheticSender'], target=['@SDDSyntheticRecipient@Chat']))
            if expected == 'PASS':
                self.assertEqual(result['runId'], self.pair['run_id'])
                self.assertEqual(result['replayProduct'], 'Chat')
                self.assertEqual(result['recipient'], '@SDDSyntheticRecipient@Chat')
            self.assertNotIn(self.service, json.dumps(result))

    def test_local_fixture_get_only_and_separate_verdicts(self):
        requests = []

        class Fixture(BaseHTTPRequestHandler):
            def do_GET(handler):
                auth = handler.headers.get('Authorization')
                requests.append((handler.path, auth))
                status = {None: 401, 'Bearer ' + self.control: 403, 'Bearer ' + self.service: 200}[auth]
                handler.send_response(status)
                handler.send_header('Content-Type', 'application/json; charset=utf-8')
                handler.end_headers()
                if status == 200:
                    handler.wfile.write(json.dumps({'allowed': handler.path == access.verdict_path(access.PRODUCT)}).encode())

            def log_message(self, *_):
                pass

        with HTTPServer((access.HOST, 0), Fixture) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                result = access.preflight(self.service, self.control, now=1000,
                                          read=lambda *args: access.get_verdict(*args, port=server.server_port))
            finally:
                server.shutdown()
                thread.join()
        self.assertEqual(result['result'], 'PASS')
        same = access.verdict_path(access.PRODUCT)
        self.assertEqual(requests, [(same, None), (same, 'Bearer ' + self.control),
                                    (same, 'Bearer ' + self.service),
                                    (access.verdict_path(access.CONTROL_PRODUCT), 'Bearer ' + self.service)])
        self.assertNotIn(self.service, json.dumps(result))

    def test_ambiguous_mime_and_duplicate_json_refused_from_loopback(self):
        replies = iter([
            (('application/json; charset=utf-8', 'text/plain'), b'{"allowed":true}'),
            (('application/json; charset=utf-8, text/plain',), b'{"allowed":true}'),
            (('application/json',), b'{"allowed":false,"allowed":true}'),
            (('application/json',), b'{"allowed":true}')])

        class Fixture(BaseHTTPRequestHandler):
            def do_GET(handler):
                headers, payload = next(replies)
                handler.send_response(200)
                for content_type in headers:
                    handler.send_header('Content-Type', content_type)
                handler.end_headers()
                handler.wfile.write(payload)

            def log_message(self, *_):
                pass

        with HTTPServer((access.HOST, 0), Fixture) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                def check():
                    return access.get_verdict(access.verdict_path(access.PRODUCT), self.service, port=server.server_port)
                self.assertEqual(check(), (200, None))
                self.assertEqual(check(), (200, None))
                with self.assertRaisesRegex(ValueError, 'duplicate JSON member'):
                    check()
                self.assertEqual(check(), (200, True))
            finally:
                server.shutdown()
                thread.join(5)


if __name__ == '__main__':
    unittest.main()
