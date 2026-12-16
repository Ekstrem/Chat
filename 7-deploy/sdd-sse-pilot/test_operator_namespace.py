"""Exercise the literal operator snippets against a shell stub, never Kubernetes."""

import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import unittest

BASH = shutil.which('bash') if os.name == 'posix' else None
UID = '743c4302-a6cd-44da-a9d2-8b2a25f0872a'
OTHER_UID = 'd90fbf7f-7c47-438c-b271-cbe64d5ef2d4'
STUB = r'''
kubectl() {
    [[ $# -ge 2 && "$1" == --context && "$2" == 'stub-context' ]] || return 99
    shift 2
    if [[ $# == 5 && "$2" == namespace && "$3" == chat-sdd-pilot &&
          "$4" == -o && "$5" == 'jsonpath={.metadata.uid}' ]]; then
        case "$1" in
            create) printf 'namespace-create\n' >&2; printf '%s' "$CREATE_UID"; return "$CREATE_RC" ;;
            get) printf 'namespace-get\n' >&2; printf '%s' "$GET_UID"; return "$GET_RC" ;;
        esac
    elif [[ $# == 5 && "$1" == --namespace && "$2" == chat-sdd-pilot && "$3" == create &&
            "$4" == -f && "$5" == bootstrap.json ]]; then
        printf 'bootstrap-create\n' >&2
        return "$BOOT_RC"
    elif [[ $# == 5 && "$1" == delete && "$2" == --raw &&
            "$3" == /api/v1/namespaces/chat-sdd-pilot && "$4" == -f && "$5" == - ]]; then
        printf 'namespace-delete\n' >&2
        IFS= read -r body || return 98
        printf '%s\n' "$body"
        return "$DELETE_RC"
    fi
    printf 'unexpected kubectl call\n' >&2
    return 99
}
'''


@unittest.skipUnless(BASH, 'literal runbook snippets require a local bash')
class TestOperatorNamespace(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        text = Path(__file__).with_name('operator-sequence.md').read_text(encoding='utf-8')
        blocks = re.findall(r'```bash\n(.*?)\n```', text, re.S)
        cls.context, = [b for b in blocks if b.startswith('K_api()')]
        cls.bootstrap, = [b for b in blocks if b.startswith('K_bootstrap_pilot()')]
        cls.cleanup, = [b for b in blocks if b.startswith('K_delete_pilot()')]

    def run_snippet(self, section, **overrides):
        # Empty PATH prevents all external calls even if a runbook edit bypasses the stub.
        env = dict(PATH='', PILOT_CONTEXT='stub-context', CREATE_UID=UID, GET_UID=UID, CREATE_RC='0', GET_RC='0',
                   BOOT_RC='0', DELETE_RC='0') | overrides
        tail = 'rc=$?; printf "recorded=%s\\n" "${PILOT_NAMESPACE_UID:-}"; exit "$rc"'
        return subprocess.run([BASH, '--noprofile', '--norc', '-c', '\n'.join((STUB, self.context, section, tail))],
                              env=env, capture_output=True, text=True, timeout=5)

    def test_create_checks_uid_again_before_bootstrap(self):
        okay = self.run_snippet(self.bootstrap)
        self.assertEqual((okay.returncode, okay.stderr.splitlines(), okay.stdout.strip()),
                         (0, ['namespace-create', 'namespace-get', 'bootstrap-create'], 'recorded='+UID))
        different = self.run_snippet(self.bootstrap, GET_UID=OTHER_UID)
        self.assertNotEqual(different.returncode, 0)
        self.assertNotIn('bootstrap-create', different.stderr)
        self.assertEqual(different.stdout.strip(), 'recorded='+UID)

    def test_create_error_or_malformed_uid_never_bootstraps(self):
        for fixture in ({'CREATE_RC':'1'}, {'CREATE_UID':''}, {'CREATE_UID':'not-a-uid'}):
            with self.subTest(fixture=fixture):
                result = self.run_snippet(self.bootstrap, **fixture)
                self.assertEqual(result.returncode, 1)
                self.assertIn('STOP:', result.stderr)
                self.assertNotIn('namespace-get', result.stderr)
                self.assertNotIn('bootstrap-create', result.stderr)
                self.assertEqual(result.stdout.strip(), 'recorded=')

    def test_bootstrap_partial_failure_preserves_uid_and_refuses_retry(self):
        result = self.run_snippet(self.bootstrap + '\nfirst=$?; K_bootstrap_pilot; retry=$?; '
                                  '[[ $first == 6 && $retry == 1 ]]', BOOT_RC='6')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stderr.count('namespace-create\n'), 1)
        self.assertEqual(result.stderr.count('bootstrap-create\n'), 1)
        self.assertEqual(result.stdout.strip(), 'recorded='+UID)

    def test_delete_uses_atomic_uid_precondition_and_never_retries(self):
        call = self.cleanup+'\nK_delete_pilot'
        for kwargs in ({'PILOT_NAMESPACE_UID':'invalid'}, {'PILOT_NAMESPACE_UID':UID, 'GET_UID':OTHER_UID},
                       {'PILOT_NAMESPACE_UID':UID, 'GET_RC':'1'}):
            with self.subTest(kwargs=kwargs):
                result = self.run_snippet(call, **kwargs)
                self.assertEqual(result.returncode, 1)
                self.assertNotIn('namespace-delete', result.stderr)
        for rc in ('0','7'):
            result = self.run_snippet(call, PILOT_NAMESPACE_UID=UID, DELETE_RC=rc)
            self.assertEqual(result.returncode, int(rc))
            self.assertEqual(result.stderr.splitlines(), ['namespace-get','namespace-delete'])
            self.assertEqual(json.loads(result.stdout.splitlines()[0]),
                             {'apiVersion':'v1','kind':'DeleteOptions','preconditions':{'uid':UID}})


if __name__ == '__main__':
    unittest.main()
