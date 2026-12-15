import base64
import json
from http.server import BaseHTTPRequestHandler, HTTPServer
import threading
import unittest

import check_sse_ready as sse


def fixture(product, **override):
    # Unsigned fixture token for tests of the local misuse guard and HTTP headers.
    payload = {"iss": "chat", "aud": "chat", "product": product,
               "role": sse.ROLE, "kind": "agent", "iat": 1000, "exp": 1050, **override}
    part = base64.urlsafe_b64encode(json.dumps(payload).encode()).decode().rstrip("=")
    return f"header.{part}.fixture"


class TestReadiness(unittest.TestCase):
    own = fixture(sse.PRODUCT)
    other = fixture(sse.CONTROL_PRODUCT)

    def test_strict_scope_before_network(self):
        bad = [None, "not-a-token", fixture("Chat"), fixture(sse.PRODUCT, role="@LM"),
               fixture(sse.PRODUCT, kind="service"), fixture(sse.PRODUCT, exp=999),
               fixture(sse.PRODUCT, exp=1901), fixture(sse.PRODUCT, iat=None),
               fixture(sse.PRODUCT, iat=1006, exp=1906), fixture(sse.PRODUCT, iat=1004, exp=1905),
               fixture(sse.PRODUCT, iat=500, exp=1800)]
        for token in bad:
            with self.subTest(token_is_present=bool(token)):
                result = sse.preflight(token, self.other, read=lambda *_: self.fail("network called"), now=1000)
                self.assertEqual(result["result"], "STOP")

    def test_small_issuer_offset_does_not_extend_declared_lifetime(self):
        token = fixture(sse.PRODUCT, iat=1004, exp=1904)
        replies = iter([(200, ""), (401, ""), (403, ""), (200, "text/event-stream")])
        self.assertEqual(sse.preflight(token, self.other, read=lambda *_: next(replies), now=1000)["result"], "PASS")
        self.assertFalse(sse.pilot_token(token, sse.PRODUCT, 1904))

    def test_unexpected_no_token_acceptance_aborts_early(self):
        calls = []

        def read(path, token, timeout):
            calls.append((path, token))
            return 200, "text/plain"

        result = sse.preflight(self.own, self.other, read=read, now=1000)
        self.assertEqual(result["result"], "STOP")
        self.assertEqual(calls, [("/hc", None), (sse.STREAM, None)])

    def test_media_type_and_redirect_are_not_accepted(self):
        for last in ((200, "application/json"), (302, "text/event-stream")):
            replies = iter([(200, ""), (401, ""), (403, ""), last])
            result = sse.preflight(self.own, self.other, read=lambda *_: next(replies), now=1000)
            self.assertEqual(result["result"], "STOP")

    def test_transport_failure_has_no_secret_or_target_details(self):
        def fail(*_):
            raise TimeoutError(self.own)

        result = sse.preflight(self.own, self.other, read=fail, now=1000)
        self.assertEqual(result["result"], "STOP")
        self.assertNotIn(self.own, json.dumps(result))

    def test_loopback_fixture_receives_no_replay_or_write_requests(self):
        seen = []

        class Handler(BaseHTTPRequestHandler):
            def do_GET(handler):
                auth = handler.headers.get("Authorization")
                seen.append((handler.path, handler.headers.get("Last-Event-ID"), auth))
                status = {None: 401, "Bearer " + self.other: 403, "Bearer " + self.own: 200}[auth]
                handler.send_response(200 if handler.path == "/hc" else status)
                if auth == "Bearer " + self.own:
                    handler.send_header("Content-Type", "text/event-stream; charset=utf-8")
                handler.end_headers()

            def log_message(self, *_):
                pass

        with HTTPServer((sse.HOST, 0), Handler) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                result = sse.preflight(self.own, self.other, now=1000, read=lambda *args: sse.headers_only(
                    *args, port=server.server_port))
            finally:
                server.shutdown()
                thread.join()
        self.assertEqual(result["result"], "PASS")
        self.assertEqual(seen, [("/hc", None, None), (sse.STREAM, None, None),
                                (sse.STREAM, None, "Bearer " + self.other),
                                (sse.STREAM, None, "Bearer " + self.own)])


if __name__ == "__main__":
    unittest.main()
