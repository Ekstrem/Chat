from copy import deepcopy
import unittest

import check_postgres_storage as storage
import render

RUN_ID = '00000000-0000-0000-0000-000000000001'


def capture():
    base = render.base()
    claim = next(x for x in base if x['kind'] == 'PersistentVolumeClaim')
    claim['metadata']['uid'] = 'claim-uid'
    claim['status'] = {'phase': 'Bound'}
    claim['spec']['volumeName'] = 'pv-exact'
    volume = {'kind': 'PersistentVolume', 'metadata': dict(name='pv-exact', uid='volume-uid'),
              'spec': dict(storageClassName='local-path', claimRef=dict(namespace=render.NS, name='postgres', uid='claim-uid')),
              'status': dict(phase='Bound')}
    d = next(x for x in base if x['kind'] == 'Deployment' and x['metadata']['name'] == 'postgres')
    podspec = deepcopy(d['spec']['template']['spec']); podspec['nodeName'] = render.NODE
    pod = {'metadata': dict(namespace=render.NS, uid='postgres-pod', labels=render.labels('postgres')),
           'spec': podspec,
           'status': dict(phase='Running', conditions=[{'type': 'Ready', 'status': 'True'}],
                          containerStatuses=[dict(name='postgres', ready=True, state={'running': {}},
                                                  imageID=storage.CONFIG, containerID='containerd://db')])}
    return claim, volume, {'items': [pod]}


def bootstrap_captures():
    base = render.base()
    cfg = next(x for x in base if x['kind'] == 'ConfigMap')
    pvc = next(x for x in base if x['kind'] == 'PersistentVolumeClaim')
    cfg['metadata']['uid'], pvc['metadata']['uid'] = 'fixture-config', 'claim-uid'
    pvc['status'] = {'phase': 'Pending'}
    return cfg, pvc


def receipt(phase, docs=None, *, run_id=RUN_ID, observed_at=None, configmap=None, initial=None):
    endpoint = dict(result='PASS', namespace=render.NS, phase=phase, deploymentUid='messages-deployment',
                    podUid='messages-' + phase, imageRef=render.IMAGES[phase], generation=7 if phase == 'rust' else 10)
    observed_at = observed_at or f'2026-01-01T00:00:0{1 if phase == "rust" else 2}Z'
    cfg, pending = bootstrap_captures()
    return storage.snapshot(*(docs or capture()), endpoint, cfg if configmap is None else configmap,
                            storage.bootstrap(cfg, pending) if initial is None else initial,
                            run_id=run_id, observed_at=observed_at)


class TestStorageHandoff(unittest.TestCase):
    def test_bootstrap_scope_and_exact_script(self):
        cfg, pvc = bootstrap_captures()
        result = storage.bootstrap(cfg, pvc)
        self.assertEqual(result['scope'], 'DO-P2/bootstrap-inputs-only')
        self.assertEqual(result['claimUid'], 'claim-uid')
        self.assertRegex(result['scriptSha256'], r'^[0-9a-f]{64}$')
        cfg['data']['01-sdd.sh'] += '\n# changed fixture'
        with self.assertRaisesRegex(ValueError, 'ConfigMap is not the reviewed script'):
            storage.bootstrap(cfg, pvc)

    def test_bootstrap_rejects_restored_or_already_bound_pvc(self):
        for field in ('dataSource', 'dataSourceRef', 'volumeName', 'selector'):
            cfg, pvc = bootstrap_captures()
            pvc['spec'][field] = 'fixture-unreviewed'
            with self.assertRaisesRegex(ValueError, 'pending claim without a data source'):
                storage.bootstrap(cfg, pvc)
        cfg, pvc = bootstrap_captures()
        pvc['status']['phase'] = 'Bound'
        with self.assertRaisesRegex(ValueError, 'pending claim without a data source'):
            storage.bootstrap(cfg, pvc)

    def test_exact_pvc_pv_and_container_identity(self):
        before, after = receipt('rust'), receipt('dotnet')
        self.assertEqual(before['claimUid'], 'claim-uid')
        self.assertEqual(before['volumeUid'], 'volume-uid')
        self.assertEqual(before['messagesGeneration'], 7)
        self.assertEqual(storage.compare(before, after)['result'], 'PASS')

    def test_rejects_reused_pvc_name_with_different_uid(self):
        c, v, p = capture()
        c['metadata']['uid'] = 'recreated-claim'
        with self.assertRaisesRegex(ValueError, 'exact pilot PVC UID'):
            receipt('rust', (c, v, p))

    def test_requires_the_pre_start_uid_even_if_the_replacement_pv_matches(self):
        c, v, p = capture()
        c['metadata']['uid'] = v['spec']['claimRef']['uid'] = 'recreated-claim'
        with self.assertRaisesRegex(ValueError, 'does not match the pre-start bootstrap receipt'):
            receipt('rust', (c, v, p))

    def test_configmap_uid_and_contents_match_pre_start(self):
        cfg, pending = bootstrap_captures()
        initial = storage.bootstrap(cfg, pending)
        cfg['metadata']['uid'] = 'recreated-init'
        with self.assertRaisesRegex(ValueError, 'does not match the pre-start bootstrap receipt'):
            receipt('dotnet', configmap=cfg, initial=initial)
        cfg['metadata']['uid'] = initial['configMapUid']
        cfg['data']['01-sdd.sh'] += '\n# changed fixture'
        with self.assertRaisesRegex(ValueError, 'ConfigMap is not the reviewed script'):
            receipt('dotnet', configmap=cfg, initial=initial)

    def test_rejects_mismatched_volume_or_container_across_phases(self):
        before, after = receipt('rust'), receipt('dotnet')
        for field in ('volumeUid', 'claimUid', 'postgresPodUid', 'postgresContainerId', 'configMapUid', 'scriptSha256'):
            changed = {**after, field: 'replacement'}
            with self.assertRaisesRegex(ValueError, 'identity changed'):
                storage.compare(before, changed)

    def test_rejects_alternate_pgdata_path_on_same_volume(self):
        c, v, p = capture()
        env = p['items'][0]['spec']['containers'][0]['env']
        next(x for x in env if x['name'] == 'PGDATA')['value'] += '-new'
        with self.assertRaisesRegex(ValueError, 'does not use the reviewed claim'):
            receipt('rust', (c, v, p))

    def test_rejects_modified_authentication_and_bootstrap_on_same_volume(self):
        for mutation in ('trust', 'substitute-secret', 'command'):
            c, v, p = capture()
            app = p['items'][0]['spec']['containers'][0]
            if mutation == 'trust':
                next(x for x in app['env'] if x['name'] == 'POSTGRES_INITDB_ARGS')['value'] = '--auth-host=trust'
            elif mutation == 'substitute-secret':
                ref = next(x for x in app['env'] if x['name'] == 'ACCESS_PASSWORD')['valueFrom']['secretKeyRef']
                ref['name'] = 'fixture-other-secret'
            else:
                app['command'] = ['fixture-command']
            with self.assertRaisesRegex(ValueError, 'PostgreSQL environment or start command changed'):
                receipt('rust', (c, v, p))
        c, v, p = capture()
        init, = [item['configMap'] for item in p['items'][0]['spec']['volumes'] if 'configMap' in item]
        init['name'] = 'fixture-other-bootstrap'
        with self.assertRaisesRegex(ValueError, 'PostgreSQL bootstrap mount or source changed'):
            receipt('rust', (c, v, p))
        c, v, p = capture()
        p['items'][0]['spec']['containers'][0]['readinessProbe']['exec']['command'] = ['true']
        with self.assertRaisesRegex(ValueError, 'no longer checks both isolated database roles'):
            receipt('rust', (c, v, p))

    def test_rejects_wrong_pilot_namespace(self):
        c, v, p = capture()
        v['spec']['claimRef']['namespace'] = 'chat-k3s'
        with self.assertRaisesRegex(ValueError, 'exact pilot PVC UID'):
            receipt('rust', (c, v, p))

    def test_rejects_reused_receipt_or_unrelated_phase_capture(self):
        before, after = receipt('rust'), receipt('dotnet')
        for invalid in (deepcopy(before), {**after, 'observedAt': before['observedAt']},
                        {**after, 'messagesPodUid': before['messagesPodUid']},
                        {**after, 'messagesDeploymentUid': 'different'},
                        {**after, 'messagesGeneration': before['messagesGeneration']},
                        receipt('dotnet', run_id='00000000-0000-0000-0000-000000000002')):
            with self.assertRaisesRegex(ValueError, 'not two ordered phase captures'):
                storage.compare(before, invalid)


if __name__ == '__main__':
    unittest.main()
