from copy import deepcopy
import unittest

import check_postgres_storage as storage
import render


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


class TestStorageHandoff(unittest.TestCase):
    def test_exact_pvc_pv_and_container_identity(self):
        receipt = storage.snapshot(*capture())
        self.assertEqual(receipt['claimUid'], 'claim-uid')
        self.assertEqual(receipt['volumeUid'], 'volume-uid')
        self.assertEqual(storage.compare(receipt, deepcopy(receipt)), receipt)

    def test_rejects_reused_pvc_name_with_different_uid(self):
        c, v, p = capture()
        c['metadata']['uid'] = 'recreated-claim'
        with self.assertRaisesRegex(ValueError, 'exact pilot PVC UID'):
            storage.snapshot(c, v, p)

    def test_rejects_mismatched_volume_or_container_across_phases(self):
        before = storage.snapshot(*capture())
        for field in ('volumeUid', 'claimUid', 'postgresPodUid', 'postgresContainerId'):
            changed = {**before, field: 'replacement'}
            with self.assertRaisesRegex(ValueError, 'identity changed'):
                storage.compare(before, changed)

    def test_rejects_alternate_pgdata_path_on_same_volume(self):
        c, v, p = capture()
        env = p['items'][0]['spec']['containers'][0]['env']
        next(x for x in env if x['name'] == 'PGDATA')['value'] += '-new'
        with self.assertRaisesRegex(ValueError, 'does not use the reviewed claim'):
            storage.snapshot(c, v, p)

    def test_rejects_wrong_pilot_namespace(self):
        c, v, p = capture()
        v['spec']['claimRef']['namespace'] = 'chat-k3s'
        with self.assertRaisesRegex(ValueError, 'exact pilot PVC UID'):
            storage.snapshot(c, v, p)


if __name__ == '__main__':
    unittest.main()
