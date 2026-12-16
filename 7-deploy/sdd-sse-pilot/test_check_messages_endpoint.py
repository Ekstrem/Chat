from copy import deepcopy
import unittest

import check_messages_endpoint as check
import render


def captures(phase):
    dep = check.reviewed_deployment(phase)
    component = dep['metadata']['name']
    port = dep['spec']['template']['spec']['containers'][0]['ports'][0]['containerPort']
    spec = dep['spec']
    spec['replicas'] = 1
    dep['metadata'].update(generation=7, uid='deployment-uid')
    dep['status'] = dict(observedGeneration=7, replicas=1, updatedReplicas=1, readyReplicas=1, availableReplicas=1)
    pod = {
        'metadata': dict(namespace=check.NS, name=component + '-current', uid='pod-current', labels=render.labels(component)),
        'spec': dict(deepcopy(spec['template']['spec']), nodeName=render.NODE),
        'status': dict(phase='Running', podIP='10.244.0.41', conditions=[{'type': 'Ready', 'status': 'True'}],
                        containerStatuses=[dict(name=component, ready=True, state={'running': {}},
                                               imageID=check.CONFIG[phase])]),
    }
    eps = {
        'metadata': dict(namespace=check.NS, labels={'kubernetes.io/service-name': component}),
        'ports': [{'port': port, 'protocol': 'TCP'}],
        'endpoints': [dict(addresses=['10.244.0.41'], conditions={'ready': True, 'terminating': False},
                           targetRef=dict(kind='Pod', namespace=check.NS, uid='pod-current', name=component + '-current'))],
    }
    return dep, {'items': [pod]}, {'items': [eps]}


class TestEndpointHandoff(unittest.TestCase):
    def test_isolation_drift_in_template_or_live_pod_never_passes(self):
        for phase in check.CONFIG:
            for template in (True, False):
                for field, value in (('hostNetwork', True), ('hostPID', True), ('hostIPC', True),
                                      ('automountServiceAccountToken', True), ('enableServiceLinks', True),
                                      ('dnsPolicy', 'Default'), ('dnsConfig', {'nameservers': ['192.0.2.53']}),
                                      ('hostAliases', [{'ip': '192.0.2.10', 'hostnames': ['postgres']}]),
                                      ('runtimeClassName', 'other'), ('nodeSelector', {'kubernetes.io/hostname': 'other'}),
                                      ('ephemeralContainers', [{'name': 'diagnostic'}]),
                                     ('volumes', [{'name': 'token'}]), ('securityContext', {})):
                    with self.subTest(phase=phase, template=template, field=field):
                        d, p, e = captures(phase)
                        spec = d['spec']['template']['spec'] if template else p['items'][0]['spec']
                        spec[field] = value
                        with self.assertRaisesRegex(ValueError, 'pod isolation differs'):
                            check.current_endpoint(phase, d, p, e)

    def test_matching_runtime_image_does_not_hide_port_or_container_drift(self):
        for field in ('hostPort', 'imagePullPolicy', 'privileged', 'allowPrivilegeEscalation', 'capabilities'):
            d, p, e = captures('rust')
            container = p['items'][0]['spec']['containers'][0]
            if field == 'hostPort':
                container['ports'][0][field] = 8080
            elif field == 'imagePullPolicy':
                container[field] = 'IfNotPresent'
            else:
                container['securityContext'][field] = {'add': ['NET_ADMIN']} if field == 'capabilities' else True
            with self.assertRaisesRegex(ValueError, 'pod isolation differs'):
                check.current_endpoint('rust', d, p, e)

    def test_exact_pod_and_runtime_id_for_each_implementation(self):
        for phase in check.CONFIG:
            data = captures(phase)
            result = check.current_endpoint(phase, *data)
            self.assertEqual(result['podUid'], 'pod-current')
            self.assertEqual(result['imageRef'], render.IMAGES[phase])
            live = data[1]['items'][0]['status']['containerStatuses'][0]
            live['imageID'] = 'docker-pullable://' + render.IMAGES[phase]
            self.assertEqual(check.current_endpoint(phase, *data)['result'], 'PASS')

    def test_api_defaulted_http_probes_and_cluster_dns_pass(self):
        for phase in check.CONFIG:
            d, p, e = captures(phase)
            for spec in (d['spec']['template']['spec'], p['items'][0]['spec']):
                spec['dnsPolicy'] = 'ClusterFirst'
                for k, probe in spec['containers'][0].items():
                    if k.endswith('Probe'):
                        probe['httpGet']['scheme'] = 'HTTP'
                        probe['successThreshold'] = 1
                        probe.setdefault('failureThreshold', 3)
            self.assertEqual(check.current_endpoint(phase, d, p, e)['result'], 'PASS')

    def test_unchanged_pod_identity_does_not_hide_unreviewed_probes_or_hooks(self):
        for location in ('template', 'pod'):
            for mutation in ('http-host', 'readiness-exec', 'startup-timing', 'liveness', 'lifecycle'):
                with self.subTest(location=location, mutation=mutation):
                    d, p, e = captures('rust')
                    spec = d['spec']['template']['spec'] if location == 'template' else p['items'][0]['spec']
                    app, = spec['containers']
                    probe = {'exec': {'command': ['fixture-command']}}
                    if mutation == 'http-host': app['readinessProbe']['httpGet']['host'] = '192.0.2.99'
                    elif mutation == 'readiness-exec': app['readinessProbe'] = probe
                    elif mutation == 'startup-timing': app['startupProbe']['failureThreshold'] = 3
                    elif mutation == 'liveness': app['livenessProbe'] = probe
                    else: app['lifecycle'] = {'postStart': probe}
                    with self.assertRaisesRegex(ValueError, 'probes or lifecycle differ'):
                        check.current_endpoint('rust', d, p, e)

    def test_rejects_replaced_digest_and_stale_generation(self):
        d, p, e = captures('dotnet')
        p['items'][0]['status']['containerStatuses'][0]['imageID'] = (
            'sha256:2bf8158ad73f652b7a9787ad733c7ab04e51db92c958cd15c15275a5d244fab4')
        with self.assertRaisesRegex(ValueError, 'runtime image ID'):
            check.current_endpoint('dotnet', d, p, e)
        d, p, e = captures('dotnet')
        d['status']['observedGeneration'] -= 1
        with self.assertRaisesRegex(ValueError, 'current ready replica'):
            check.current_endpoint('dotnet', d, p, e)

    def test_rejects_old_pod_or_endpoint_even_if_not_ready(self):
        d, p, e = captures('dotnet')
        old = deepcopy(p['items'][0]); old['metadata']['uid'] = 'old-pod'
        p['items'].append(old)
        with self.assertRaisesRegex(ValueError, 'old, missing or extra Messages pod'):
            check.current_endpoint('dotnet', d, p, e)
        d, p, e = captures('dotnet')
        old_e = deepcopy(e['items'][0]['endpoints'][0]); old_e['conditions']['ready'] = False
        e['items'][0]['endpoints'].append(old_e)
        with self.assertRaisesRegex(ValueError, 'old, missing or extra Service endpoint'):
            check.current_endpoint('dotnet', d, p, e)

    def test_rejects_endpoint_with_wrong_pod_uid(self):
        d, p, e = captures('rust')
        e['items'][0]['endpoints'][0]['targetRef']['uid'] = 'unrelated'
        with self.assertRaisesRegex(ValueError, 'not the current ready Messages pod'):
            check.current_endpoint('rust', d, p, e)

    def test_rejects_wrong_namespace(self):
        d, p, e = captures('rust')
        d['metadata']['namespace'] = 'chat-k3s'
        with self.assertRaisesRegex(ValueError, 'wrong deployment'):
            check.current_endpoint('rust', d, p, e)

    def test_rejects_optional_auth_in_running_pod_and_secret_override(self):
        for mutation in ('optional', 'override'):
            d, p, e = captures('dotnet')
            env = p['items'][0]['spec']['containers'][0]['env']
            if mutation == 'optional':
                next(x for x in env if x['name'] == 'AuthMode')['value'] = 'optional'
            else:
                env.append({'name': 'CHAT_JWT_SIGNING_KEY', 'value': 'not-the-reviewed-test-key'})
            with self.assertRaisesRegex(ValueError, 'live pod does not specify'):
                check.current_endpoint('dotnet', d, p, e)

    def test_rejects_drift_of_read_db_or_access_endpoint(self):
        for phase, key in (('rust', 'CHAT_READ_POSTGRES_URL'), ('dotnet', 'ConnectionStrings__ReadDb'),
                           ('rust', 'Services__AccessControl'), ('dotnet', 'Services__AccessControlToken')):
            d, p, e = captures(phase)
            live = p['items'][0]['spec']['containers'][0]
            idx, = [i for i, item in enumerate(live['env']) if item['name'] == key]
            live['env'][idx] = {'name': key, 'value': 'fixture-not-the-reviewed-value'}
            with self.assertRaisesRegex(ValueError, 'live pod environment'):
                check.current_endpoint(phase, d, p, e)

    def test_rejects_rust_override_command_and_wrong_password_order(self):
        for mutation in ('precedence-alias', 'command', 'password-order'):
            d, p, e = captures('rust')
            tpl = d['spec']['template']['spec']['containers'][0]
            if mutation == 'precedence-alias':
                tpl['env'].append({'name': 'CHAT_ACCESS_CONTROL_URL', 'value': 'http://fixture-unreviewed/'})
            elif mutation == 'command':
                tpl['command'] = ['fixture-command']
            else:
                tpl['env'].append(tpl['env'].pop(0))
            with self.assertRaisesRegex(ValueError, 'deployment environment or start command changed'):
                check.current_endpoint('rust', d, p, e)

    def test_access_witness_is_bound_to_access_db_and_service(self):
        d, p, e = captures('access')
        self.assertEqual(check.current_endpoint('access', d, p, e)['port'], 8092)
        live = p['items'][0]['spec']['containers'][0]
        next(x for x in live['env'] if x['name'] == 'ConnectionStrings__ReadDb')['value'] += '-fixture'
        with self.assertRaisesRegex(ValueError, 'live pod environment'):
            check.current_endpoint('access', d, p, e)
        d, p, e = captures('access')
        e['items'][0]['metadata']['labels']['kubernetes.io/service-name'] = 'messages'
        with self.assertRaisesRegex(ValueError, 'belongs to another service'):
            check.current_endpoint('access', d, p, e)
        d, p, e = captures('access')
        e['items'][0]['ports'][0]['port'] = 8080
        with self.assertRaisesRegex(ValueError, 'unexpected Service endpoint port'):
            check.current_endpoint('access', d, p, e)


def stopped_captures():
    d, p, e = captures('rust')
    ready = check.current_endpoint('rust', d, p, e)
    d['spec']['replicas'] = 0
    d['metadata']['generation'] += 1
    d['status'] = {'observedGeneration': d['metadata']['generation'], 'replicas': 0}
    p['items'] = []
    e['items'][0]['endpoints'] = []
    return d, p, e, ready


class TestStoppedEndpoint(unittest.TestCase):
    def test_requires_reconciled_zero_with_previous_ready_receipt(self):
        receipt = check.stopped_endpoint('rust', *stopped_captures())
        self.assertEqual(receipt['phase'], 'stopped')
        self.assertEqual(receipt['previousPodUid'], 'pod-current')

    def test_can_attach_operator_utc_to_ready_and_stopped_receipts(self):
        timestamp = '2026-01-01T00:00:03.125Z'
        for capture in (lambda when: check.stopped_endpoint('rust', *stopped_captures(), observed_at=when),
                        lambda when: check.current_endpoint('dotnet', *captures('dotnet'), observed_at=when)):
            self.assertEqual(capture(timestamp)['observedAt'], timestamp)
            with self.assertRaisesRegex(ValueError, 'explicitly be UTC'):
                capture('2026-01-01T00:00:03')

    def test_rejects_stale_controller_or_pending_termination(self):
        d, p, e, ready = stopped_captures()
        d['status']['observedGeneration'] -= 1
        with self.assertRaisesRegex(ValueError, 'has not reconciled'):
            check.stopped_endpoint('rust', d, p, e, ready)
        d, p, e, ready = stopped_captures()
        d['status']['terminatingReplicas'] = 1
        with self.assertRaisesRegex(ValueError, 'has not reconciled'):
            check.stopped_endpoint('rust', d, p, e, ready)

    def test_rejects_terminating_endpoint_or_leftover_pod(self):
        d, p, e, ready = stopped_captures()
        e['items'][0]['endpoints'] = [{'conditions': {'ready': False, 'terminating': True}}]
        with self.assertRaisesRegex(ValueError, 'endpoint still present'):
            check.stopped_endpoint('rust', d, p, e, ready)
        d, p, e, ready = stopped_captures()
        p['items'] = [{'metadata': {'deletionTimestamp': '2026-01-01T00:00:00Z'}}]
        with self.assertRaisesRegex(ValueError, 'pod still present'):
            check.stopped_endpoint('rust', d, p, e, ready)

    def test_rejects_different_deployment_or_preemptively_changed_pin(self):
        d, p, e, ready = stopped_captures()
        d['metadata']['uid'] = 'another-deployment'
        with self.assertRaisesRegex(ValueError, 'preceding ready receipt'):
            check.stopped_endpoint('rust', d, p, e, ready)
        d, p, e, ready = stopped_captures()
        d['spec']['template']['spec']['containers'][0]['image'] = render.IMAGES['dotnet']
        with self.assertRaisesRegex(ValueError, 'old image pin changed'):
            check.stopped_endpoint('rust', d, p, e, ready)


if __name__ == '__main__':
    unittest.main()
