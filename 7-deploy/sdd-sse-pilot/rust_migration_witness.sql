-- DO-P2 review draft: run only after the pinned Rust rollout on the isolated pilot.
-- The checksum below is SHA-384 of the CRLF migration bytes found in the pinned ELF;
-- the LF source blob describes the same SQL but does not have the same checksum.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '5s';

SELECT EXISTS (
    SELECT 1 FROM pg_catalog.pg_control_system() s
    JOIN pg_catalog.pg_namespace n ON n.nspname = 'public'
    JOIN pg_catalog.pg_class t ON t.relnamespace = n.oid AND t.relname = '_sqlx_migrations'
    WHERE current_database() = 'messages_sdd' AND session_user = 'sdd_admin'
      AND s.system_identifier = :'system_id'::numeric
      AND t.relkind = 'r' AND pg_catalog.pg_get_userbyid(t.relowner) = 'messages_sdd'
) AS pilot_sqlx_table \gset

\if :pilot_sqlx_table
WITH expected AS (
    SELECT pg_catalog.decode('1150fbfc18e858da26d1bf43fa6682865a29a89fa67b336eecdfa70bdc551b5ead798984566b7b62598a4d57c379125e', 'hex') AS checksum
), confirmed AS (
    SELECT e.checksum FROM expected e CROSS JOIN public._sqlx_migrations m
    WHERE m.version = 1 AND m.success IS TRUE AND m.checksum = e.checksum
      AND (SELECT count(*) FROM public._sqlx_migrations) = 1
)
SELECT coalesce((SELECT jsonb_build_object('result', 'PASS', 'scope', 'DO-P2/rust-read-store-history-only',
                                 'database', current_database(), 'systemId', :'system_id',
                                 'version', 1, 'checksumSha384', pg_catalog.encode(checksum, 'hex'))
                   FROM confirmed),
                '{"result":"STOP","reason":"unexpected Rust read-store migration history"}'::jsonb);
\else
SELECT '{"result":"STOP","reason":"pilot database or expected SQLx table not verified"}'::jsonb;
\endif

COMMIT;
