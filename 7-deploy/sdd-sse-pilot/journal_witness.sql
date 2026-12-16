-- DO-P3/P4 review draft; run only on the approved isolated pilot database.
-- psql -X -qAt -v ON_ERROR_STOP=1; provide the documented psql variables.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '5s';
SET LOCAL TIME ZONE 'UTC';
SET LOCAL search_path = pg_catalog;

WITH requested AS MATERIALIZED (
    SELECT :'run_id'::uuid AS run_id, :'system_id'::numeric AS expected_system,
           :'product' AS product, :'recipient' AS recipient,
           :'message_a'::uuid AS message_a, :'message_b'::uuid AS message_b,
           :'event_a'::uuid AS event_a
), allowed AS MATERIALIZED (
    SELECT q.*, c.system_identifier::text AS system_id, db.oid::bigint AS database_oid,
           col.attrelid::bigint AS journal_oid, seq.seqrelid::bigint AS sequence_oid
    FROM requested q CROSS JOIN pg_catalog.pg_control_system() c
    JOIN pg_catalog.pg_sequence seq
      ON seq.seqrelid = pg_catalog.pg_get_serial_sequence('"ReadModel"."integration_events"', 'Sequence')::regclass
    JOIN pg_catalog.pg_attribute col
      ON col.attrelid = '"ReadModel"."integration_events"'::regclass AND col.attname = 'Sequence'
    JOIN pg_catalog.pg_database db ON db.datname = current_database()
    WHERE current_database() = 'messages_sdd'
      AND session_user = 'sdd_admin'
      AND c.system_identifier = q.expected_system
      AND q.message_a <> q.message_b
      AND col.attidentity = 'd' AND NOT col.attisdropped
      AND seq.seqcache = 1 AND seq.seqincrement = 1 AND NOT seq.seqcycle
), matches AS MATERIALIZED (
    -- Find the scope by either spelling before rejecting contradictions. A
    -- COALESCE filter here could conceal a second, conflicting scoped row.
    SELECT trace.slot,
           jsonb_build_object('slot', trace.slot, 'messageId', trace.msg,
                              'eventId', e."Id", 'sequence', e."Sequence",
                              'payloadSha256', pg_catalog.encode(pg_catalog.sha256(
                                  pg_catalog.convert_to(e."Payload"::text, 'UTF8')), 'hex')) AS witness,
           coalesce(e."Payload"->>'eventId', e."Payload"->>'EventId') IS DISTINCT FROM e."Id"::text
           OR EXISTS (
               SELECT 1 FROM (VALUES
                   ('messageId', 'MessageId'), ('eventId', 'EventId'), ('product', 'Product'),
                   ('to', 'To'), ('eventType', 'EventType')) AS keys(lower_key, upper_key)
               WHERE e."Payload" ? keys.lower_key AND e."Payload" ? keys.upper_key
                 AND (e."Payload"->keys.lower_key) IS DISTINCT FROM (e."Payload"->keys.upper_key)
           ) AS ambiguous
    FROM allowed q
    CROSS JOIN LATERAL (VALUES ('A', q.message_a), ('B', q.message_b)) AS trace(slot, msg)
    JOIN "ReadModel"."integration_events" e
      ON trace.msg::text IN (e."Payload"->>'messageId', e."Payload"->>'MessageId')
     AND q.product IN (e."Payload"->>'product', e."Payload"->>'Product')
     AND q.recipient IN (e."Payload"->>'to', e."Payload"->>'To')
     AND 'chat.message-addressed.v1' IN (e."Payload"->>'eventType', e."Payload"->>'EventType')
)
SELECT jsonb_build_object(
    'runId', q.run_id, 'systemId', q.system_id, 'database', current_database(),
    'databaseOid', q.database_oid, 'journalOid', q.journal_oid, 'sequenceOid', q.sequence_oid,
    'product', q.product, 'recipient', q.recipient, 'eventA', q.event_a,
    'messageA', q.message_a, 'messageB', q.message_b,
    'utc', statement_timestamp(),
    'events', coalesce((SELECT jsonb_agg(witness ORDER BY slot) FROM matches), '[]'::jsonb))
 FROM allowed q
 WHERE NOT EXISTS (SELECT 1 FROM matches WHERE ambiguous);

COMMIT;
