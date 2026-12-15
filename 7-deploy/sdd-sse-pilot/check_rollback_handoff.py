#!/usr/bin/env python3
"""Join previously captured DO-P3/P4 input witnesses, not SSE observations."""

import argparse
import json
from pathlib import Path

from check_postgres_storage import compare as compare_storage
from check_postgres_storage import require
from compare_journal import compare as compare_journal
from pilot_time import observed_utc


def handoff(journal_rust, journal_dotnet, storage_rust, storage_dotnet, order):
    journal = compare_journal(journal_rust, journal_dotnet)
    storage = compare_storage(storage_rust, storage_dotnet)
    run_id = journal_rust['runId']
    require(run_id == storage['runId'] == order['runId'], 'different pilot run IDs')
    require(storage_rust['messagesDeploymentUid'] == order['messagesDeploymentUid']
            and storage_rust['messagesPodUid'] == order['rustPodUid']
            and storage_dotnet['messagesPodUid'] == order['dotnetPodUid'],
            'phase timeline refers to other Messages instances')

    a_before = observed_utc(journal_rust['utc'])
    a_after = observed_utc(journal_dotnet['utc'])
    s_before = observed_utc(storage['beforeAt'])
    s_after = observed_utc(storage['afterAt'])
    old_absent = observed_utc(order['rustAbsentAt'])
    dotnet_ready = observed_utc(order['dotnetReadyAt'])
    require(max(a_before, s_before) < old_absent < dotnet_ready <= min(a_after, s_after),
            'journal and storage captures do not bracket the recorded rollback')

    return {'result': 'PASS', 'scope': 'DO-P3/P4-inputs-only', 'runId': run_id,
            'eventIdA': journal_rust['eventA'], 'eventIdB': journal['eventIdB'],
            'sequenceB': journal['sequenceB'], 'dbSystemId': journal_rust['systemId'],
            'pvcUid': storage['claimUid'], 'pvUid': storage['volumeUid'],
            'rustPodUid': order['rustPodUid'], 'dotnetPodUid': order['dotnetPodUid'],
            'rustAbsentAt': order['rustAbsentAt'], 'dotnetReadyAt': order['dotnetReadyAt']}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for name in ('journal_rust', 'journal_dotnet', 'storage_rust', 'storage_dotnet', 'timeline'):
        p.add_argument(name, type=Path)
    args = p.parse_args()
    try:
        payload = [json.loads(path.read_text(encoding='utf-8-sig')) for path in (
            args.journal_rust, args.journal_dotnet, args.storage_rust, args.storage_dotnet, args.timeline)]
        result = handoff(*payload)
    except (OSError, KeyError, TypeError, ValueError, AttributeError):
        print('{"result":"STOP","reason":"incomplete or inconsistent rollback input evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
