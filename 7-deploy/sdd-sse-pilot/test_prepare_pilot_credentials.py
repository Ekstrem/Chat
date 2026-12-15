import base64
import hashlib
import hmac
import json
from pathlib import Path
import stat
import sys
import tempfile
import unittest

import prepare_pilot_credentials as cred
from check_sse_ready import CONTROL_PRODUCT, PRODUCT, pilot_token


class TestPilotCredentials(unittest.TestCase):
    # Known literal fixture bytes; these tokens are never used against a service.
    key = 'fixture_signing_key_not_for_any_service_01'

    def test_tokens_match_scope_ttl_and_literal_hs256_key(self):
        for purpose, product, role, kind, ttl in (
            ('probe', PRODUCT, '@SDDProbe', 'agent', 900),
            ('control', CONTROL_PRODUCT, '@SDDProbe', 'agent', 900),
            ('access-service', PRODUCT, '@service', 'service', 7200),
        ):
            signed = cred.token(self.key, purpose=purpose, now=1000)
            self.assertTrue(pilot_token(signed, product, 1000, role=role, kind=kind, ttl=ttl))
            self.assertTrue(pilot_token(signed, product, 996, role=role, kind=kind, ttl=ttl))
            self.assertFalse(pilot_token(signed, product, 994, role=role, kind=kind, ttl=ttl))
            self.assertFalse(pilot_token(signed, 'Chat', 1000, role=role, kind=kind, ttl=ttl))
            raw, signature = signed.rsplit('.', 1)
            raw_sig = base64.urlsafe_b64decode(signature + '=' * (-len(signature) % 4))
            self.assertTrue(hmac.compare_digest(raw_sig, hmac.digest(self.key.encode(), raw.encode(), hashlib.sha256)))
        with self.assertRaises(KeyError):
            cred.token(self.key, purpose='arbitrary-product', now=1000)

    def test_secret_keys_and_namespace_for_both_objects(self):
        values = iter(('fixture-a', 'fixture-b', 'fixture-c', self.key))
        db, auth = cred.credentials(1000, random_value=lambda _: next(values))
        for obj in (db, auth):
            self.assertEqual(obj['metadata']['namespace'], 'chat-sdd-pilot')
            self.assertEqual(obj['metadata']['annotations']['sdd.chat/purpose'], cred.PURPOSE)
            self.assertEqual((obj['kind'], obj['type']), ('Secret', 'Opaque'))
        self.assertEqual(set(db['stringData']), {'admin', 'messages', 'access'})
        self.assertEqual(set(auth['stringData']), {'signing-key', 'access-service'})
        self.assertEqual(auth['stringData']['signing-key'], self.key)

    @unittest.skipUnless(sys.platform.startswith('linux'), 'POSIX owner and filesystem mode test')
    def test_private_permissions_and_no_follow_or_overwrite(self):
        with tempfile.TemporaryDirectory(prefix=cred.PREFIX, dir='/tmp') as tmp:
            root = Path(tmp)
            f = root / 'sdd-auth.json'
            data = cred.secret('sdd-auth', {'signing-key': self.key})
            cred.write_private(f, json.dumps(data).encode())
            self.assertEqual(stat.S_IMODE(root.stat().st_mode), 0o700)
            self.assertEqual(stat.S_IMODE(f.stat().st_mode), 0o600)
            self.assertEqual(cred.read_signing_key(root), self.key)
            with self.assertRaises(FileExistsError):
                cred.write_private(f, b'new bytes')
            link = root / 'link.env'; link.symlink_to(f)
            with self.assertRaises(FileExistsError):
                cred.write_private(link, b'new bytes')
            f.chmod(0o644)
            with self.assertRaises(ValueError):
                cred.read_signing_key(root)


if __name__ == '__main__':
    unittest.main()
