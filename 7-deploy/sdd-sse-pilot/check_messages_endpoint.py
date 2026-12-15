#!/usr/bin/env python3
"""Validate local Kubernetes JSON captures for a single pilot Messages endpoint."""

import argparse
import json
from pathlib import Path

from render import IMAGES, NODE, NS, labels

CONFIG = {
    'rust': 'sha256:0f47eaec00664ebb10c0ae886d1cfdbb8ce5857deb71109b30f4a15094d913b9',
    'dotnet': 'sha256:d8a76b2b09932124c94ebe6971f328b93116315dce35ac06ce5afbad5f17edfb',
}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def required_auth(container):
    raw = container.get('env', [])
    env = {e['name']: e for e in raw}
    key = env.get('Jwt__SigningKey', {}).get('valueFrom', {}).get('secretKeyRef')
    return (len(env) == len(raw) and not container.get('envFrom')
            and env.get('AuthMode') == {'name': 'AuthMode', 'value': 'required'}
            and key == {'name': 'sdd-auth', 'key': 'signing-key'}
            and not {'BypassAuth', 'CHAT_ALLOW_ANONYMOUS', 'CHAT_JWT_SIGNING_KEY'} & env.keys())


def current_endpoint(implementation, deployment, pods, slices):
    expected = IMAGES[implementation]
    manifest = expected.rsplit('@', 1)[1]
    meta = deployment['metadata']
    spec, status = deployment['spec'], deployment['status']
    require(deployment['kind'] == 'Deployment' and meta['namespace'] == NS and meta['name'] == 'messages',
            'wrong deployment')
    require(spec['replicas'] == 1 and status['observedGeneration'] == meta['generation']
            and all(status.get(field) == 1 for field in ('replicas', 'updatedReplicas', 'readyReplicas', 'availableReplicas')),
            'deployment is not one current ready replica')
    wanted_labels = labels('messages')
    require(spec['selector']['matchLabels'] == wanted_labels, 'wrong deployment selector')
    template = spec['template']['spec']['containers']
    require(len(template) == 1 and template[0]['name'] == 'messages' and template[0]['image'] == expected,
            'wrong deployment image pin')
    require(required_auth(template[0]), 'deployment does not specify only the reviewed required JWT configuration')

    require(len(pods['items']) == 1, 'old, missing or extra Messages pod')
    pod = pods['items'][0]
    pm, ps = pod['metadata'], pod['status']
    require(pm['namespace'] == NS and all(pm['labels'].get(k) == v for k, v in wanted_labels.items())
            and not pm.get('deletionTimestamp') and pod['spec']['nodeName'] == NODE,
            'pod is not the expected non-terminating pilot pod')
    require(ps['phase'] == 'Running' and any(x['type'] == 'Ready' and x['status'] == 'True'
                                             for x in ps['conditions']), 'pod is not Ready')
    container, = pod['spec']['containers']
    live, = ps['containerStatuses']
    require(live['name'] == container['name'] == 'messages' and container['image'] == expected
            and live['ready'] is True and 'running' in live['state'], 'container or pod pin mismatch')
    require(required_auth(container), 'live pod does not specify the reviewed required JWT configuration')
    image_id = live['imageID']
    actual = image_id.removeprefix('containerd://').removeprefix('docker-pullable://')
    require(actual in (expected, manifest, CONFIG[implementation]), 'runtime image ID does not match the pin')

    endpoints = []
    for es in slices['items']:
        sm = es['metadata']
        require(sm['namespace'] == NS and sm['labels'].get('kubernetes.io/service-name') == 'messages',
                'endpoint slice belongs to another service or namespace')
        if es['endpoints']:
            require(any(p['port'] == 8080 and p.get('protocol', 'TCP') == 'TCP' for p in es['ports']),
                    'unexpected Service endpoint port')
        endpoints.extend(es['endpoints'])
    require(len(endpoints) == 1, 'old, missing or extra Service endpoint')
    e = endpoints[0]
    ref = e.get('targetRef') or {}
    conditions = e.get('conditions') or {}
    require((ref.get('kind'), ref.get('namespace'), ref.get('uid'), ref.get('name')) == (
            'Pod', NS, pm['uid'], pm['name']) and conditions.get('ready') is True
            and conditions.get('terminating') is not True and e['addresses'] == [ps['podIP']],
            'Service endpoint is not the current ready Messages pod')
    return {'result': 'PASS', 'phase': implementation, 'namespace': NS, 'deploymentUid': meta['uid'],
            'generation': meta['generation'], 'podUid': pm['uid'], 'pod': pm['name'],
            'imageRef': expected, 'imageID': image_id, 'port': 8080}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('phase', choices=tuple(CONFIG))
    for name in ('deployment', 'pods', 'endpoint_slices'):
        p.add_argument(name, type=Path)
    args = p.parse_args()
    try:
        docs = [json.loads(path.read_text(encoding='utf-8-sig')) for path in (
            args.deployment, args.pods, args.endpoint_slices)]
        result = current_endpoint(args.phase, *docs)
    except (OSError, KeyError, TypeError, ValueError, AttributeError):
        print('{"result":"STOP","reason":"incomplete or inconsistent pilot endpoint evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
