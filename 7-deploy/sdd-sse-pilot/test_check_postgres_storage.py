from copy import deepcopy
import unittest

import check_postgres_storage as storage
import render

RUN_ID = '00000000-0000-0000-0000-000000000001'
PV_PATH = '/var/lib/rancher/k3s/storage/pv-exact_chat-sdd-pilot_postgres'


def capture():
    base = render.base()
    claim = next(x for x in base if x['kind'] == 'PersistentVolumeClaim')
    claim['metadata']['uid'] = 'claim-uid'
    claim['status'] = {'phase': 'Bound'}
    claim['spec']['volumeName'] = 'pv-exact'
    volume = {'kind': 'PersistentVolume', 'metadata': dict(name='pv-exact', uid='volume-uid'),
               'spec': dict(storageClassName='local-path', claimRef=dict(namespace=render.NS, name='postgres', uid='claim-uid'),
                            persistentVolumeReclaimPolicy='Delete', capacity={'storage': '2Gi'}, accessModes=['ReadWriteOnce'],
                            hostPath={'path': PV_PATH, 'type': 'DirectoryOrCreate'}, nodeAffinity={'required': {
                                'nodeSelectorTerms': [{'matchExpressions': [
                                    {'key': 'kubernetes.io/hostname', 'operator': 'In', 'values': [render.NODE]}]}]}}),
              'status': dict(phase='Bound')}
    d = next(x for x in base if x['kind'] == 'Deployment' and x['metadata']['name'] == 'postgres')
    podspec = deepcopy(d['spec']['template']['spec']); podspec['nodeName'] = render.NODE
    pod = {'metadata': dict(namespace=render.NS, name='postgres-656fff8759-vrbpw', uid='postgres-pod',
                            labels=render.labels('postgres')),
           'spec': podspec,
           'status': dict(phase='Running', podIP='192.0.2.3', conditions=[{'type': 'Ready', 'status': 'True'}],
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


def ready_receipt(docs=None, *, run_id=RUN_ID, observed_at='2026-01-01T00:00:00Z'):
    cfg, pending = bootstrap_captures()
    return storage.ready(*(docs or capture()), cfg, storage.bootstrap(cfg, pending),
                         run_id=run_id, observed_at=observed_at)


def receipt(phase, docs=None, *, run_id=RUN_ID, observed_at=None, configmap=None, initial=None, first_ready=None):
    endpoint = dict(result='PASS', namespace=render.NS, phase=phase, deploymentUid='messages-deployment',
                    podUid='messages-' + phase, imageRef=render.IMAGES[phase], generation=7 if phase == 'rust' else 10)
    observed_at = observed_at or f'2026-01-01T00:00:0{1 if phase == "rust" else 2}Z'
    cfg, pending = bootstrap_captures()
    return storage.snapshot(*(docs or capture()), endpoint, cfg if configmap is None else configmap,
                             storage.bootstrap(cfg, pending) if initial is None else initial,
                             ready_receipt(run_id=run_id) if first_ready is None else first_ready,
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

    def test_pre_access_ready_returns_the_exact_pod_without_messages(self):
        result = ready_receipt()
        self.assertEqual(result['scope'], 'DO-P2/postgres-pod-and-storage-only')
        self.assertEqual(result['postgresPodName'], 'postgres-656fff8759-vrbpw')
        self.assertEqual(result['postgresPodUid'], 'postgres-pod')
        self.assertEqual(result['claimUid'], 'claim-uid')
        self.assertEqual(result['storageProfile'], 'local-path/2Gi/ReadWriteOnce/Filesystem/Delete')
        self.assertNotIn('messagesPodUid', result)
        self.assertNotIn('env', result)

    def test_bound_pvc_drift_rejected_with_original_uid(self):
        mutations = {'dataSource': {'kind': 'VolumeSnapshot', 'name': 'old'}, 'dataSourceRef': {},
                     'selector': {}, 'accessModes': ['ReadWriteMany'], 'volumeMode': 'Block',
                     'resources': {'requests': {'storage': '3Gi'}}, 'volumeAttributesClassName': 'another'}
        for field, value in mutations.items():
            docs = capture()
            docs[0]['spec'][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'bound PVC differs'):
                ready_receipt(docs)

    def test_bound_pv_drift_rejected_with_original_uid_in_both_phases(self):
        mutations = {'persistentVolumeReclaimPolicy': 'Retain', 'capacity': {'storage': '1Gi'},
                     'accessModes': ['ReadWriteMany'], 'volumeMode': 'Block', 'volumeAttributesClassName': 'another'}
        for field, value in mutations.items():
            docs = capture()
            docs[1]['spec'][field] = value
            for phase in ('rust', 'dotnet'):
                with self.subTest(field=field, phase=phase), self.assertRaisesRegex(ValueError, 'bound PV differs'):
                    receipt(phase, docs)

    def test_compare_refuses_old_or_consistently_substituted_profile(self):
        for alternate in (None, 'local-path/2Gi/ReadWriteOnce/Filesystem/Retain'):
            before, after = receipt('rust'), receipt('dotnet')
            for doc in (before, after):
                if alternate is None:
                    del doc['storageProfile']
                else:
                    doc['storageProfile'] = alternate
            with self.assertRaisesRegex(ValueError, 'outside expected pilot scope'):
                storage.compare(before, after)

    def test_exact_backing_path_and_single_node_required_at_ready(self):
        for path in ('/var/lib/rancher/k3s/storage', PV_PATH.replace('chat-sdd-pilot', 'chat-k3s'),
                     PV_PATH.replace('/storage/', '/storage/other/../'), PV_PATH+'/', PV_PATH.replace('pv-exact', 'another-pv')):
            docs = capture()
            docs[1]['spec']['hostPath']['path'] = path
            with self.subTest(path=path), self.assertRaisesRegex(ValueError, 'PV path or directory type'):
                ready_receipt(docs)
        docs = capture()
        terms = docs[1]['spec']['nodeAffinity']['required']['nodeSelectorTerms']
        terms[0]['matchExpressions'][0]['values'].append('another-node')
        with self.assertRaisesRegex(ValueError, 'PV node affinity'):
            ready_receipt(docs)

    def test_distinguishes_local_and_hostpath_and_never_accepts_multiple_sources(self):
        docs = capture()
        hostpath = ready_receipt(docs)
        self.assertNotIn(PV_PATH, str(hostpath))
        docs[1]['spec']['local'] = {'path': PV_PATH}
        with self.assertRaisesRegex(ValueError, 'ambiguous local PV source'):
            ready_receipt(docs)
        del docs[1]['spec']['hostPath']
        local = ready_receipt(docs)
        self.assertEqual((hostpath['volumeSource'], local['volumeSource']), ('hostPath', 'local'))
        self.assertEqual(hostpath['volumePathSha256'], local['volumePathSha256'])
        with self.assertRaisesRegex(ValueError, 'differs from the original ready receipt'):
            receipt('dotnet', docs, first_ready=hostpath)

    def test_equal_forged_hash_cannot_replace_both_paths(self):
        before, after = receipt('rust'), receipt('dotnet')
        before['volumePathSha256'] = after['volumePathSha256'] = '0'*64
        with self.assertRaisesRegex(ValueError, 'does not bind the reviewed PV path'):
            storage.compare(before, after)

    def test_pre_access_ready_rejects_host_network_and_extra_mount(self):
        c, v, p = capture()
        p['items'][0]['spec']['hostNetwork'] = True
        with self.assertRaisesRegex(ValueError, 'pod isolation differs'):
            ready_receipt((c, v, p))
        c, v, p = capture()
        spec = p['items'][0]['spec']
        spec['volumes'].append({'name': 'extra', 'emptyDir': {}})
        spec['containers'][0]['volumeMounts'].append({'name': 'extra', 'mountPath': '/fixture-extra'})
        with self.assertRaisesRegex(ValueError, 'pod isolation differs'):
            ready_receipt((c, v, p))

    def test_pre_access_ready_rejects_bad_pod_name_or_extra_pod(self):
        c, v, p = capture()
        p['items'][0]['metadata']['name'] = 'another-postgres'
        with self.assertRaisesRegex(ValueError, 'expected PostgreSQL pod name'):
            ready_receipt((c, v, p))
        c, v, p = capture()
        p['items'].append(deepcopy(p['items'][0]))
        with self.assertRaisesRegex(ValueError, 'extra PostgreSQL pod'):
            ready_receipt((c, v, p))

    def test_both_rollback_phases_are_bound_to_the_initial_ready_postgres(self):
        c, v, p = capture()
        p['items'][0]['status']['containerStatuses'][0]['containerID'] = 'containerd://other'
        for phase in ('rust', 'dotnet'):
            with self.assertRaisesRegex(ValueError, 'differs from the original ready receipt'):
                receipt(phase, (c, v, p))
        for invalid in (ready_receipt(run_id='00000000-0000-0000-0000-000000000022'),
                        ready_receipt(observed_at='2026-01-01T00:00:03Z'),
                        {**ready_receipt(), 'scope': storage.BOOT_SCOPE}):
            with self.assertRaisesRegex(ValueError, 'differs from the original ready receipt'):
                receipt('rust', first_ready=invalid)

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
        with self.assertRaisesRegex(ValueError, 'PostgreSQL probes or lifecycle differ'):
            receipt('rust', (c, v, p))

    def test_postgres_checks_probe_defaults_and_rejects_lifecycle_and_dns_override(self):
        docs = capture()
        spec = docs[2]['items'][0]['spec']
        app, = spec['containers']
        spec['dnsPolicy'] = 'ClusterFirst'
        app['readinessProbe'].update(successThreshold=1, initialDelaySeconds=0)
        self.assertEqual(ready_receipt(docs)['result'], 'PASS')
        app['lifecycle'] = {'preStop': {'exec': {'command': ['fixture-command']}}}
        with self.assertRaisesRegex(ValueError, 'PostgreSQL probes or lifecycle differ'):
            ready_receipt(docs)
        del app['lifecycle']
        spec['dnsPolicy'] = 'Default'
        with self.assertRaisesRegex(ValueError, 'pod isolation differs'):
            ready_receipt(docs)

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
