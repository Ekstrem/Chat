-- DO-P3/P4 review draft; run only on the approved isolated pilot database.
-- psql -X -qAt -v ON_ERROR_STOP=1; provide the documented psql variables.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '5s';
SET LOCAL TIME ZONE 'UTC';

WITH requested AS MATERIALIZED (
    SELECT :'run_id'::uuid AS run_id, :'system_id'::numeric AS expected_system,
           :'product' AS product, :'recipient' AS recipient,
           :'message_a'::uuid AS message_a, :'message_b'::uuid AS message_b,
           :'event_a'::uuid AS event_a
), allowed AS MATERIALIZED (
    SELECT q.*, c.system_identifier::text AS system_id
    FROM requested q CROSS JOIN pg_catalog.pg_control_system() c
    WHERE current_database() = 'messages_sdd'
      AND session_user = 'sdd_admin'
      AND c.system_identifier = q.expected_system
      AND q.message_a <> q.message_b
), matches AS (
    SELECT trace.slot, jsonb_build_object(
        'slot', trace.slot, 'messageId', trace.msg,
        'eventId', e."Id", 'sequence', e."Sequence") AS witness
    FROM allowed q
    CROSS JOIN LATERAL (VALUES ('A', q.message_a), ('B', q.message_b)) AS trace(slot, msg)
    JOIN "ReadModel"."integration_events" e
      ON coalesce(e."Payload"->>'messageId', e."Payload"->>'MessageId') = trace.msg::text
     AND coalesce(e."Payload"->>'eventId', e."Payload"->>'EventId') = e."Id"::text
     AND coalesce(e."Payload"->>'product', e."Payload"->>'Product') = q.product
     AND coalesce(e."Payload"->>'to', e."Payload"->>'To') = q.recipient
     AND coalesce(e."Payload"->>'eventType', e."Payload"->>'EventType') = 'chat.message-addressed.v1'
)
SELECT jsonb_build_object(
    'runId', q.run_id, 'systemId', q.system_id, 'database', current_database(),
    'product', q.product, 'recipient', q.recipient, 'eventA', q.event_a,
    'messageA', q.message_a, 'messageB', q.message_b,
    'utc', statement_timestamp(),
    'events', coalesce((SELECT jsonb_agg(witness ORDER BY slot) FROM matches), '[]'::jsonb))
FROM allowed q;

COMMIT;
