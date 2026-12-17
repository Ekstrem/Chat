#!/usr/bin/env python3
"""Join DO-P3/P4 input witnesses; do not make or attest a replay request."""

import argparse
import hashlib
import json
from pathlib import Path
import sys

from check_access_ready import require_chat_canwrite
from check_messages_endpoint import matches_image_id
from check_network_objects import compare_phases as compare_network
from check_network_objects import validate_receipt as validate_network
from check_postgres_storage import compare as compare_storage
from check_postgres_storage import match_ready_storage, require
from check_sse_ready import check_admission, endpoint_identity, network_binding, unique_members
from compare_journal import compare as compare_journal, match_initial_database, require_replay_product
from compare_journal import validate as validate_journal
from pilot_time import observed_utc
from render import IMAGES, NS


def journal_window(order, phase, receipt):
    window = order['journalWindows'][phase]
    require(window['dbReceiptUtc'] == receipt['utc'], 'read window is for another journal receipt')
    start, end = observed_utc(window['startedAt']), observed_utc(window['finishedAt'])
    require(start <= end, 'journal read window is reversed')
    return start, end


def rust_input_order(order, journal, admitted_at, first_sql_start):
    witness = order['rustBeforeRollback']
    require(witness['messageIdB'] == journal['messageB'], 'B send observation belongs to another journal message')
    disconnected, sent, ack = (observed_utc(witness[field]) for field in
                               ('sseDisconnectedAt', 'messageBSendStartedAt', 'messageBAckAt'))
    require(admitted_at <= disconnected < sent <= ack <= first_sql_start,
            'B send must follow the Rust SSE disconnect and finish before the first A/B read')
    return witness


def before_stop_hash(journal, order, database_roles, network, admission, chat_canwrite, ready, storage, postgres_ready):
    # Later additions to the timeline are not inputs to the pre-stop checkpoint.
    timeline = {key: order[key] for key in ('runId', 'namespaceUid', 'messagesDeploymentUid', 'rustPodUid',
                                          'chatSenderRole', 'rustBeforeRollback')}
    timeline['journalWindowRust'] = order['journalWindows']['rust']
    inputs = dict(journal=journal, timeline=timeline, databaseRoles=database_roles, network=network, admission=admission,
                  chatCanWrite=chat_canwrite, rustReady=ready, storage=storage, postgresReady=postgres_ready)
    data = json.dumps(inputs, sort_keys=True, separators=(',', ':'), allow_nan=False).encode('ascii')
    return hashlib.sha256(data).hexdigest()


def before_stop(journal, order, database_roles, network, admission, chat_canwrite, ready, storage, postgres_ready):
    require_replay_product(journal)
    _, events, _ = validate_journal(journal)
    match_initial_database(journal, database_roles)
    run_id, ns_uid = order['runId'], order['namespaceUid']
    require(run_id == journal['runId'], 'different pilot run IDs')
    require_chat_canwrite(chat_canwrite, run_id=run_id, sender=order['chatSenderRole'], recipient=journal['recipient'])
    identity = endpoint_identity(ready, 'rust')
    require((identity['deploymentUid'], identity['podUid']) == (order['messagesDeploymentUid'], order['rustPodUid']),
            'ready Rust endpoint belongs to another run instance')
    start_admission, rechecked = check_admission(admission, phase='rust', run_id=run_id, namespace_uid=ns_uid,
                                                  deployment_uid=identity['deploymentUid'], generation=identity['generation'],
                                                  pod_uid=identity['podUid'])
    require(all(admission.get(key) == value for key, value in identity.items()), 'Rust endpoint changed after admission')
    network_at = validate_network(network, phase='rust', run_id=run_id, namespace_uid=ns_uid)
    require(observed_utc(admission['endpointObservedAt']) <= network_at <= start_admission
            and admission['networkWitness'] == network_binding(network), 'wrong Rust network snapshot for admission')
    start_sql, finish_sql = journal_window(order, 'rust', journal)
    rust_input_order(order, journal, rechecked, start_sql)
    rust_at = observed_utc(ready['observedAt'])
    require(finish_sql <= rust_at, 'Rust endpoint snapshot must follow the first A/B read')
    require((storage['result'], storage['phase'], storage['runId'], storage['messagesDeploymentUid'],
             storage['messagesPodUid'], storage['messagesGeneration'])
            == ('PASS', 'rust', run_id, identity['deploymentUid'], identity['podUid'], identity['generation'])
            and type(storage['messagesGeneration']) is int, 'storage receipt is for another Rust instance')
    storage_at = observed_utc(storage['observedAt'])
    require(rust_at <= storage_at, 'storage receipt predates the Rust endpoint snapshot')
    match_ready_storage(storage, postgres_ready, run_id=run_id, capture_at=storage_at)
    digest = before_stop_hash(journal, order, database_roles, network, admission, chat_canwrite, ready, storage, postgres_ready)
    return {'result': 'PASS', 'scope': 'DO-P3/before-stop-inputs-only', 'runId': run_id, 'rustPodUid': identity['podUid'],
             'inputsSha256': digest,
            'rustObservedAt': ready['observedAt'], 'eventIdB': events[1][0], 'sequenceB': events[1][2],
            'pvcUid': storage['claimUid'], 'pvUid': storage['volumeUid'], 'storageObservedAt': storage['observedAt']}


def handoff(journal_rust, journal_dotnet, storage_rust, storage_dotnet, order, stopped, ready, database_roles,
            network_rust, network_dotnet, admission_rust, admission_dotnet, chat_canwrite, rust_ready,
            postgres_ready, before_stop_receipt):
    require_replay_product(journal_rust, journal_dotnet)
    journal = compare_journal(journal_rust, journal_dotnet)
    storage = compare_storage(storage_rust, storage_dotnet)
    match_initial_database(journal_rust, database_roles)
    run_id = journal_rust['runId']
    require(run_id == storage['runId'] == order['runId'], 'different pilot run IDs')
    require_chat_canwrite(chat_canwrite, run_id=run_id, sender=order['chatSenderRole'],
                          recipient=journal_rust['recipient'])
    require(storage_rust['messagesDeploymentUid'] == order['messagesDeploymentUid']
            and storage_rust['messagesPodUid'] == order['rustPodUid']
            and storage_dotnet['messagesPodUid'] == order['dotnetPodUid'],
            'phase timeline refers to other Messages instances')
    require((stopped['result'], stopped['phase'], stopped['namespace'], stopped['previousImplementation'],
             stopped['imageRef'], stopped['deploymentUid'], stopped['previousPodUid'])
            == ('PASS', 'stopped', NS, 'rust', IMAGES['rust'], order['messagesDeploymentUid'], order['rustPodUid']),
            'stop receipt refers to another deployment, phase or pod')
    prior_generation, stopped_generation = stopped['previousGeneration'], stopped['generation']
    require(type(prior_generation) is int and type(stopped_generation) is int
            and prior_generation == storage_rust['messagesGeneration']
            and prior_generation < stopped_generation < storage_dotnet['messagesGeneration'],
            'stop generation is unrelated to the two ready generations')
    require((ready['result'], ready['phase'], ready['namespace'], ready['imageRef'], ready['deploymentUid'],
             ready['podUid'], ready['generation'])
            == ('PASS', 'dotnet', NS, IMAGES['dotnet'], order['messagesDeploymentUid'], order['dotnetPodUid'],
                storage_dotnet['messagesGeneration'])
            and type(ready['generation']) is int and ready['port'] == 8080
            and matches_image_id('dotnet', ready['imageID']), 'ready receipt refers to another .NET endpoint')

    # Database timestamps only order the two SQL witnesses within PostgreSQL.
    # Cross-system ordering uses witnessed query intervals on the operator clock.
    start_before, a_before = journal_window(order, 'rust', journal_rust)
    a_after, _ = journal_window(order, 'dotnet', journal_dotnet)
    s_before = observed_utc(storage['beforeAt'])
    s_after = observed_utc(storage['afterAt'])
    old_absent = observed_utc(stopped['observedAt'])
    dotnet_ready = observed_utc(ready['observedAt'])
    require(old_absent == observed_utc(order['rustAbsentAt']) and dotnet_ready == observed_utc(order['dotnetReadyAt']),
            'timeline does not match the two endpoint observations')
    require(max(a_before, s_before) < old_absent < dotnet_ready <= min(a_after, s_after),
            'journal and storage captures do not bracket the recorded rollback')
    compare_network(network_rust, network_dotnet, run_id=run_id, namespace_uid=order['namespaceUid'],
                    rust_absent=old_absent, dotnet_ready=dotnet_ready)
    rust_admission_start, rust_rechecked = check_admission(
        admission_rust, phase='rust', run_id=run_id, namespace_uid=order['namespaceUid'],
        deployment_uid=order['messagesDeploymentUid'], generation=prior_generation, pod_uid=order['rustPodUid'])
    dotnet_admission_start, _ = check_admission(admission_dotnet, phase='dotnet', run_id=run_id,
                                                namespace_uid=order['namespaceUid'], deployment_uid=ready['deploymentUid'],
                                                generation=ready['generation'], pod_uid=ready['podUid'])
    require(rust_rechecked <= start_before and dotnet_ready <= dotnet_admission_start
             and observed_utc(admission_dotnet['endpointObservedAt']) == dotnet_ready
             and all(admission_dotnet[k] == ready[k] for k in ('imageID', 'pod', 'podIp')),
            'admission captures do not match the recorded phases')
    require(observed_utc(admission_rust['endpointObservedAt']) <= observed_utc(network_rust['observedAt'])
            <= rust_admission_start and observed_utc(network_dotnet['observedAt']) <= dotnet_admission_start,
            'network capture must follow readiness and precede SSE admission in each phase')
    require(admission_rust['networkWitness'] == network_binding(network_rust)
            and admission_dotnet['networkWitness'] == network_binding(network_dotnet),
            'network receipt differs from the one used before SSE admission')
    rust_input = rust_input_order(order, journal_rust, rust_rechecked, start_before)
    checked_before_stop = before_stop(journal_rust, order, database_roles, network_rust, admission_rust, chat_canwrite,
                                      rust_ready, storage_rust, postgres_ready)
    require(before_stop_receipt == checked_before_stop, 'before-stop receipt differs from the checked Rust inputs')

    return {'result': 'PASS', 'scope': 'DO-P3/P4-inputs-only', 'runId': run_id,
             'beforeStopInputsSha256': checked_before_stop['inputsSha256'],
             'replayProduct': journal_rust['product'], 'chatCanWriteScope': chat_canwrite['scope'],
             'namespaceUid': order['namespaceUid'], 'networkRustObservedAt': network_rust['observedAt'],
            'networkDotnetObservedAt': network_dotnet['observedAt'],
             'rustAdmissionFinishedAt': admission_rust['finishedAt'],
             'dotnetAdmissionFinishedAt': admission_dotnet['finishedAt'],
             'rustEndpointRecheckedAt': admission_rust['endpointRecheckedAt'],
             'dotnetEndpointRecheckedAt': admission_dotnet['endpointRecheckedAt'],
            'eventIdA': journal_rust['eventA'], 'eventIdB': journal['eventIdB'],
            'sequenceB': journal['sequenceB'], 'dbSystemId': journal_rust['systemId'],
             'messagesDatabaseOid': journal_rust['databaseOid'], 'journalOid': journal_rust['journalOid'],
             'journalSequenceOid': journal_rust['sequenceOid'],
             'pvcUid': storage['claimUid'], 'pvUid': storage['volumeUid'],
             'pvSource': storage['volumeSource'], 'pvPathSha256': storage['volumePathSha256'],
             'postgresInitConfigMapUid': storage['configMapUid'], 'postgresInitScriptSha256': storage['scriptSha256'],
            'rustPodUid': order['rustPodUid'], 'dotnetPodUid': order['dotnetPodUid'],
             'messagesStoppedGeneration': stopped_generation,
             'rustSseDisconnectedAt': rust_input['sseDisconnectedAt'],
             'messageBSendStartedAt': rust_input['messageBSendStartedAt'],
             'messageBAckAt': rust_input['messageBAckAt'],
             'journalRustQueryFinishedAt': order['journalWindows']['rust']['finishedAt'],
            'journalDotnetQueryStartedAt': order['journalWindows']['dotnet']['startedAt'],
             'rustAbsentAt': stopped['observedAt'], 'dotnetReadyAt': ready['observedAt']}


def main(argv=None):
    args = list(sys.argv[1:] if argv is None else argv)
    pre_stop = args[:1] == ['before-stop']
    if pre_stop:
        p = argparse.ArgumentParser(prog='check_rollback_handoff.py before-stop',
                                    description='Validate DO-P3 inputs before stopping Rust (no cluster access).')
        names = ('journal_rust', 'timeline', 'database_roles', 'network_rust', 'admission_rust', 'chat_canwrite',
                 'rust_ready', 'storage_rust', 'postgres_ready')
        args = args[1:]
    else:
        p = argparse.ArgumentParser(description=__doc__, epilog='Use before-stop --help to check the earlier DO-P3 gate.')
        names = ('journal_rust', 'journal_dotnet', 'storage_rust', 'storage_dotnet', 'timeline', 'stopped', 'ready',
                 'database_roles', 'network_rust', 'network_dotnet', 'admission_rust', 'admission_dotnet', 'chat_canwrite',
                 'rust_ready', 'postgres_ready', 'before_stop_receipt')
    for name in names:
        p.add_argument(name, type=Path)
    values = p.parse_args(args)
    try:
        payload = [json.loads(getattr(values, name).read_text(encoding='utf-8-sig'), object_pairs_hook=unique_members)
                   for name in names]
        result = (before_stop if pre_stop else handoff)(*payload)
    except (OSError, KeyError, TypeError, ValueError, AttributeError, RecursionError):
        print('{"result":"STOP","reason":"incomplete or inconsistent rollback input evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
