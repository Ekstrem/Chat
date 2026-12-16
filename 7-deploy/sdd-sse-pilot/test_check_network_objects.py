import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from uuid import UUID

from check_network_objects import SCOPE, check as check_network
from render import NS, base

UID = 'b0a96f3a-72d5-4321-a3fa-3cb6ba658117'
OTHER_UID = '5ad88f68-172b-4b79-bc96-bed3324f3d16'
RUN_ID = 'e65fa89a-e5dc-4033-ba61-09968e084324'
OBSERVED = '2026-01-01T00:00:00Z'


def check(*args):
    return check_network(*args, run_id=RUN_ID, phase='bootstrap', observed_at=OBSERVED)


def captures():
    ns = dict(apiVersion='v1', kind='Namespace', metadata=dict(name=NS, uid=UID), status=dict(phase='Active'))
    policies = dict(kind='List', items=[o for o in base() if o['kind'] == 'NetworkPolicy'])
    services = dict(kind='ServiceList', items=[o for o in base() if o['kind'] == 'Service'])
    for index, obj in enumerate(policies['items'] + services['items'], start=100):
        obj['metadata']['uid'] = str(UUID(int=index))
    for policy in policies['items']:
        for field in ('ingress', 'egress'):
            if not policy['spec'][field]:
                del policy['spec'][field]
    for index, service in enumerate(services['items'], start=1):
        ip = f'192.0.2.{index}'
        service['spec'].update(clusterIP=ip, clusterIPs=[ip], ipFamilies=['IPv4'], ipFamilyPolicy='SingleStack',
                               internalTrafficPolicy='Cluster', sessionAffinity='None')
        service['spec']['ports'][0]['protocol'] = 'TCP'
    return ns, policies, services


class TestNetworkObjects(unittest.TestCase):
    def test_api_defaults_and_inventory_order(self):
        ns, p, s = captures()
        s['items'].reverse()
        p['items'].reverse()
        result = check(ns, UID, p, s)
        object_uids = {kind: {obj['metadata']['name']: obj['metadata']['uid'] for obj in inventory['items']}
                       for kind, inventory in (('NetworkPolicy', p), ('Service', s))}
        self.assertEqual(result, dict(result='PASS', scope=SCOPE, namespaceUid=UID, runId=RUN_ID,
                                       phase='bootstrap', observedAt=OBSERVED, objectUids=object_uids,
                                       serviceClusterIPs={obj['metadata']['name']: obj['spec']['clusterIPs']
                                                          for obj in s['items']}))

    def test_uid_is_required_and_cannot_repeat_across_kinds(self):
        for uid in (None, '', UID, str(UUID(int=100))):
            ns, p, s = captures()
            if uid is None:
                del s['items'][0]['metadata']['uid']
            else:
                s['items'][0]['metadata']['uid'] = uid
            with self.subTest(uid=uid), self.assertRaises((KeyError, ValueError)):
                check(ns, UID, p, s)

    def test_namespace_replacement_or_pagination(self):
        ns, p, s = captures()
        with self.assertRaisesRegex(ValueError, 'wrong namespace'):
            check(ns, OTHER_UID, p, s)
        p['metadata'] = {'continue': 'more'}
        with self.assertRaisesRegex(ValueError, 'incomplete inventory page'):
            check(ns, UID, p, s)

    def test_inventory_must_include_no_missing_extra_or_duplicate_objects(self):
        for index in (1, 2):
            for operation in ('missing', 'extra', 'duplicate', 'other namespace'):
                docs = captures()
                items = docs[index]['items']
                if operation == 'missing':
                    items.pop(0)
                elif operation == 'duplicate':
                    items.append(items[0])
                elif operation == 'extra':
                    template = items[0]
                    items.append(dict(template, metadata=dict(template['metadata'], name='not-reviewed')))
                else:
                    items[0]['metadata']['namespace'] = 'example-unrelated'
                with self.subTest(index=index, operation=operation), self.assertRaises(ValueError):
                    check(docs[0], UID, *docs[1:])

    def test_default_deny_cannot_include_allow_all_rule(self):
        ns, p, s = captures()
        p['items'][0]['spec']['egress'] = [{}]
        with self.assertRaisesRegex(ValueError, 'NetworkPolicy spec differs'):
            check(ns, UID, p, s)

    def test_services_have_no_external_addresses_or_alternate_targets(self):
        for patch in (dict(externalIPs=['192.0.2.100']), dict(type='NodePort'), dict(type='ExternalName'),
                      dict(selector={'app': 'other'}), dict(ports=[dict(port=5432, targetPort=1234)]),
                      dict(ports=[dict(port=5432, targetPort=5432, nodePort=30432)]), dict(clusterIP='None')):
            ns, p, s = captures()
            s['items'][0]['spec'].update(patch)
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                check(ns, UID, p, s)

    def test_allocated_ips_cannot_duplicate(self):
        ns, p, s = captures()
        target = s['items'][0]['spec']['clusterIP']
        s['items'][1]['spec'].update(clusterIP=target, clusterIPs=[target])
        with self.assertRaisesRegex(ValueError, 'repeated ClusterIP'):
            check(ns, UID, p, s)

    def test_cli_returns_stop_for_an_additive_policy(self):
        ns, p, s = captures()
        with tempfile.TemporaryDirectory() as tmp:
            def invoke(code):
                root = Path(tmp)
                paths = [root / f'{i}.json' for i in range(3)]
                for path, doc in zip(paths, (ns, p, s)):
                    path.write_text(json.dumps(doc), encoding='utf-8')
                command = [sys.executable, '-B', str(Path(__file__).with_name('check_network_objects.py')),
                           *paths, '--namespace-uid', UID, '--run-id', RUN_ID, '--phase', 'bootstrap',
                           '--observed-at', OBSERVED]
                result = subprocess.run(command, cwd=root, capture_output=True, timeout=10)
                self.assertEqual(result.returncode, code, result.stderr)
                self.assertEqual(json.loads(result.stdout)['result'], 'STOP' if code else 'PASS')
            invoke(0)
            p['items'].append(dict(apiVersion='networking.k8s.io/v1', kind='NetworkPolicy',
                                   metadata=dict(name='fixture-extra', namespace=NS),
                                   spec=dict(podSelector={}, policyTypes=['Egress'], egress=[{}])))
            invoke(1)


if __name__ == '__main__':
    unittest.main()
