# Ранбук: деплой Chat (BudgetCqrs)

> «Почему» — REQUIREMENTS.md (зачем чат) и README.md §Ключевые решения (BudgetCqrs:
> Command+Query в одном процессе, PostgreSQL, EventBus InMemory).
> Дата ревизии: 2026-11-30. Владелец: @DO.

## Состав

| Файл | Назначение |
|---|---|
| `deploy-chat.sh` | идемпотентная выкатка: init БД → pull (до rm!) → пересоздание → гейты |
| `images.lock` | единственный источник тега образа (норма XDairy DO-066) |
| `init-chat-db.sql` | роль `chat` + БД `chat` в существующем кластере `xdiary-pg` (идемпотентно) |
| `secrets/.env.example` | шаблон секретов; рабочий `secrets/.env` — chmod 600, **не коммитить** |

## Предпосылки

- сеть podman `xdiary` существует; контейнер `xdiary-pg` жив (pg_isready);
- `secrets/.env` создан из примера, `CHAT_DB_PASSWORD` сгенерирован (`openssl rand -hex 24`);
- на dev (VPS-2) podman rootful — скрипт сам определяет режим по живому `xdiary-pg`.

## Процедура

```bash
bash 7-deploy/deploy-chat.sh --dry-run   # план
bash 7-deploy/deploy-chat.sh             # выкатка
```

## Гейты (кто и чем проверит)

| Гейт | Команда | Ожидание |
|---|---|---|
| Локальный | `curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:8090/hc` | 200 |
| Анонимный запрос API | `curl ... http://127.0.0.1:8090/api/v1/messages` | 4xx (API жив, не 5xx/502) |
| БД | `podman exec xdiary-pg psql -U postgres -tc '\l chat'` | БД chat есть, owner=chat |
| CI | джоб `build-and-test` (3 тестовых проекта) | зелёный, завершился сам |

## Откат

```bash
bash 7-deploy/deploy-chat.sh --rollback   # предыдущий образ из deploy-chat.state
```

## Маршрут «как в XDiary» (следующий шаг после выкатки)

1. Имя в MagicDNS tailnet: prod — `chat.vps1.ts.net`, dev — по имени VPS-2
   (аналог `xdiary-vps2.taile0b6ee.ts.net`).
2. `tailscale cert <имя>` + vhost в Caddyfile (`reverse_proxy 127.0.0.1:8090`).
3. Публикация порта только на loopback (уже так: `-p 127.0.0.1:8090:8080`).

## Транспорт ролей → Chat

**Целевой способ — Tailscale (подготовлено 2026-12-01):** роли ходят напрямую
`https://xdiary-vps1.taile0b6ee.ts.net:8443/chat` (tailnet-only, TLS-сертификат
tailscale, проверено: 200). На машине ролей нужен Tailscale-клиент в том же
tailnet, что и VPS. Готовность проверяет `7-deploy/switch-to-tailscale.ps1`;
после зелёного результата @DO переустанавливает бандл chat-loop (baseUrl из
`dsh-plugin-chat/cordis.patch.yml`) — и туннель не нужен.

**Фолбэк (до переключения / если Tailscale недоступен) — SSH-туннель:**

```
ssh -p 8237 -i ~/.ssh/id_ed25519_xdiary -N -L 127.0.0.1:18090:127.0.0.1:8090 deploy@31.192.111.168
```
Watchdog `tunnel-watchdog.ps1` — DEPRECATED (задача ChatLoopTunnel удалена
2026-12-01 по решению владельца); ре-регистрация — в шапке скрипта.

## Наблюдаемость push-моста (DO-161, требование @AR c292c8d5)

**Вопрос «мост жив?» отвечает артефакт, а не молчание лога.** Индикатор:
последняя запись `%USERPROFILE%.dsh\chat-push.log` свежее **2 × pollMs** (default 10 с,
в патче `dsh-plugin-chat/cordis.patch.yml` pollMs: 5000 → порог 10 с). Проверка:

```powershell
# 7-deploy/check-push-bridge.ps1 — rc=0 жив, rc=1 мёртв (>2×pollMs), rc=2 лога нет
powershell -File 7-deploy/check-push-bridge.ps1
```

Первичный триггер: лог не обновлялся > 2×pollMs → мост не стартовал для живых агентов
(класс INCIDENT-2026-12-04: after DSH рестарта agent/created не навесил мосты; лечение —
remove→install бандла `@local/chat-loop`, затем свежий poll). Не «молчание = жив».

## Не делать

- Не публиковать 5432/порты chat наружу — только loopback + Caddy/Tailscale.
- Не менять тег в `podman run` руками — только через `images.lock`.
- Не «чинить на сервере» без коммита (`AGENTS.md` §5.2): всё серверное — в репозитории.
