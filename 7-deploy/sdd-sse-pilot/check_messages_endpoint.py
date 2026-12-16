#!/usr/bin/env python3
"""Validate a ready pilot Messages/AccessControl endpoint or a stopped Messages deployment."""

import argparse
import json
from pathlib import Path

from pilot_time import observed_utc
from render import IMAGES, NODE, NS, base, labels, messages

CONFIG = {
    'rust': 'sha256:0f47eaec00664ebb10c0ae886d1cfdbb8ce5857deb71109b30f4a15094d913b9',
    'dotnet': 'sha256:d8a76b2b09932124c94ebe6971f328b93116315dce35ac06ce5afbad5f17edfb',
    'access': 'sha256:8439fd0caedaba81ed383e3deced6f535d23d6c0aa0ab0f3c430fc7bdce34ddd',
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


def reviewed_environment(container, expected):
    # Keep env order too: the DSN expands an earlier PG_PASSWORD entry.
    # Reject aliases (including those read ahead of Services__AccessControl in
    # Rust), command overrides and injected values, not just wrong hostnames.
    return (container.get('env') == expected['env'] and not container.get('envFrom')
             and not container.get('command') and not container.get('args'))


def canonical_probe(probe):
    if probe is None:
        return None
    result = {'initialDelaySeconds': 0, 'timeoutSeconds': 1, 'periodSeconds': 10,
              'successThreshold': 1, 'failureThreshold': 3, **probe}
    if 'httpGet' in result:
        result['httpGet'] = {'scheme': 'HTTP', **result['httpGet']}
    return result


def reviewed_probes(container, expected):
    # Ignore only Kubernetes' API defaults. A different handler, host override,
    # timing or extra action is a different pod, even with the pinned image.
    return (container.get('lifecycle') is None
            and all(canonical_probe(container.get(k)) == canonical_probe(expected.get(k))
                    for k in ('readinessProbe', 'startupProbe', 'livenessProbe')))


def reviewed_isolation(pod_spec, *, postgres=False):
    container, = pod_spec['containers']
    context = container.get('securityContext') or {}
    seccomp = {'type': 'RuntimeDefault'}
    volumes = pod_spec.get('volumes', [])
    mounts = container.get('volumeMounts', [])
    expected_volumes = {'data', 'init'} if postgres else set()
    return (all(pod_spec.get(field, False) is False for field in
                 ('hostNetwork', 'hostPID', 'hostIPC', 'shareProcessNamespace'))
            and pod_spec.get('nodeSelector') == {'kubernetes.io/hostname': NODE}
            and pod_spec.get('dnsPolicy', 'ClusterFirst') == 'ClusterFirst'
            and pod_spec.get('dnsConfig') is None and not pod_spec.get('hostAliases')
            and not pod_spec.get('runtimeClassName')
            and all(pod_spec.get(field) is False for field in ('automountServiceAccountToken', 'enableServiceLinks'))
            and not pod_spec.get('initContainers') and not pod_spec.get('ephemeralContainers')
            and (pod_spec.get('securityContext') or {}).get('seccompProfile') == seccomp
            and container.get('imagePullPolicy') == 'Never'
            and context.get('allowPrivilegeEscalation') is False and context.get('privileged', False) is False
            and context.get('procMount', 'Default') == 'Default' and context.get('seccompProfile', seccomp) == seccomp
            and not (context.get('capabilities') or {}).get('add') and not container.get('volumeDevices')
            and not any(p.get('hostIP') or p.get('hostPort') for p in container.get('ports', []))
            and len(volumes) == len(mounts) == len(expected_volumes)
            and {v['name'] for v in volumes} == {m['name'] for m in mounts} == expected_volumes)


def pilot_endpoints(slices, component='messages', port=8080):
    endpoints = []
    for es in slices['items']:
        sm = es['metadata']
        require(sm['namespace'] == NS and sm['labels'].get('kubernetes.io/service-name') == component,
                'endpoint slice belongs to another service or namespace')
        # A slice with no endpoints serializes as "endpoints": null or omits
        # the key; both mean no members and must not be invalid evidence.
        members = es.get('endpoints') or []
        require(isinstance(members, list), 'invalid endpoint list')
        if members:
            require(len(es['ports']) == 1 and es['ports'][0]['port'] == port
                    and es['ports'][0].get('protocol', 'TCP') == 'TCP',
                    'unexpected Service endpoint port')
        endpoints.extend(members)
    return endpoints


def with_observed_at(receipt, value):
    if value is not None:
        observed_utc(value)
        receipt['observedAt'] = value
    return receipt


def stopped_endpoint(implementation, deployment, pods, slices, previous, *, observed_at=None):
    require(implementation in ('rust', 'dotnet'), 'stop evidence is only for a Messages phase')
    meta = deployment['metadata']
    spec, status = deployment['spec'], deployment['status']
    require(deployment['kind'] == 'Deployment' and meta['namespace'] == NS and meta['name'] == 'messages'
            and spec['selector'] == {'matchLabels': labels('messages')}, 'wrong deployment')
    expected = IMAGES[implementation]
    container, = spec['template']['spec']['containers']
    require(container['name'] == 'messages' and container['image'] == expected,
            'old image pin changed before stop confirmation')
    require((previous['result'], previous['phase'], previous['namespace'], previous['deploymentUid'],
             previous['imageRef']) == ('PASS', implementation, NS, meta['uid'], expected)
            and previous['podUid'] and type(previous['generation']) is int
            and 0 < previous['generation'] < meta['generation'], 'wrong or stale preceding ready receipt')
    fields = ('replicas', 'updatedReplicas', 'readyReplicas', 'availableReplicas',
              'unavailableReplicas', 'terminatingReplicas')
    require(type(spec['replicas']) is int and spec['replicas'] == 0
            and status['observedGeneration'] == meta['generation']
            and all(type(status.get(k, 0)) is int and status.get(k, 0) == 0 for k in fields),
            'zero-replica scale has not reconciled')
    require(pods['items'] == [], 'old or extra Messages pod still present')
    require(not pilot_endpoints(slices), 'old or extra Messages endpoint still present')
    return with_observed_at({'result': 'PASS', 'phase': 'stopped', 'previousImplementation': implementation,
                             'namespace': NS, 'deploymentUid': meta['uid'], 'generation': meta['generation'],
                             'previousPodUid': previous['podUid'], 'previousGeneration': previous['generation'],
                             'imageRef': expected}, observed_at)


def reviewed_deployment(implementation):
    if implementation == 'access':
        deployment, = [o for o in base() if o['kind'] == 'Deployment' and o['metadata']['name'] == 'access']
        return deployment
    return messages(implementation)


def matches_image_id(implementation, image_id):
    expected = IMAGES[implementation]
    actual = image_id.removeprefix('containerd://').removeprefix('docker-pullable://')
    return actual in (expected, expected.rsplit('@', 1)[1], CONFIG[implementation])


def current_endpoint(implementation, deployment, pods, slices, *, observed_at=None):
    expected = IMAGES[implementation]
    reviewed = reviewed_deployment(implementation)['spec']['template']['spec']['containers'][0]
    component, port = reviewed['name'], reviewed['ports'][0]['containerPort']
    service_name = 'Messages' if component == 'messages' else 'AccessControl'
    meta = deployment['metadata']
    spec, status = deployment['spec'], deployment['status']
    require(deployment['kind'] == 'Deployment' and meta['namespace'] == NS and meta['name'] == component,
            'wrong deployment')
    require(spec['replicas'] == 1 and status['observedGeneration'] == meta['generation']
            and all(status.get(field) == 1 for field in ('replicas', 'updatedReplicas', 'readyReplicas', 'availableReplicas')),
            'deployment is not one current ready replica')
    wanted_labels = labels(component)
    require(spec['selector'] == {'matchLabels': wanted_labels}, 'wrong deployment selector')
    template_spec = spec['template']['spec']
    template = template_spec['containers']
    require(len(template) == 1 and template[0]['name'] == component and template[0]['image'] == expected,
            'wrong deployment image pin')
    require(required_auth(template[0]), 'deployment does not specify only the reviewed required JWT configuration')
    require(reviewed_environment(template[0], reviewed), 'deployment environment or start command changed')
    require(reviewed_probes(template[0], reviewed), 'deployment probes or lifecycle differ from the reviewed scope')
    require(reviewed_isolation(template_spec), 'deployment pod isolation differs from the reviewed scope')

    require(len(pods['items']) == 1, f'old, missing or extra {service_name} pod')
    pod = pods['items'][0]
    pm, ps = pod['metadata'], pod['status']
    require(pm['namespace'] == NS and all(pm['labels'].get(k) == v for k, v in wanted_labels.items())
            and not pm.get('deletionTimestamp') and pod['spec']['nodeName'] == NODE,
            'pod is not the expected non-terminating pilot pod')
    require(ps['phase'] == 'Running' and any(x['type'] == 'Ready' and x['status'] == 'True'
                                             for x in ps['conditions']), 'pod is not Ready')
    container, = pod['spec']['containers']
    live, = ps['containerStatuses']
    require(live['name'] == container['name'] == component and container['image'] == expected
            and live['ready'] is True and 'running' in live['state'], 'container or pod pin mismatch')
    require(required_auth(container), 'live pod does not specify the reviewed required JWT configuration')
    require(reviewed_environment(container, reviewed), 'live pod environment or start command changed')
    require(reviewed_probes(container, reviewed), 'live pod probes or lifecycle differ from the reviewed scope')
    require(reviewed_isolation(pod['spec']), 'live pod isolation differs from the reviewed scope')
    image_id = live['imageID']
    require(matches_image_id(implementation, image_id), 'runtime image ID does not match the pin')

    endpoints = pilot_endpoints(slices, component, port)
    require(len(endpoints) == 1, 'old, missing or extra Service endpoint')
    e = endpoints[0]
    ref = e.get('targetRef') or {}
    conditions = e.get('conditions') or {}
    require((ref.get('kind'), ref.get('namespace'), ref.get('uid'), ref.get('name')) == (
            'Pod', NS, pm['uid'], pm['name']) and conditions.get('ready') is True
            and conditions.get('terminating') is not True and e['addresses'] == [ps['podIP']],
             f'Service endpoint is not the current ready {service_name} pod')
    return with_observed_at({'result': 'PASS', 'phase': implementation, 'namespace': NS, 'deploymentUid': meta['uid'],
                             'generation': meta['generation'], 'podUid': pm['uid'], 'pod': pm['name'], 'podIp': ps['podIP'],
                             'imageRef': expected, 'imageID': image_id, 'port': port}, observed_at)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('phase', choices=tuple(CONFIG))
    for name in ('deployment', 'pods', 'endpoint_slices'):
        p.add_argument(name, type=Path)
    p.add_argument('--stopped-after', type=Path, metavar='READY_JSON',
                   help='require reconciled zero replicas after this previous ready receipt')
    p.add_argument('--observed-at', help='operator UTC at completion of this snapshot; required for rollback handoff')
    args = p.parse_args()
    try:
        docs = [json.loads(path.read_text(encoding='utf-8-sig')) for path in (
            args.deployment, args.pods, args.endpoint_slices)]
        result = (stopped_endpoint(args.phase, *docs, json.loads(args.stopped_after.read_text(encoding='utf-8-sig')),
                                   observed_at=args.observed_at)
                  if args.stopped_after else current_endpoint(args.phase, *docs, observed_at=args.observed_at))
    except (OSError, KeyError, TypeError, ValueError, AttributeError):
        print('{"result":"STOP","reason":"incomplete or inconsistent pilot endpoint evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
