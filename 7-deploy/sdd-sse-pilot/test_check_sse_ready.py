import base64
import json
from http.server import BaseHTTPRequestHandler, HTTPServer
import threading
import time
import unittest

import check_sse_ready as sse
from test_check_messages_endpoint import captures
from test_check_network_objects import RUN_ID, UID, OTHER_UID, captures as network_captures, check_network


def encoded(data):
    return base64.urlsafe_b64encode(data).decode('ascii').rstrip('=')


def fixture(product, **override):
    # Dummy signature bytes, only for local guard and loopback HTTP fixtures.
    payload = {"iss": "chat", "aud": "chat", "product": product,
               "role": sse.ROLE, "kind": "agent", "iat": 1000, "exp": 1050, **override}
    return '.'.join(map(encoded, (b'{"alg":"HS256","typ":"JWT"}', json.dumps(payload).encode(), b'\0' * 32)))


def network_fixture(phase, stamp):
    ns, policies, services = network_captures()
    return check_network(ns, UID, policies, services, run_id=RUN_ID, phase=phase, observed_at=stamp)


class TestReadiness(unittest.TestCase):
    own = fixture(sse.PRODUCT)
    other = fixture(sse.CONTROL_PRODUCT)

    def test_admission_requires_endpoint_readiness_before_any_http(self):
        from check_messages_endpoint import current_endpoint
        endpoint = current_endpoint('rust', *captures('rust'), observed_at='2026-01-01T00:00:01Z')
        for phase in ('rust', 'dotnet'):
            with self.assertRaises(ValueError):
                sse.admission(endpoint, phase, RUN_ID, UID, self.own, self.other,
                              network=network_fixture(phase, endpoint['observedAt']),
                              read=lambda *_: self.fail('unexpected HTTP call'), now=1000,
                              clock=lambda: '2026-01-01T00:00:00Z')

    def test_admission_binds_receipt_without_recording_jwt(self):
        from check_messages_endpoint import current_endpoint
        now = '2026-01-01T00:00:01Z'
        endpoint = current_endpoint('dotnet', *captures('dotnet'), observed_at=now)
        replies = iter([(200, ''), (401, ''), (403, ''), (200, 'text/event-stream')])
        result = sse.admission(endpoint, 'dotnet', RUN_ID, UID, self.own, self.other,
                               network=network_fixture('dotnet', now), read=lambda *_: next(replies),
                               now=1000, clock=lambda: now)
        self.assertEqual(result['checks'], sse.CHECKS)
        self.assertEqual((result['runId'], result['namespaceUid'], result['podUid'], result['scope']),
                          (RUN_ID, UID, endpoint['podUid'], sse.OBSERVED_SCOPE))
        self.assertNotIn(self.own, json.dumps(result))
        self.assertNotIn(self.other, json.dumps(result))

    def test_completed_checks_cannot_admit_an_overlong_receipt(self):
        from check_messages_endpoint import current_endpoint
        start = '2026-01-01T00:00:00Z'
        endpoint = current_endpoint('rust', *captures('rust'), observed_at=start)
        for finish in ('2026-01-01T00:00:45Z', '2026-01-01T00:00:45.000001Z'):
            stamps = iter((start, finish))
            replies = iter([(200, ''), (401, ''), (403, ''), (200, 'text/event-stream')])
            def execute():
                return sse.admission(endpoint, 'rust', RUN_ID, UID, self.own, self.other,
                                     network=network_fixture('rust', start),
                                     read=lambda *_: next(replies), now=1000, clock=lambda: next(stamps))
            if finish.endswith('45Z'):
                result = execute()
                valid = sse.confirm_admission(result, {**endpoint, 'observedAt': finish}, 'rust', RUN_ID, UID,
                                              network=network_fixture('rust', start))
                args = dict(phase='rust', run_id=RUN_ID, namespace_uid=UID, deployment_uid=endpoint['deploymentUid'],
                            generation=endpoint['generation'], pod_uid=endpoint['podUid'])
                sse.check_admission(valid, **args)
                with self.assertRaisesRegex(ValueError, 'duration'):
                    sse.check_admission({**valid, 'finishedAt': '2026-01-01T00:00:46Z'}, **args)
            else:
                with self.assertRaisesRegex(ValueError, 'duration'):
                    execute()

    def test_confirmation_requires_same_endpoint_after_headers_within_30_seconds(self):
        from check_messages_endpoint import current_endpoint
        now = '2026-01-01T00:00:10Z'
        endpoint = current_endpoint('dotnet', *captures('dotnet'), observed_at=now)
        replies = iter([(200, ''), (401, ''), (403, ''), (200, 'text/event-stream')])
        observed = sse.admission(endpoint, 'dotnet', RUN_ID, UID, self.own, self.other,
                                 network=network_fixture('dotnet', now),
                                 read=lambda *_: next(replies), now=1000, clock=lambda: now)
        for field, value in (('podUid', 'other'), ('generation', 8), ('podIp', '192.0.2.44'),
                             ('pod', 'another-name'), ('imageID', endpoint['imageRef']),
                             ('observedAt', '2026-01-01T00:00:09.999999Z'),
                             ('observedAt', '2026-01-01T00:00:40.000001Z')):
            with self.subTest(field=field), self.assertRaises(ValueError):
                sse.confirm_admission(observed, {**endpoint, 'observedAt': '2026-01-01T00:00:40Z', field: value},
                                      'dotnet', RUN_ID, UID, network=network_fixture('dotnet', now))
        final = sse.confirm_admission(observed, {**endpoint, 'observedAt': '2026-01-01T00:00:40Z'},
                                      'dotnet', RUN_ID, UID, network=network_fixture('dotnet', now))
        self.assertEqual(final['scope'], sse.SCOPE)
        self.assertEqual(final['endpointRecheckedAt'], '2026-01-01T00:00:40Z')
        self.assertEqual(final['timing'], observed['timing'])
        self.assertEqual(final['networkWitness'], observed['networkWitness'])

    def test_confirmation_requires_same_network_content_not_same_json_order_or_time_only(self):
        from check_messages_endpoint import current_endpoint
        stamp = '2026-01-01T00:00:10Z'
        endpoint = current_endpoint('rust', *captures('rust'), observed_at=stamp)
        network = network_fixture('rust', stamp)
        replies = iter([(200, ''), (401, ''), (403, ''), (200, 'text/event-stream')])
        observed = sse.admission(endpoint, 'rust', RUN_ID, UID, self.own, self.other, network=network,
                                 read=lambda *_: next(replies), now=1000, clock=lambda: stamp)
        reordered = dict(reversed(list(network.items())))
        result = sse.confirm_admission(observed, endpoint, 'rust', RUN_ID, UID, network=reordered)
        self.assertEqual(result['networkWitness'], observed['networkWitness'])
        changed = dict(network, serviceClusterIPs=dict(network['serviceClusterIPs'], messages=['192.0.2.14']))
        with self.assertRaisesRegex(ValueError, 'network receipt differs'):
            sse.confirm_admission(observed, endpoint, 'rust', RUN_ID, UID, network=changed)

    def test_network_receipt_rejected_before_first_http_on_wrong_identity_or_time(self):
        from check_messages_endpoint import current_endpoint
        stamp = '2026-01-01T00:00:10Z'
        endpoint = current_endpoint('rust', *captures('rust'), observed_at=stamp)
        for field, value in (('phase', 'dotnet'), ('runId', OTHER_UID), ('namespaceUid', OTHER_UID),
                             ('observedAt', '2026-01-01T00:00:09.999999Z'),
                             ('observedAt', '2026-01-01T00:00:10.000001Z')):
            network = dict(network_fixture('rust', stamp), **{field: value})
            with self.subTest(field=field, value=value), self.assertRaisesRegex(ValueError, 'network'):
                sse.admission(endpoint, 'rust', RUN_ID, UID, self.own, self.other, network=network,
                              read=lambda *_: self.fail('unexpected HTTP call'), now=1000, clock=lambda: stamp)

    def test_headers_confirmation_rejects_old_or_inconsistent_timing(self):
        from check_messages_endpoint import current_endpoint
        stamp = '2026-01-01T00:00:10Z'
        endpoint = current_endpoint('rust', *captures('rust'), observed_at=stamp)
        replies = iter([(200, ''), (401, ''), (403, ''), (200, 'text/event-stream')])
        observed = sse.admission(endpoint, 'rust', RUN_ID, UID, self.own, self.other,
                                 network=network_fixture('rust', stamp), read=lambda *_: next(replies),
                                 now=1000, clock=lambda: stamp)
        stale = dict(observed)
        del stale['timing']
        for field, value in (('profile', 'legacy'), ('elapsedUs', True), ('elapsedUs', -1), ('elapsedUs', 45_000_000)):
            altered = {**observed, 'timing': dict(observed['timing'], **{field: value})}
            with self.subTest(field=field, value=value), self.assertRaisesRegex(ValueError, 'monotonic timing evidence'):
                sse.confirm_admission(altered, endpoint, 'rust', RUN_ID, UID, network=network_fixture('rust', stamp))
        with self.assertRaisesRegex(ValueError, 'monotonic timing evidence'):
            sse.confirm_admission(stale, endpoint, 'rust', RUN_ID, UID, network=network_fixture('rust', stamp))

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

    def test_both_tokens_need_fifty_seconds_before_any_request(self):
        for own, other in ((fixture(sse.PRODUCT, exp=1049), self.other),
                           (self.own, fixture(sse.CONTROL_PRODUCT, exp=1049))):
            result = sse.preflight(own, other, read=lambda *_: self.fail('unexpected HTTP call'), now=1000)
            self.assertEqual(result['result'], 'STOP')
            self.assertIn('JWT reserve', result['reason'])
        replies = iter([(200, ''), (401, ''), (403, ''), (200, 'text/event-stream')])
        self.assertEqual(sse.preflight(self.own, self.other, read=lambda *_: next(replies), now=1000)['result'], 'PASS')

    def test_control_expiry_does_not_count_as_expected_forbidden(self):
        for times, expected_tokens, error in (
                ((1000, 1040), [None, None], 'before request'),
                ((1000, 1002, 1045), [None, None, self.other], 'before headers')):
            clock = iter(times)
            seen = []

            def read(_, token, __):
                seen.append(token)
                return [(200, ''), (401, ''), (403, '')][len(seen) - 1]

            result = sse.preflight(self.own, self.other, read=read, token_clock=lambda: next(clock))
            self.assertEqual(result['result'], 'STOP')
            self.assertEqual(seen, expected_tokens)
            self.assertIn(error, result['checks'][-1]['error'])
            self.assertNotIn('status', result['checks'][-1])
            self.assertNotIn(self.other, json.dumps(result))

    def test_overall_deadline_caps_last_request_and_rejects_headers_at_limit(self):
        for finish, expected in ((44.999, 'PASS'), (45.0, 'STOP')):
            ticks = iter((0, 0, 4, 4, 8, 8, 13, 30, finish))
            replies = iter(((200, ''), (401, ''), (403, ''), (200, 'text/event-stream')))
            budgets = []

            def read(_, __, budget):
                budgets.append(budget)
                return next(replies)

            result = sse.preflight(fixture(sse.PRODUCT, exp=1060), self.other, read=read, now=1000,
                                   elapsed_clock=lambda: next(ticks))
            self.assertEqual(budgets, [5, 5, 5, 15])
            self.assertEqual(result['result'], expected)
            if expected == 'STOP':
                self.assertIn('overall SSE admission deadline', result['checks'][-1]['error'])
                self.assertNotIn('status', result['checks'][-1])
                self.assertNotIn('timing', result)
            else:
                self.assertEqual(result['timing'], {'profile': sse.ADMISSION_TIME_PROFILE, 'elapsedUs': 44_999_000})

    def test_wall_clock_rollback_cannot_restore_expiry_reserve(self):
        ticks = iter((0, 0, 4, 4, 8, 8, 13, 16))
        utc = iter((1000, 1022, 980, 982))
        replies = iter(((200, ''), (401, ''), (403, '')))
        seen = []

        def read(_, token, __):
            seen.append(token)
            return next(replies)

        result = sse.preflight(self.own, self.other, read=read,
                               token_clock=lambda: next(utc), elapsed_clock=lambda: next(ticks))
        self.assertEqual(result['result'], 'STOP')
        self.assertEqual(seen, [None, None, self.other])
        self.assertEqual(result['checks'][-1]['check'], 'own-product')
        self.assertIn('insufficient synthetic JWT reserve', result['checks'][-1]['error'])

    def test_nonfixture_jwt_profiles_stop_before_network(self):
        header, payload, signature = self.own.split('.')
        claims = sse.canonical_segment(payload)
        tokens = [
            (encoded(b'{"alg":"RS256","typ":"JWT"}'), payload, signature),
            (encoded(b'{"alg":"HS256","typ":"JWT","arbitrary":"fixture"}'), payload, signature),
            (encoded(b'{"alg":"HS256","alg":"HS256","typ":"JWT"}'), payload, signature),
            (header, encoded(claims[:-1] + b', "role":"@SDDProbe"}'), signature),
            (header, encoded(claims[:-1] + b', "extra":"fixture"}'), signature),
            (header, encoded(claims.decode('utf-8').encode('utf-16')), signature),
            (header, payload, encoded(b'\0' * 31)),
            (header, payload, signature[:-1] + 'B'),  # Same decoded bytes, nonzero trailing pad bits.
        ]
        for parts in tokens:
            result = sse.preflight('.'.join(parts), self.other, read=lambda *_: self.fail('network called'), now=1000)
            self.assertEqual(result['result'], 'STOP')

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

    def test_waits_for_headers_but_not_for_any_sse_body(self):
        request_seen = threading.Event()
        send_headers = threading.Event()
        close_stream = threading.Event()
        completed = threading.Event()
        results = []

        class Handler(BaseHTTPRequestHandler):
            protocol_version = 'HTTP/1.1'

            def do_GET(handler):
                request_seen.set()
                if not send_headers.wait(5):
                    return
                handler.send_response(200)
                handler.send_header('Content-Type', 'text/event-stream; charset=utf-8')
                handler.end_headers()
                # Do not send even a heartbeat. The caller must not wait for EOF or read a frame.
                close_stream.wait(5)

            def log_message(self, *_):
                pass

        with HTTPServer((sse.HOST, 0), Handler) as server:
            def probe():
                try:
                    results.append(sse.headers_only(sse.STREAM, self.own, 5, port=server.server_port))
                except Exception as error:
                    results.append(error)
                finally:
                    completed.set()

            handler = threading.Thread(target=server.handle_request, daemon=True)
            client = threading.Thread(target=probe, daemon=True)
            handler.start()
            client.start()
            try:
                self.assertTrue(request_seen.wait(2))
                self.assertFalse(completed.is_set())
                send_headers.set()
                self.assertTrue(completed.wait(2), 'admission waited for the SSE body')
                self.assertEqual(results, [(200, 'text/event-stream')])
            finally:
                send_headers.set()
                close_stream.set()
                handler.join(5)
                client.join(5)

    def test_header_trickle_cannot_reset_absolute_deadline(self):
        response_finished = threading.Event()
        cancel = threading.Event()

        class Handler(BaseHTTPRequestHandler):
            def do_GET(handler):
                try:
                    handler.connection.sendall(b'HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n')
                    for _ in range(60):
                        if cancel.wait(0.015):
                            return
                        handler.connection.sendall(b'X-Fixture-Tick: 1\r\n')
                    handler.connection.sendall(b'\r\n')
                    response_finished.set()
                except OSError:
                    pass  # Client closed after hitting the deadline.

        with HTTPServer((sse.HOST, 0), Handler) as server:
            server.timeout = 3
            worker = threading.Thread(target=server.handle_request, daemon=True)
            worker.start()
            try:
                start = time.monotonic()
                with self.assertRaises(TimeoutError):
                    sse.headers_only(sse.STREAM, self.own, 0.2, port=server.server_port)
                self.assertLess(time.monotonic()-start, 1.5)
                self.assertFalse(response_finished.is_set())
            finally:
                cancel.set()
                worker.join(4)
            self.assertFalse(worker.is_alive())

    def test_rejects_duplicate_or_combined_content_types(self):
        class Handler(BaseHTTPRequestHandler):
            def do_GET(handler):
                handler.send_response(200)
                for value in content_types:
                    handler.send_header('Content-Type', value)
                handler.end_headers()

            def log_message(self, *_):
                pass

        for content_types in (('text/event-stream; charset=utf-8', 'text/html'),
                              ('text/event-stream; charset=utf-8, text/html',)):
            with HTTPServer((sse.HOST, 0), Handler) as server:
                server.timeout = 3
                worker = threading.Thread(target=server.handle_request, daemon=True)
                worker.start()
                try:
                    status, media = sse.headers_only(sse.STREAM, self.own, 3, port=server.server_port)
                finally:
                    worker.join(4)
            self.assertEqual(status, 200)
            self.assertEqual(media, '')


if __name__ == "__main__":
    unittest.main()
