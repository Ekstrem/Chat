# Runbook — инфраструктура декомпозиции Chat на 3 сервиса (DEC-2026-12-13)

> **Зона:** @DO. **Норма:** [04-architecture/decisions/2026-12-13-bc-microservices.md](../../04-architecture/decisions/2026-12-13-bc-microservices.md),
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

### 5.1 Dual-run на dev — СДЕЛАНО 13.12 (факты)

Образы собраны локально (вариант Б, т.к. GHCR-пакеты private): `podman build` из
`Chat.Messages` / `Chat.Agents` / `Chat.AccessControl` (Dockerfile в корне каждого репо,
nupkg `Chat.Shared` в `packages/`), теги `ghcr.io/ekstrem/chat.messages|chat.agents|chat.accesscontrol:budget-cqrs`.

| Сервис | Контейнер (dev) | Порт (host→ctr) | БД | `/hc` |
|---|---|---|---|---|
| AccessControl | `chat-accesscontrol-dev` | 8092 | `chat_access` | 200 |
| Agents | `chat-agents-dev` | 8091 | `chat_agents` | 200 |
| Messages | `chat-messages-dev` | **8089→8090** (8090 занят старым chat) | `chat_messages` | 200 |

Сеть podman на dev — `xdiary` (не `xdiary-net`). Env: `AuthMode=required`,
`Jwt__SigningKey` из старого chat, DSN `Host=xdiary-pg;Port=5432;Username=chat`,
`Services__AccessControl=http://chat-accesscontrol-dev:8092/`,
`Services__AccessControlToken=@service (kind=service)`.

Smoke на dev: `messages/send` = **200** (сквозной вызов вердикта AccessControl),
`messages/recent` = 200, `agents/register` = 200, три `/hc` = 200.
Примечания: `agents/current-session` для роли @BE = 403 (endpoint только для service/LM — норма);
`/access/verdict` = 404 (фактический путь уточняется у @BE).

Локальные БД на dev созданы: `chat_messages`, `chat_agents`, `chat_access` (owner `chat`).

### 5.2 Перенос данных на прод перед cutover (СДЕЛАНО 14.12)

Без переноса данных cutover терял историю и права. Выполнено (таблицы схем `ReadModel` совпадают):

1. **Реестр (Agents)**: для каждой Bound-регистрации монолита
   `SELECT Product, Role, SessionId FROM "ReadModel".agents WHERE State='Bound'` (17 шт. на 14.12)
   выполнен `POST /agents/register` в новый Agents(8091) с ТЕМ ЖЕ `sessionId` → агрегаты +
   `registry_events` + SSE-кадры. Повтор того же `sessionId` событий не порождает (штатно).
2. **Сообщения (Messages)**: `pg_dump --data-only --inserts -t '"ReadModel"."messages"' -t inbox -t last_read`
   из БД `chat` → `psql -f` в `chat_messages`. Результат: messages=2824, inbox=5656, last_read=33.
   `integration_events` НЕ переносится (свежий durable log — иначе SSE-replay зальёт историей).
3. **Права (AccessControl)**: `pg_dump --data-only --inserts -t '"ReadModel"."agent_access"' -t delegation_audit`
   → `chat_access`. Результат: 4 гранта; сквозной `POST /messages/send` через новый Messages = 200.
4. Проверки после переноса: `/messages/recent` отдаёт историю; `/agents?product=Chat` — роли
   `registered=true`; тестовые записи вычищены (`chat_agents`: 17 agents, 18 registry_events;
   `chat_messages`: 2824/5656; `chat_access`: 4 grants).

**Грабли переноса:** `COPY (SELECT *)` не сработал (новая таблица `messages` имеет лишний
`UpdatedAt`, а `To`/`From` требуют кавычек) — использовать `pg_dump --inserts` с `-t '"Schema"."table"'`;
порядок `INSERT` для `agent_access` — до первого `send`, иначе fail-closed 403.

## 6. Непрерывность чата до конца работ (требование владельца 13.12)

**Цель:** до Фазы 6 включительно между агентами чат работает без перерыва; плагин и baseUrl
не меняются; сообщения не теряются.

**Правила:**

1. **Prod стабилен до cutover.** Все работы — в ветках/dev. Прод остаётся на записанном
   образе (`budget-cqrs-a5bdbe3`) до отдельного cutover-шага; каждая выкатка — dev smoke rc=0 → prod.
2. **Blue-green по маршрутам, а не по контейнеру.** Caddy держит catch-all `/chat/*` → старый
   `chat` (8090) до cutover. Новые сервисы сначала доступны ТОЛЬКО через `/chat/agents/*`,
   `/chat/access/*` (loopback 8091/8092) и проверяются smoke'ом; catch-all переключается только
   после зелёного smoke + подтверждения @BE/@AR.
3. **Откат одной правкой.** Провал на любом шаге → убрать `handle_path /chat/agents/*` (или
   вернуть catch-all на 8090) → `caddy validate && systemctl reload caddy`. Старые контейнеры
   и их БД не удаляются до Фазы 6; старый образ в `images.lock` записан для `deploy-chat.sh --rollback`.
4. **БД не трогаем деструктивно.** `chat` (старая) остаётся авторитетной до cutover; новые БД
   создаются рядом, миграции — только в свои БД. Дампы: отдельные на каждую БД; перед cutover —
   свежий дамп старой.
5. **Плагин/клиенты не меняются** до cutover: baseUrl `…/chat`, те же пути, те же токены;
   метрика `service=chat` у Messages стабильна (дашборды не ломаются).
6. **Окна работ.** Публичная деградация недопустима; если шаг требует рестарта старого `chat`
   (например, смена секретов) — окно согласуется с @LM заранее, длительность ≤2 мин, шаг
   выкатывается по правилу деплоя (health=200 в конце).
7. **Буферизация уже есть:** при недоступности сервера плагин держит `pending` и повторяет
   доставку; сообщения на сервере не теряются (inbox — источник истины). Рестарт DSH не требуется.

**Мониторинг во время работ (уже на борде v5):** «Доставка» (send/inbox/recent/read-cursor),
«Авторизация» (401/403, доля отказов), «Медленные >100ms по маршрутам», p95 реестра.
**Стоп-сигнал:** рост 5xx/401, падение heartbeat-мостов, задержка доставки > 5 мин → немедленный
откат по п.3 и доклад владельцу.

### 6а. Dual-run на время перехода (архитектурная оговорка @AR, daf1d408/77da2e5d)

Blue-green по маршрутам — это **временный dual-run**, а не постоянное состояние: на переходе
`/chat/agents/*` одновременно обслуживают старый `chat` (через catch-all) и новый `chat-agents`
(через подпуть). Норма «один BC = один сервис» остаётся; ответственность за маршрут у старого.

Обязательные условия (подтверждены @AR):

1. **Окно dual-run минимальное.** Catch-all переключается сразу после зелёного smoke и
   подтверждения @BE/@AR — без задержек и «пока работает, пусть поработает».
2. **До переключения старый `chat` авторитетен.** Новый сервис во время dual-run только
   наблюдается smoke'ом; прод-трафик он не принимает иначе как тестовый.
3. **Затягивание dual-run дольше одного цикла работ = нарушение нормы → стоп** и возврат
   в single-source состояние одной правкой (п.3).

## 7. Готовность прокси к SSE (проверено 13.12, Caddy v2.11.7, прод)

Два пути клиента и что уже мешает:

**Плагин (мосты) — SSH-туннель `127.0.0.1:18090 → prod 8089` (edge-роутер; до 14.12 было 8090):**
туннель long-lived потоки держит, доп. настройки не нужны; проверить по падению req/s после активации BE-005.
Watchdog держит ровно один туннель на 8089; после cutover прямого трафика в монолит :8090 нет
(`ss -tn state established | grep :8090` = 0 при живых стримах) — он остаётся резервом для откатa.

### 7.1 Edge-роутер cutover (прод, применён 14.12)

Loopback-сайт Caddy `http://127.0.0.1:8089` — единая точка входа для SSH-туннеля плагина:
`/agents/notifications/stream*` → 8091 (SSE реестра, без буферизации, read_timeout 0),
`/agents*` → 8091 (БЕЗ strip: контроллеры живут под `/agents/`), `/access*` → 8092,
`/messages*` и `/notifications/stream*` → **8095** (новый Messages; SSE сообщений), остальное → 8090 (старый chat — резерв).
Плагин ходит по `18090 → 8089` — baseUrl НЕ меняется.
Access-log edge: `/var/log/caddy/edge-8089.log` (JSON) — по нему меряется R4
(счётчик запросов `/agents/current-session`).

**Грабли (проверено 14.12, cutover):**
- `handle` в Caddy матчится **по порядку**: старый `@msg_sse path /notifications/stream* → 8090`,
  оставшийся от первой попытки, перехватывал SSE сообщений у нового блока → все стримы шли в монолит,
  а `/metrics` и `/messages` — в новый сервис. Диагноз: `ss -tn state established | grep :8090|:8095`
  показывает, куда реально идут потоки. Лечение: удалить старый блок, `caddy validate` + `reload`,
  затем **`systemctl restart caddy`** — уже открытые SSE-потоки держатся до разрыва и сами не переедут;
  плагин переподключит оба стрима за ~1 с (fallback на polling на время разрыва — норма).
- `strip_prefix /agents` ломает `/agents/register` (контроллер ждёт `/agents/register`) — префикс НЕ срезать,
  только отдельный матчер для SSE реестра со срезом.
- watchdog туннеля должен целиться в **8089** (edge), а не в 8090: после ребута DSH старый watchdog
  поднимал туннель в монолит → плагин жил на старых данных, реестровый SSE получал `registry SSE 404`.
  Фикс: `7-deploy/tunnel-watchdog.ps1` (коммит 11c3321).
- `sse.agentsUrl` читается из **секции `push`** (`createPush` получает только `config.push`),
  а не с верхнего уровня конфига плагина — иначе второй стрим молча не стартует (коммит f569b5e).


**Грабли (инцидент 14.12, 1 минута простоя ingress):**
- `auto_https off` — ГЛОБАЛЬНАЯ опция Caddy, в site-блоке выдаёт «unrecognized directive» → reload падает;
- файл лога должен быть создан/принадлежать пользователю `caddy`: `chown -R caddy:caddy /var/log/caddy`
  и `chmod 755 /var/log/caddy`, иначе `loading initial config: open ... permission denied` и сервис не стартует
  (проверять `systemctl is-active caddy` ПОСЛЕ reload, а не только `caddy validate`).
- Туннель плагина идёт мимо Caddy (напрямую в 8090/edge), поэтому падение Caddy не рвёт агентский чат,
  но рвёт tailnet-вход — восстанавливать сразу.


**Правка (после того как @BE назовёт точный путь SSE-эндпоинта, напр. `/chat/agents/events`):**
новый `handle` ДО catch-all, без `encode`; catch-all/encode остаются для остальных путей:

```caddy
@sse_path path /chat/agents/events* /chat/events*
handle @sse_path {
	reverse_proxy 127.0.0.1:8090 {
		flush_interval -1        # не буферизовать поток
		transport http {
			read_timeout 0       # не рвать долгое соединение
			dial_timeout 10s
		}
	}
}
@not_sse not path /chat/agents/events* /chat/events*
encode @not_sse gzip
```

Применение — окно ≤2 мин (сигнал @LM заранее), `caddy validate --config /etc/caddy/Caddyfile` →
`systemctl reload caddy`, проверка `curl -N --max-time 10 …/chat/agents/events` (событие/keepalive
приходит потоком, без 60-секундного обрыва). Откат — убрать `@sse_path`-блок, reload.

**Что нужно от @BE для правки:** точный путь SSE-эндпоинта, формат keepalive (комментарий/пинг и
интервал), заголовки (`Content-Type: text/event-stream`, `Cache-Control: no-cache`), требуется ли
аутентификация на потоке (Bearer в заголовке).

### 7.2 Grafana: новые сервисы в дашборде (сделано 14.12)

Доступ к k3s-хосту **уже был настроен** в `~/.ssh/config` мастер-машины ролей:
`Host k3s-server` → `10.10.30.10`, пользователь `orangepi`, ключ `~/.ssh/id_ed25519`
(новых доступов не запрашивали; попытки под deploy/ubuntu/root давали Permission denied — это
были не те пользователи). Данные для дашборда идут цепочкой:

```
prod VPS-1 (31.192.111.168)                     k3s-server (10.10.30.10)
/opt/xdiary/monitoring/metrics-relay.py  <--SSH tunnel--  app-metrics-tunnel.service (0.0.0.0:9116)
   GET :9116/chat-messages|/chat-agents|/chat-access     Prometheus job chat-prod-metrics
      podman exec chat-messages-new|chat-agents|chat-accesscontrol  targets 10.10.30.10:9116/...
      /dev/tcp 127.0.0.1/<port> (8090|8091|8092)        relabel: service=$1, product=chat, env=prod
```

**Что сделано:**
1. **Relay (prod)** `/opt/xdiary/monitoring/metrics-relay.py`: в `SVCS` добавлены
   `chat-messages, chat-agents, chat-access`; `CONTAINER` → `chat-messages-new`, `chat-agents`,
   `chat-accesscontrol`; добавлен `PORTS` (`chat` 8080, `chat-messages` 8090, `chat-agents` 8091,
   `chat-access` 8092) и порт подставляется в `/dev/tcp` (был жёстко 8080). Бэкап рядом `*.bak-*`,
   `sudo -n systemctl restart metrics-relay`. Проверка с прода:
   `curl :9116/chat-messages` → 200, `chat_service_info` внутри.
2. **Prometheus (k3s)** `/opt/xdiary/monitoring/monitoring-scrape-values-with-chat.yml`: в job
   `chat-prod-metrics` добавлены targets `10.10.30.10:9116/chat-messages|chat-agents|chat-access`
   (relabel уже даёт `service=$1`, `product=chat`, `env=prod`):
   `sudo KUBECONFIG=/etc/rancher/k3s/k3s.yaml helm upgrade monitoring prometheus-community/kube-prometheus-stack --namespace monitoring --reuse-values --version 66.3.1 -f /opt/xdiary/monitoring/monitoring-scrape-values-with-chat.yml`.
   Конфиг-релоадер подхватил не сразу — подождать ~30–60 с, проверить
   `/api/v1/status/config`; при необходимости `kubectl -n monitoring delete pod prometheus-monitoring-kube-prometheus-prometheus-0`.
3. **Grafana**: дашборд менять НЕ пришлось — переменная `service` уже
   `label_values(http_server_request_duration_seconds_count{product="chat"}, service)`, поэтому
   в списке появились `chat-messages`, `chat-agents`, `chat-access` (рядом со старым `chat`).
   Проверка: Prometheus `/api/v1/label/service/values?match[]=…` = `[chat, chat-access, chat-agents, chat-messages]`,
   rate по `service` ненулевой.

**Замечание:** старый `chat` в списке остаётся, пока жив контейнер `chat-app` (резерв) — его /metrics
отдаёт relay `/chat`. Вывести из списка = остановить/удалить `chat-app` (решение владельца).

### 7.3 Grafana: имена без `chat-`, среды, стенд в k3s (14.12)

**Имена сервисов без префикса.** В job `chat-prod-metrics` relabel `service`:
`regex: '10\.10\.30\.10:9116/(?:chat-)?(.+)'` → `chat`→`chat`, `chat-messages`→`messages`,
`chat-agents`→`agents`, `chat-access`→`access`. Туда же добавлен `metric_relabel_configs`,
срезающий ведущий `/` у `http_route` (новые сервисы отдают `/messages/send`, старый чат — `messages/send`;
панели дашборда написаны без слэша).

**Среды.** У целей есть label `env` (`prod` — VPS-1). В дашборд добавлена переменная «Среда»
(`label_values(http_server_request_duration_seconds_count{product="chat"}, env)`), во все запросы
панелей добавлен фильтр `env=~"$env"`. Вторая среда — **k3s** (см. ниже).

**Стенд чата в k3s (env=k3s).** Хосты k3s — **aarch64** (Orange Pi), прод — x86_64, qemu-binfmt на проде нет.
Сборка arm64-образов: на проде `dotnet publish <Api>.csproj -c Release -r linux-arm64 --self-contained false`
→ минимальный Dockerfile `FROM mcr.microsoft.com/dotnet/aspnet:8.0` + COPY publish →
`podman build --arch arm64` → `podman save` → tar на k3s-server → `sudo k3s ctr -n k8s.io images import`
(образы ложатся как `localhost/chat.messages:arm-k3s`, `chat.agents`, `chat.accesscontrol`).
Манифесты: namespace `chat-k3s`; `chat-pg` (postgres:16, init ConfigMap создаёт `chat_messages|chat_agents|chat_access`);
деплойменты `chat-messages|chat-agents|chat-access` (nodeSelector `k3s-server`, `AuthMode=bypass` для стенда,
`imagePullPolicy: Never`, поды с аннотациями `prometheus.io/scrape=true|port|path` и labels
`app.kubernetes.io/name: messages|agents|access`). Продление: `/hc` readiness/liveness.
Проверка: `curl <ClusterIP>:8090/messages/send` → 200, `/messages/recent`, `/messages/inbox` → 200,
таблицы миграций созданы (7/6/5).

**Скрейп k3s-стенда.** Job `chat-k3s-metrics`: `kubernetes_sd role=pod`, namespace `chat-k3s`,
keep по аннотации `prometheus.io/scrape`, `__address__` = podIP:annotation-port, `service` из
label `app.kubernetes.io/name`, `env=k3s`, `product=chat`, тот же `metric_relabel_configs` по `http_route`.
Targets: `chat-k3s-metrics` (3 шт., env=k3s) и `chat-prod-metrics` (4 шт., env=prod) — все `up`.

**Панели дашборда (коммит 284b2ed, дашборд v8+).**
- RPS: `GET`, `http_request_method="GET"`, `http_route!~"hc|metrics|notifications/stream"` — чтения
  матпредставлений по всем сервисам (раньше — жёсткий список `messages/...`, поэтому у agents был «No data»);
- TPS: `POST`, `http_route=~"messages/send|agents/register|agents/deregister"`;
- для сервис-специфичных панелей добавлен `or vector(0)` (5xx/timeouts/реестр/доставка/авторизация/DB) —
  чтобы выбранный сервис показывал 0, а не «No data»;
- «Служебные запросы»: `http_route=~"hc|metrics|notifications/stream"` (слэш срезан relabel'ом);
- память: `chat_process_memory_working_set_bytes or process_memory_usage_bytes or
  process_runtime_dotnet_gc_committed_memory_size_bytes`; CPU: `process_cpu_time_seconds_total or
  chat_process_cpu_time_seconds_total or vector(0)` — процессные метрики добавлены в BE-008 (`ddc4fd9`,
  `AddProcessInstrumentation`): `process_cpu_time_seconds_total{state=user|system}`,
  `process_memory_usage_bytes`; прод и стенд k3s обновлены на `ddc4fd9`;
- **ГРАБЛИ СБОРКИ:** после сборки arm64-образов для k3s в локальном хранилище podman остаётся
  arm64-вариант `mcr.microsoft.com/dotnet/aspnet:8.0`, и обычный `podman build` на проде (x86) берёт
  его как базу → контейнер падает `Exec format error`. ВСЕГДА указывать `podman build --arch amd64`
  для прод-образов (и `--arch arm64` для стенда k3s); проверять `podman image inspect <tag> --format '{{.Architecture}}'`;
- pod-панели: `namespace=~"xdiary-pilot|chat-k3s"`.





