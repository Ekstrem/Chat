#!/usr/bin/env python3
"""Join previously captured DO-P3/P4 input witnesses, not SSE observations."""

import argparse
import json
from pathlib import Path

from check_postgres_storage import compare as compare_storage
from check_postgres_storage import require
from compare_journal import compare as compare_journal
from pilot_time import observed_utc
from render import IMAGES, NS


def journal_window(order, phase, receipt):
    window = order['journalWindows'][phase]
    require(window['dbReceiptUtc'] == receipt['utc'], 'read window is for another journal receipt')
    start, end = observed_utc(window['startedAt']), observed_utc(window['finishedAt'])
    require(start <= end, 'journal read window is reversed')
    return start, end


def handoff(journal_rust, journal_dotnet, storage_rust, storage_dotnet, order, stopped):
    journal = compare_journal(journal_rust, journal_dotnet)
    storage = compare_storage(storage_rust, storage_dotnet)
    run_id = journal_rust['runId']
    require(run_id == storage['runId'] == order['runId'], 'different pilot run IDs')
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

    # Database timestamps only order the two SQL witnesses within PostgreSQL.
    # Cross-system ordering uses witnessed query intervals on the operator clock.
    _, a_before = journal_window(order, 'rust', journal_rust)
    a_after, _ = journal_window(order, 'dotnet', journal_dotnet)
    s_before = observed_utc(storage['beforeAt'])
    s_after = observed_utc(storage['afterAt'])
    old_absent = observed_utc(order['rustAbsentAt'])
    dotnet_ready = observed_utc(order['dotnetReadyAt'])
    require(max(a_before, s_before) < old_absent < dotnet_ready <= min(a_after, s_after),
            'journal and storage captures do not bracket the recorded rollback')

    return {'result': 'PASS', 'scope': 'DO-P3/P4-inputs-only', 'runId': run_id,
            'eventIdA': journal_rust['eventA'], 'eventIdB': journal['eventIdB'],
            'sequenceB': journal['sequenceB'], 'dbSystemId': journal_rust['systemId'],
            'journalSequenceOid': journal_rust['sequenceOid'],
            'pvcUid': storage['claimUid'], 'pvUid': storage['volumeUid'],
            'postgresInitConfigMapUid': storage['configMapUid'], 'postgresInitScriptSha256': storage['scriptSha256'],
            'rustPodUid': order['rustPodUid'], 'dotnetPodUid': order['dotnetPodUid'],
            'messagesStoppedGeneration': stopped_generation,
            'journalRustQueryFinishedAt': order['journalWindows']['rust']['finishedAt'],
            'journalDotnetQueryStartedAt': order['journalWindows']['dotnet']['startedAt'],
            'rustAbsentAt': order['rustAbsentAt'], 'dotnetReadyAt': order['dotnetReadyAt']}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for name in ('journal_rust', 'journal_dotnet', 'storage_rust', 'storage_dotnet', 'timeline', 'stopped'):
        p.add_argument(name, type=Path)
    args = p.parse_args()
    try:
        payload = [json.loads(path.read_text(encoding='utf-8-sig')) for path in (
            args.journal_rust, args.journal_dotnet, args.storage_rust, args.storage_dotnet, args.timeline, args.stopped)]
        result = handoff(*payload)
    except (OSError, KeyError, TypeError, ValueError, AttributeError):
        print('{"result":"STOP","reason":"incomplete or inconsistent rollback input evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
