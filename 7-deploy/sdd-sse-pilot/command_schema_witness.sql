-- DO-P2 review draft: run only on the approved isolated pilot, after .NET schema setup.
-- Supply system_id and database_oid from the same initial database-roles receipt.
-- psql -X -qAt -v ON_ERROR_STOP=1; do not treat exit 0 as PASS.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '5s';
SET LOCAL search_path = pg_catalog;

WITH confirmed AS (
    SELECT c.system_identifier::text AS system_id, db.oid::bigint AS database_oid, i.indexrelid::bigint AS index_oid
    FROM pg_catalog.pg_control_system() c
    JOIN pg_catalog.pg_database db ON db.datname = current_database()
    CROSS JOIN pg_catalog.pg_index i
    JOIN pg_catalog.pg_class tbl ON tbl.oid = i.indrelid
    JOIN pg_catalog.pg_namespace n ON n.oid = tbl.relnamespace
    JOIN pg_catalog.pg_class idx ON idx.oid = i.indexrelid
    JOIN pg_catalog.pg_am am ON am.oid = idx.relam
    JOIN pg_catalog.pg_attribute col ON col.attrelid = tbl.oid AND col.attnum = i.indkey[0]
    WHERE current_database() = 'messages_sdd' AND session_user = 'sdd_admin' AND current_user = 'sdd_admin'
      AND c.system_identifier = :'system_id'::numeric AND db.oid = :'database_oid'::oid
      AND n.nspname = 'Commands' AND tbl.relname = 'DomainEvents' AND tbl.relkind = 'r'
      AND pg_catalog.pg_get_userbyid(tbl.relowner) = 'messages_sdd'
      AND idx.relname = 'IX_DomainEvents_CorrelationToken' AND idx.relnamespace = n.oid AND idx.relkind = 'i'
      AND am.amname = 'btree' AND i.indisunique AND i.indimmediate
      AND i.indisvalid AND i.indisready AND i.indislive
      AND i.indnkeyatts = 1 AND i.indnatts = 1 AND i.indpred IS NULL AND i.indexprs IS NULL
      AND col.attname = 'CorrelationToken' AND col.atttypid = 'pg_catalog.uuid'::regtype
      AND col.attnotnull AND NOT col.attisdropped
)
 SELECT coalesce((SELECT jsonb_build_object('result', 'PASS', 'scope', 'DO-P2/command-index-only',
                                  'database', current_database(), 'systemId', system_id,
                                  'databaseOid', database_oid, 'indexOid', index_oid)
                   FROM confirmed),
                '{"result":"STOP","reason":"pilot command index or database identity not verified"}'::jsonb);

COMMIT;
