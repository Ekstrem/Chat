# Runbook — инфраструктура декомпозиции Chat на 3 сервиса (DEC-2026-12-13)

> **Зона:** @DO. **Норма:** [04-architecture/decisions/2026-12-13-bc-microservices-canon.md](../../04-architecture/decisions/2026-12-13-bc-microservices-canon.md),
> исполнение: [2026-12-13-service-decomposition.md](../../04-architecture/decisions/2026-12-13-service-decomposition.md).
> **Статус:** подготовка (Фаза 1 — Agents; порядок Agents → AccessControl → Messages).

## 1. Порты (loopback, dev и prod)

| Сервис | Порт | Занятость проверена |
|---|---|---|
| Messages | 8090 | занят сейчас (chat), остаётся |
| Agents | 8091 | свободен на dev+prod (13.12) |
| AccessControl | 8092 | свободен на dev+prod (13.12) |

Заняты на проде: 8080 (XDiary), 8081 (Caddy), 8090 (chat), 8096-8099 (XDiary).

## 2. Внешние маршруты (Caddy, прод `http://:8081`, tailnet `:8443/chat`)

Префикс `/chat` СОХРАНЯЕТСЯ (обратная совместимость плагина/ролей/фронта):

```caddy
# порядок обязателен: подпути раньше catch-all
handle_path /chat/agents/*  { reverse_proxy 127.0.0.1:8091 }
handle_path /chat/access/*  { reverse_proxy 127.0.0.1:8092 }
handle_path /chat/*         { reverse_proxy 127.0.0.1:8090 }  # + legacy /hc, /metrics
```

## 3. Базы данных — РЕШЕНИЕ @AR (daf1d408/9c42faa9): database per service

- `chat_messages`, `chat_agents`, `chat_access` — отдельные БД, в каждой своя схема `ReadModel`.
- Отдельная строка подключения у каждого сервиса (env), отдельные права/роль.
- Отдельный дамп и отдельный бэкап-джоб на каждую БД; независимый cutover (Фаза 6).
- Миграции — по каждой БД свои (Фаза 3), интеграционные тесты на реальном PostgreSQL.

## 4. Деплой (по фазам)

1. Отдельный контейнер на сервис (`chat-messages` / `chat-agents` / `chat-access`).
2. `7-deploy/images.lock`: отдельная строка на каждый сервис (тег `budget-cqrs-<sha>`).
3. `deploy-chat.sh` расширить: параметр сервиса, свой health `/hc`, свой образ, свой откат.
4. Smoke: dev → полный smoke rc=0 → prod (гейт AGENTS.md), плюс smoke-профиль на каждый сервис.
5. Метрики Prometheus: метка `service=chat` (Messages — стабильна), `chat-agents`, `chat-access`;
   каждый сервис — свой `/metrics` и `/hc`. Панели Grafana дополняет @DO.

## 5. Чек-лист Фазы 1 (Agents)

- [ ] БД `chat_agents` + роль + строка подключения (dev → prod)
- [ ] Контейнер `chat-agents` (порт 8091) + Dockerfile/CI-джоб
- [ ] `images.lock` строка `chat-agents`
- [ ] Caddy: `handle_path /chat/agents/*` (после смены — `caddy validate` + reload)
- [ ] Туннель/плагин baseUrl не меняют (проверить /chat/agents/... сквозь Caddy)
- [ ] Smoke: register/deregister/current-session через новый маршрут; dev → prod
- [ ] Откат: старый контейнер `chat` жив, Caddy возвращается одной правкой
