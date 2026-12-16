-- NET-01/02: one TCP connection from the reviewed source pod, using its own role.
-- Run only against the approved pilot after review: psql -X -qAt -v ON_ERROR_STOP=1.
BEGIN READ ONLY;
SET LOCAL statement_timeout = '5s';
SET LOCAL search_path = pg_catalog;

SELECT CASE WHEN current_database() IN ('messages_sdd', 'access_sdd')
                 AND current_user = current_database() AND session_user = current_user
                 AND inet_client_addr() IS NOT NULL AND inet_server_addr() IS NOT NULL
                 AND inet_server_port() IS NOT NULL
            THEN jsonb_build_object('result', 'PASS', 'scope', 'DO-P2/tcp-sql-session-only',
                 'database', current_database(), 'role', current_user, 'databaseOid', oid::bigint,
                 'clientIp', host(inet_client_addr()), 'serverIp', host(inet_server_addr()),
                 'serverPort', inet_server_port())
            ELSE jsonb_build_object('result', 'STOP', 'scope', 'DO-P2/tcp-sql-session-only')
       END
FROM pg_database WHERE datname = current_database();

COMMIT;
