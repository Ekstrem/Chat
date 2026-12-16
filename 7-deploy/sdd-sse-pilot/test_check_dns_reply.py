import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

from check_dns_reply import main, verify

NAME = 'messages.chat-sdd-pilot.svc.cluster.local.'
DNS = '192.0.2.53'
SERVICE = '192.0.2.10'
GOOD = f''';; ->>HEADER<<- opcode: QUERY, status: NOERROR, id: 937
;; flags: qr rd ra; QUERY: 1, ANSWER: 1, AUTHORITY: 0, ADDITIONAL: 0
;; QUESTION SECTION:
;{NAME} IN A
;; ANSWER SECTION:
{NAME} 30 IN A {SERVICE}
;; SERVER: {DNS}#53({DNS}) (UDP)
'''


def probe(text=GOOD, **kwargs):
    args = dict(service_name=NAME, service_ip=SERVICE, dns_ip=DNS, protocol='UDP')
    return verify(text, **(args | kwargs))


class TestDnsReply(unittest.TestCase):
    def test_exact_udp_and_ipv6_tcp(self):
        self.assertEqual(probe()['result'], 'PASS')
        text = GOOD.replace(DNS, '2001:db8::53').replace(SERVICE, '2001:db8::a').replace(' IN A', ' IN AAAA')
        result = probe(text.replace('(UDP)', '(TCP)'), dns_ip='2001:db8:0::53', service_ip='2001:db8::a', protocol='TCP')
        self.assertEqual((result['transport'], result['serviceIp'], result['scope']),
                         ('TCP', '2001:db8::a', 'DO-P2/dig-output-only'))

    def test_never_accepts_truncation_or_udp_tcp_substitution(self):
        for text, args in ((GOOD.replace('flags: qr', 'flags: qr tc'), {}), (GOOD.replace('(UDP)', '(TCP)'), {}),
                           (';; Truncated, retrying in TCP mode.\n'+GOOD.replace('(UDP)', '(TCP)'), {'protocol':'TCP'})):
            with self.subTest(text=text), self.assertRaises(ValueError):
                probe(text, **args)

    def test_rejects_bad_target_question_or_answer_even_when_header_is_good(self):
        transforms = ((f';{NAME}', ';access.chat-sdd-pilot.svc.cluster.local.'), (f'#53({DNS})', f'#5300({DNS})'),
                      (f'({DNS}) (UDP)', '(192.0.2.54) (UDP)'), (f' IN A {SERVICE}', ' IN A 192.0.2.11'),
                      (' IN A ', ' IN CNAME '), ('status: NOERROR', 'status: SERVFAIL'))
        for old, new in transforms:
            with self.subTest(old=old), self.assertRaises(ValueError):
                probe(GOOD.replace(old,new))
        for text in (GOOD+GOOD, GOOD+f'{NAME} 30 IN A {SERVICE}\n', GOOD.replace(';; SERVER:', ';; OTHER:')):
            with self.assertRaises(ValueError):
                probe(text)
        with self.assertRaises(ValueError):
            probe(GOOD, service_name='messages.unrelated.svc.cluster.local.')

    def test_cli_stops_without_echoing_malformed_input(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp)/'probe.txt'
            args = ['check_dns_reply.py', str(path), '--service-name', NAME, '--service-ip', SERVICE,
                    '--dns-ip', DNS, '--protocol', 'UDP']
            for content, code in ((GOOD, 0), (GOOD+'unrelated-data\n', 1), ('x'*20000, 1)):
                path.write_text(content, encoding='ascii')
                with patch.object(sys, 'argv', args), contextlib.redirect_stdout(io.StringIO()) as out:
                    self.assertEqual(main(), code)
                self.assertEqual(json.loads(out.getvalue())['result'], 'STOP' if code else 'PASS')
                self.assertNotIn('unrelated-data', out.getvalue())


if __name__ == '__main__':
    unittest.main()
