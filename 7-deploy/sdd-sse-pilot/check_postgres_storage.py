#!/usr/bin/env python3
"""Bind pilot PostgreSQL storage evidence across phases using local JSON only."""

import argparse
import hashlib
import json
from pathlib import Path
import re
from uuid import UUID

from check_messages_endpoint import reviewed_environment, reviewed_isolation, reviewed_probes
from pilot_time import observed_utc
from render import DB_INIT, IMAGES, NODE, NS, base, labels

CLAIM = 'postgres'
STORAGE_CLASS = 'local-path'
SIZE = '2Gi'
STORAGE_PROFILE = 'local-path/2Gi/ReadWriteOnce/Filesystem/Delete'
PROVISIONER_ROOT = '/var/lib/rancher/k3s/storage'
PV_BASE_FIELDS = {'accessModes', 'capacity', 'claimRef', 'nodeAffinity', 'persistentVolumeReclaimPolicy',
                  'storageClassName', 'volumeMode', 'mountOptions', 'volumeAttributesClassName'}
CONFIG = 'sha256:15316c337be9290eff799ec243b007491d7602901ffc16c0428ad018f8059935'
MOUNT = '/var/lib/postgresql/data'
INIT_MOUNT = '/docker-entrypoint-initdb.d'
BOOT_SCOPE = 'DO-P2/bootstrap-inputs-only'
READY_SCOPE = 'DO-P2/postgres-pod-and-storage-only'
SCRIPT_SHA256 = hashlib.sha256(DB_INIT.encode('utf-8')).hexdigest()
FIELDS = ('namespace', 'node', 'claimName', 'claimUid', 'volumeName', 'volumeUid',
           'postgresPodName', 'postgresPodUid', 'postgresPodIp', 'postgresContainerId', 'imageRef', 'configMapUid',
           'scriptSha256', 'storageProfile', 'volumeSource', 'volumePathSha256')


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def reviewed_init_uid(configmap):
    cm = configmap['metadata']
    require(configmap['kind'] == 'ConfigMap' and cm['name'] == 'postgres-init' and cm['namespace'] == NS
            and not cm.get('deletionTimestamp') and isinstance(cm.get('uid'), str) and cm['uid']
            and configmap['data'] == {'01-sdd.sh': DB_INIT} and not configmap.get('binaryData'),
            'bootstrap ConfigMap is not the reviewed script')
    return cm['uid']


def reviewed_claim_spec(spec):
    return (spec['storageClassName'] == STORAGE_CLASS and spec['accessModes'] == ['ReadWriteOnce']
            and spec.get('volumeMode', 'Filesystem') == 'Filesystem'
            and spec['resources']['requests'] == {'storage': SIZE} and not spec['resources'].get('limits')
            and not spec.get('volumeAttributesClassName')
            and all(spec.get(k) is None for k in ('dataSource', 'dataSourceRef', 'selector')))


def bootstrap(configmap, claim):
    init_uid = reviewed_init_uid(configmap)
    pm, spec = claim['metadata'], claim['spec']
    require(claim['kind'] == 'PersistentVolumeClaim' and pm['name'] == CLAIM and pm['namespace'] == NS
            and not pm.get('deletionTimestamp') and pm.get('uid')
            and claim['status']['phase'] == 'Pending' and reviewed_claim_spec(spec) and not spec.get('volumeName'),
            'PVC is not the reviewed pending claim without a data source')
    return {'result': 'PASS', 'scope': BOOT_SCOPE, 'namespace': NS,
            'configMapUid': init_uid, 'scriptSha256': SCRIPT_SHA256,
            'claimUid': pm['uid']}


def reviewed_volume_path(volume_name):
    require(len(volume_name) <= 253 and re.fullmatch(r'[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?', volume_name),
            'wrong bound PV name')
    return f'{PROVISIONER_ROOT}/{volume_name}_{NS}_{CLAIM}'


def reviewed_volume_source(spec, volume_name):
    path = reviewed_volume_path(volume_name)
    require(spec['nodeAffinity'] == {'required': {'nodeSelectorTerms': [
        {'matchExpressions': [{'key': 'kubernetes.io/hostname', 'operator': 'In', 'values': [NODE]}]}]}},
        'PV node affinity differs from the single pilot node')
    source_fields = spec.keys() - PV_BASE_FIELDS
    require(source_fields in ({'local'}, {'hostPath'}) and not spec.get('mountOptions'),
            'wrong or ambiguous local PV source')
    source, = source_fields
    expected = {'path': path} if source == 'local' else {'path': path, 'type': 'DirectoryOrCreate'}
    require(spec[source] == expected, 'PV path or directory type differs from the reviewed local provisioner default')
    return {'volumeSource': source, 'volumePathSha256': hashlib.sha256(path.encode('utf-8')).hexdigest()}


def postgres_binding(claim, volume, pods, configmap, initial):
    cm, cs = claim['metadata'], claim['spec']
    require(claim['kind'] == 'PersistentVolumeClaim' and cm['namespace'] == NS and cm['name'] == CLAIM
             and not cm.get('deletionTimestamp') and claim['status']['phase'] == 'Bound'
             and reviewed_claim_spec(cs), 'bound PVC differs from the reviewed profile')
    vm, vs = volume['metadata'], volume['spec']
    bound = vs['claimRef']
    require(volume['kind'] == 'PersistentVolume' and not vm.get('namespace') and not vm.get('deletionTimestamp')
            and vm['name'] == cs['volumeName'] and volume['status']['phase'] == 'Bound'
            and vs['storageClassName'] == STORAGE_CLASS
            and (bound['namespace'], bound['name'], bound['uid']) == (NS, CLAIM, cm['uid']),
             'PV is not bound to the exact pilot PVC UID')
    require(vs.get('volumeMode', 'Filesystem') == 'Filesystem' and vs['capacity'] == {'storage': SIZE}
            and vs['accessModes'] == ['ReadWriteOnce'] and vs['persistentVolumeReclaimPolicy'] == 'Delete'
            and not vs.get('volumeAttributesClassName'), 'bound PV differs from the reviewed profile')
    backing = reviewed_volume_source(vs, vm['name'])
    init_uid = reviewed_init_uid(configmap)
    require((initial['result'], initial['scope'], initial['namespace'], initial['configMapUid'],
             initial['claimUid'], initial['scriptSha256'])
            == ('PASS', BOOT_SCOPE, NS, init_uid, cm['uid'], SCRIPT_SHA256),
            'bound PVC or ConfigMap does not match the pre-start bootstrap receipt')

    require(len(pods['items']) == 1, 'old, missing or extra PostgreSQL pod')
    pod = pods['items'][0]
    pm, ps, state = pod['metadata'], pod['spec'], pod['status']
    require(pod.get('kind', 'Pod') == 'Pod' and len(pm['name']) <= 253
            and re.fullmatch(r'postgres-[a-z0-9](?:[a-z0-9-]*[a-z0-9])?', pm['name']),
            'not an expected PostgreSQL pod name')
    require(pm['namespace'] == NS and all(pm['labels'].get(k) == v for k, v in labels('postgres').items())
            and not pm.get('deletionTimestamp') and ps['nodeName'] == NODE and state['phase'] == 'Running'
            and any(c['type'] == 'Ready' and c['status'] == 'True' for c in state['conditions']),
            'wrong, terminating or unready PostgreSQL pod')
    container, = ps['containers']
    live, = state['containerStatuses']
    expected = IMAGES['postgres']
    image_id = live['imageID'].removeprefix('containerd://').removeprefix('docker-pullable://')
    require(container['name'] == live['name'] == 'postgres' and container['image'] == expected
            and live['ready'] is True and 'running' in live['state']
            and image_id in (expected, CONFIG, expected.rsplit('@', 1)[1]), 'wrong PostgreSQL container image')
    require(reviewed_isolation(ps, postgres=True), 'PostgreSQL pod isolation differs from the reviewed scope')

    mount, = [v for v in container['volumeMounts'] if v['mountPath'] == MOUNT]
    data, = [v for v in ps['volumes'] if v['name'] == mount['name']]
    pgdata, = [v for v in container['env'] if v['name'] == 'PGDATA']
    require(not (mount.get('subPath') or mount.get('subPathExpr') or mount.get('readOnly'))
            and data['persistentVolumeClaim']['claimName'] == CLAIM
            and not data['persistentVolumeClaim'].get('readOnly') and pgdata['value'] == MOUNT + '/pgdata',
            'database data does not use the reviewed claim mount')

    reviewed, = [o['spec']['template']['spec']['containers'][0] for o in base()
                 if o['kind'] == 'Deployment' and o['metadata']['name'] == 'postgres']
    require(reviewed_environment(container, reviewed), 'PostgreSQL environment or start command changed')
    require(reviewed_probes(container, reviewed), 'PostgreSQL probes or lifecycle differ from the reviewed scope')
    init, = [v for v in container['volumeMounts'] if v['mountPath'] == INIT_MOUNT]
    init_source, = [v['configMap'] for v in ps['volumes'] if v['name'] == init['name']]
    require(init.get('readOnly') is True and not init.get('subPath') and not init.get('subPathExpr')
            and init_source['name'] == 'postgres-init' and not init_source.get('optional')
            and not init_source.get('items') and init_source.get('defaultMode', 0o644) == 0o644,
            'PostgreSQL bootstrap mount or source changed')
    result = dict(namespace=NS, node=NODE, claimName=CLAIM, claimUid=cm['uid'],
                  volumeName=vm['name'], volumeUid=vm['uid'], postgresPodName=pm['name'], postgresPodUid=pm['uid'],
                  postgresPodIp=state['podIP'], postgresContainerId=live['containerID'], imageRef=expected,
                   configMapUid=init_uid, scriptSha256=SCRIPT_SHA256, storageProfile=STORAGE_PROFILE, **backing)
    require(all(isinstance(result[k], str) and result[k] for k in FIELDS), 'missing storage identity')
    return result


def ready(claim, volume, pods, configmap, initial, *, run_id, observed_at):
    require(str(UUID(run_id)) == run_id, 'run ID must be a canonical UUID')
    observed_utc(observed_at)
    result = postgres_binding(claim, volume, pods, configmap, initial)
    return {'result': 'PASS', 'scope': READY_SCOPE, 'runId': run_id, 'observedAt': observed_at, **result}


def snapshot(claim, volume, pods, endpoint, configmap, initial, postgres_ready, *, run_id, observed_at):
    require(str(UUID(run_id)) == run_id, 'run ID must be a canonical UUID')
    capture_at = observed_utc(observed_at)
    phase = endpoint['phase']
    require(phase in ('rust', 'dotnet') and endpoint['result'] == 'PASS' and endpoint['namespace'] == NS
            and endpoint['imageRef'] == IMAGES[phase] and endpoint['deploymentUid'] and endpoint['podUid']
            and type(endpoint['generation']) is int and endpoint['generation'] > 0,
            'expected a checked Messages endpoint for this phase')
    result = postgres_binding(claim, volume, pods, configmap, initial)
    match_ready_storage(result, postgres_ready, run_id=run_id, capture_at=capture_at)
    return {'result': 'PASS', 'phase': phase, 'runId': run_id, 'observedAt': observed_at,
            'messagesDeploymentUid': endpoint['deploymentUid'], 'messagesPodUid': endpoint['podUid'],
            'messagesGeneration': endpoint['generation'], **result}


def match_ready_storage(binding, postgres_ready, *, run_id, capture_at):
    require((postgres_ready['result'], postgres_ready['scope'], postgres_ready['runId']) == ('PASS', READY_SCOPE, run_id)
            and observed_utc(postgres_ready['observedAt']) <= capture_at
            and all(isinstance(binding.get(k), str) and binding[k] and postgres_ready[k] == binding[k] for k in FIELDS),
            'storage or PostgreSQL container differs from the original ready receipt')
    require((binding['namespace'], binding['node'], binding['claimName'], binding['imageRef'],
             binding['scriptSha256'], binding['storageProfile'])
            == (NS, NODE, CLAIM, IMAGES['postgres'], SCRIPT_SHA256, STORAGE_PROFILE),
            'storage receipt outside expected pilot scope')
    require_reviewed_path(binding)


def require_reviewed_path(binding):
    expected_path = reviewed_volume_path(binding['volumeName'])
    require(binding['volumeSource'] in ('local', 'hostPath') and binding['volumePathSha256']
            == hashlib.sha256(expected_path.encode('utf-8')).hexdigest(), 'receipt does not bind the reviewed PV path')


def compare(before, after):
    require(before['result'] == after['result'] == 'PASS', 'an input is not a PASS receipt')
    require(before['namespace'] == NS and before['node'] == NODE and before['claimName'] == CLAIM
             and before['imageRef'] == IMAGES['postgres'] and before['scriptSha256'] == SCRIPT_SHA256
             and before.get('storageProfile') == after.get('storageProfile') == STORAGE_PROFILE,
             'receipt outside expected pilot scope')
    require(before['phase'] == 'rust' and after['phase'] == 'dotnet'
            and str(UUID(before['runId'])) == before['runId'] == after['runId']
            and before['messagesDeploymentUid'] == after['messagesDeploymentUid'] and before['messagesDeploymentUid']
            and before['messagesPodUid'] and after['messagesPodUid'] and before['messagesPodUid'] != after['messagesPodUid']
            and all(type(r['messagesGeneration']) is int for r in (before, after))
            and 0 < before['messagesGeneration'] < after['messagesGeneration']
            and observed_utc(before['observedAt']) < observed_utc(after['observedAt']),
            'not two ordered phase captures of the same pilot run')
    for k in FIELDS:
        require(isinstance(before.get(k), str) and before[k] and before[k] == after.get(k),
                 'storage binding or PostgreSQL container identity changed')
    require_reviewed_path(before)
    return {'result': 'PASS', 'runId': before['runId'], 'beforeAt': before['observedAt'],
            'afterAt': after['observedAt'], **{k: before[k] for k in FIELDS}}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest='operation', required=True)
    boot = modes.add_parser('bootstrap')
    boot.add_argument('paths', nargs=2, type=Path, metavar='JSON')
    for mode, count in (('ready', 5), ('snapshot', 7)):
        scoped = modes.add_parser(mode)
        scoped.add_argument('paths', nargs=count, type=Path, metavar='JSON')
        scoped.add_argument('--run-id', required=True)
        scoped.add_argument('--observed-at', required=True)
    comp = modes.add_parser('compare')
    comp.add_argument('paths', nargs=2, type=Path, metavar='JSON')
    args = parser.parse_args()
    try:
        docs = [json.loads(p.read_text(encoding='utf-8-sig')) for p in args.paths]
        if args.operation == 'bootstrap':
            result = bootstrap(*docs)
        elif args.operation in ('ready', 'snapshot'):
            operation = ready if args.operation == 'ready' else snapshot
            result = operation(*docs, run_id=args.run_id, observed_at=args.observed_at)
        else:
            result = compare(*docs)
    except (OSError, KeyError, TypeError, ValueError, AttributeError):
        print('{"result":"STOP","reason":"incomplete or inconsistent pilot storage evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
