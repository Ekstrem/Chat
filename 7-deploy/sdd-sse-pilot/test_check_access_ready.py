import json
from http.server import BaseHTTPRequestHandler, HTTPServer
import threading
import unittest

import check_access_ready as access
from test_check_sse_ready import encoded, fixture


class TestAccessReadiness(unittest.TestCase):
    service = fixture(access.PRODUCT, role='@service', kind='service', exp=4600)
    control = fixture(access.CONTROL_PRODUCT)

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

    def test_rejects_non_boolean_and_unexpected_allow(self):
        for verdict in ((200, 'true'), (200, 1), (200, None)):
            replies = iter([(401, None), (403, None), verdict])
            self.assertEqual(access.preflight(self.service, self.control, now=1000,
                                              read=lambda *_: next(replies))['result'], 'STOP')
        replies = iter([(401, None), (403, None), (200, True), (200, True)])
        self.assertEqual(access.preflight(self.service, self.control, now=1000,
                                          read=lambda *_: next(replies))['result'], 'STOP')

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


if __name__ == '__main__':
    unittest.main()
