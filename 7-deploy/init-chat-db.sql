-- init-chat-db.sql — идемпотентная инициализация БД Chat (BudgetCqrs).
-- Command Store и Read Store живут в ОДНОЙ БД (профиль BudgetCqrs),
-- Read-модели — в схеме ReadModel (создаётся миграциями приложения).
--
-- Запуск (на хосте с доступом к контейнеру xdiary-pg):
--   podman exec -i xdiary-pg psql -U postgres \
--     -v ON_ERROR_STOP=1 -v chat_db_password='<пароль>' < init-chat-db.sql
-- Пароль передаётся переменной psql, в файл не пишется и в историю не попадает.

-- 1) Роль chat (идемпотентно; %L экранирует пароль безопасно)
SELECT format('CREATE ROLE chat LOGIN PASSWORD %L', :'chat_db_password')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'chat') \gexec

-- 2) БД chat, владелец — роль chat (миграции приложения создадут схему ReadModel)
SELECT 'CREATE DATABASE chat OWNER chat'
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = 'chat') \gexec

-- 3) Защита от CPU-шторма: таймауты на уровне БД chat (идемпотентно, действует только на эту БД).
-- Причина: миграции выполняются при старте приложения; при ошибке миграции контейнер
-- уходил в цикл перезапусков, каждый цикл заново лез в БД и жёг CPU → троттлинг хостера.
-- statement_timeout не даёт одному запросу крутиться бесконечно, idle_in_transaction —
-- брошенной транзакции держать блокировки, lock_timeout — бесконечно ждать замок.
ALTER DATABASE chat SET statement_timeout = '30s';
ALTER DATABASE chat SET idle_in_transaction_session_timeout = '60s';
ALTER DATABASE chat SET lock_timeout = '10s';

-- 4) Контроль: роль и БД на месте (строки = 1 и 1)
SELECT 'role', count(*) FROM pg_roles WHERE rolname = 'chat';
SELECT 'db', count(*) FROM pg_database WHERE datname = 'chat';

-- 5) Контроль: таймауты применились (3 строки)
SELECT 'timeouts', count(*) FROM pg_db_role_setting s
JOIN pg_database d ON d.oid = s.setdatabase
WHERE d.datname = 'chat';
