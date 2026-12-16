-- DO-P2 review draft. Run only on the approved isolated pilot, as sdd_admin
-- connected to postgres on the pinned pod. psql -X -qAt -v ON_ERROR_STOP=1.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '5s';
SET LOCAL search_path = pg_catalog;

WITH expected(role_name, own_database, other_database) AS (
    VALUES ('messages_sdd', 'messages_sdd', 'access_sdd'),
           ('access_sdd', 'access_sdd', 'messages_sdd')
), roles AS MATERIALIZED (
    SELECT r.oid, own.oid AS own_oid, other.oid AS other_oid
    FROM expected e
    JOIN pg_roles r ON r.rolname = e.role_name
    JOIN pg_database own ON own.datname = e.own_database AND own.datdba = r.oid
    JOIN pg_database other ON other.datname = e.other_database
    WHERE r.rolcanlogin AND NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls)
      AND own.datallowconn AND NOT own.datistemplate
      -- No membership of any other role, including SET ROLE-only grants.
      AND NOT EXISTS (SELECT 1 FROM pg_auth_members m WHERE m.member = r.oid)
      AND NOT EXISTS (
          SELECT 1 FROM aclexplode(coalesce(own.datacl, acldefault('d', own.datdba))) acl
          WHERE acl.grantee = 0 AND acl.privilege_type = 'CONNECT'
      )
), facts AS (
    SELECT current_setting('server_version_num')::integer AS version_num,
           current_setting('password_encryption') AS password_encryption,
           c.system_identifier AS system_id,
           (SELECT oid::bigint FROM pg_database WHERE datname = 'messages_sdd') AS messages_db_oid,
           (SELECT oid::bigint FROM pg_database WHERE datname = 'access_sdd') AS access_db_oid,
           current_database() = 'postgres' AND session_user = 'sdd_admin' AND current_user = 'sdd_admin'
           AND c.system_identifier = :'system_id'::numeric AS target_ok,
           (SELECT count(*) = 2 AND coalesce(bool_and(
               has_database_privilege(oid, own_oid, 'CONNECT')
               AND NOT has_database_privilege(oid, other_oid, 'CONNECT')), false) FROM roles) AS roles_ok
    FROM pg_control_system() c
)
SELECT CASE WHEN target_ok AND password_encryption = 'scram-sha-256' AND roles_ok
            THEN jsonb_build_object('result', 'PASS', 'scope', 'DO-P2/database-roles-only',
                                    'systemId', system_id::text, 'serverVersionNum', version_num,
                                    'messagesDatabaseOid', messages_db_oid, 'accessDatabaseOid', access_db_oid)
            ELSE jsonb_build_object('result', 'STOP', 'scope', 'DO-P2/database-roles-only')
       END
FROM facts;

COMMIT;
