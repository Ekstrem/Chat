from copy import deepcopy
import unittest

import check_messages_endpoint as check
import render


def captures(phase):
    dep = render.messages(phase)
    spec = dep['spec']
    spec['replicas'] = 1
    dep['metadata'].update(generation=7, uid='deployment-uid')
    dep['status'] = dict(observedGeneration=7, replicas=1, updatedReplicas=1, readyReplicas=1, availableReplicas=1)
    pod = {
        'metadata': dict(namespace=check.NS, name='messages-current', uid='pod-current', labels=render.labels('messages')),
        'spec': dict(nodeName=render.NODE, containers=deepcopy(spec['template']['spec']['containers'])),
        'status': dict(phase='Running', podIP='10.244.0.41', conditions=[{'type': 'Ready', 'status': 'True'}],
                       containerStatuses=[dict(name='messages', ready=True, state={'running': {}},
                                               imageID=check.CONFIG[phase])]),
    }
    eps = {
        'metadata': dict(namespace=check.NS, labels={'kubernetes.io/service-name': 'messages'}),
        'ports': [{'port': 8080, 'protocol': 'TCP'}],
        'endpoints': [dict(addresses=['10.244.0.41'], conditions={'ready': True, 'terminating': False},
                           targetRef=dict(kind='Pod', namespace=check.NS, uid='pod-current', name='messages-current'))],
    }
    return dep, {'items': [pod]}, {'items': [eps]}


class TestEndpointHandoff(unittest.TestCase):
    def test_exact_pod_and_runtime_id_for_each_implementation(self):
        for phase in check.CONFIG:
            data = captures(phase)
            result = check.current_endpoint(phase, *data)
            self.assertEqual(result['podUid'], 'pod-current')
            self.assertEqual(result['imageRef'], render.IMAGES[phase])
            live = data[1]['items'][0]['status']['containerStatuses'][0]
            live['imageID'] = 'docker-pullable://' + render.IMAGES[phase]
            self.assertEqual(check.current_endpoint(phase, *data)['result'], 'PASS')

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


if __name__ == '__main__':
    unittest.main()
