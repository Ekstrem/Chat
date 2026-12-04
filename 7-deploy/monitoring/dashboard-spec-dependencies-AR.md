# Grafana Dashboard Spec — Dependencies & Interruptions (ADR-037, дополнение)

> **Статус:** спецификация для @BE + @DO (метрики зависимостей: HTTP-клиенты, БД, шина, GC/тротлинг).
> **Источник:** запрос владельца 03.12 10:19.
> **Зона:** `04-architecture/monitoring/` (@AR — правила и PromQL); реализация: @BE (код) + @DO (Grafana).

> **Фактическая реализация Chat (2026-12-04):** `System.Net.Http` подписан явно; фактические
> `http_client_request_duration_seconds_*` и `http_client_active_requests` проверены scrape-тестом.
> EventBus экспортирует `eventbus_published_total`, `eventbus_consumed_total`,
> `eventbus_consumer_lag`, `eventbus_handler_duration_seconds`, `eventbus_dead_letter_total`
> из существующих BusAdapter/EventHandler портов. Outbox в текущем профиле отдельно отсутствует,
> `outbox_pending_count` не эмулируется. Polly/circuit breaker в Chat не используются — resilience
> панели N/A, а не ожидание @BE. `container_cpu_cfs_*` остаётся cAdvisor-метрикой @DO.
> Npgsql фактические имена — `db_client_*`, не предложенные ниже `npgsql_*`.

---

## 1. Проблема

Текущий дашборд (microservice-overview) показывает **HTTP-серверные** метрики (входящие запросы). Но прерывания и тротлинг приходят **изнутри** — от зависимостей:

| Источник прерывания | Что происходит | Как сейчас видно |
|---|---|---|
| HttpClient (межсервисный вызов) | Timeout, 502/504 от соседа, connection refused | **не видно** — только результат: 500 на нашем API |
| PostgreSQL (Npgsql) | Connection pool exhausted, slow query, deadlock | **не видно** — exception в логах |
| EventBus (InMemory/DTF) | Событие не дошло, подписчик завис, outbox растёт | **не видно** |
| Circuit Breaker / Retry | Постоянные ретраи = деградация без явного 5xx | **не видно** |
| GC / Thread starvation | Gen2 collection блокирует обработку, ThreadPool queue растёт | Частично (GC в дашборде) |
| CPU throttling (K8s limits) | CFS throttling = приложение «замедляется» без ошибок | **не видно** |

---

## 2. Метрики по источникам

### 2.1. HttpClient — межсервисные вызовы (зона @BE)

> .NET: `System.Net.Http` meter → OTel → Prometheus

| Метрика | Тип | Имя (OTel) | Что показывает |
|---|---|---|---|
| **Request duration** | histogram | `http_client_request_duration_seconds_*` | Сколько времени занимает каждый исходящий вызов |
| **Requests count** | counter | `http_client_request_duration_seconds_count` | Количество исходящих вызовов (по `server_address` + `http_route`) |
| **Active requests** | gauge | `http_client_active_requests` | Сколько исходящих вызовов «в полёте» прямо сейчас |
| **Failures** | counter | `http_client_request_duration_seconds_count{http_response_status_code=~"5..|timeout"}` | Неудачные вызовы |

**Ключевые лейблы:** `server_address` (кто вызываем), `http_route` (какой endpoint), `http_method`, `http_response_status_code`.

**PromQL для дашборда:**

```promql
# 2.1.1: Зависимость-выбор (dropdown) — исходящие вызовы RPS по сервисам
rate(http_client_request_duration_seconds_count{service=~"$service"}[5m])

# 2.1.2: P95 latency исходящих вызовов по адресу
histogram_quantile(0.95, rate(http_client_request_duration_seconds_bucket{service=~"$service", server_address=~"$dependency"}[5m]))

# 2.1.3: Доля ошибок исходящих вызовов (5xx/timeout) по адресу
100 * sum by (server_address) (
  rate(http_client_request_duration_seconds_count{service=~"$service", http_response_status_code=~"5.."}[5m])
) / sum by (server_address) (
  rate(http_client_request_duration_seconds_count{service=~"$service"}[5m])
)

# 2.1.4: Активные исходящие вызовы (in-flight)
http_client_active_requests{service=~"$service"}

# 2.1.5: Timeout rate (если instrumented)
rate(http_client_request_duration_seconds_count{service=~"$service", error_type="timeout"}[5m])
```

**Действия @BE:**
1. Добавить `MeterName = "System.Net.Http"` в OTel-регистрацию (если ещё не включён);
2. Добавить `HttpClient enrichment`: `server_address` лейбл должен указывать на целевой сервис (не IP) — через `tag` на `HttpClient`;
3. Убедиться, что `AddHttpClient(...)` в DI настраивает метрики (стандартно в .NET 8 при включении OTel).

---

### 2.2. PostgreSQL / Npgsql — БД (зона @BE)

> Npgsql 8+ экспортирует собственные метрики через `Npgsql.Metrics` (или через EF Core Diagnostics)

| Метрика | Тип | Имя | Что показывает |
|---|---|---|---|
| **Connection pool size** | gauge | `npgsql_connection_pool_size` | Занятые/максимальные соединения |
| **Connection wait time** | histogram | `npgsql_connection_wait_time_seconds` | Сколько ждём свободное соединение |
| **Command duration** | histogram | `npgsql_command_duration_seconds` | Сколько выполняется каждый SQL-запрос |
| **Commands per second** | counter | `npgsql_commands_total` | Количество SQL-команд (по типу: SELECT/INSERT/UPDATE/DELETE) |
| **Failed commands** | counter | `npgsql_commands_total{result="error"}` | Ошибки SQL (timeout, deadlock, constraint) |
| **Transactions** | counter | `npgsql_transactions_total` | Количество транзакций (committed/rolled_back) |

**Ключевые лейблы:** `connection_string` (host/database), `command_type` (SELECT/INSERT/...), `result` (success/error/timeout).

**PromQL:**

```promql
# 2.2.1: Пул соединений — занято vs максимум
npgsql_connection_pool_size{service=~"$service", state="busy"}
npgsql_connection_pool_size{service=~"$service", state="idle"}

# 2.2.2: Ждём соединение (должно быть ~0)
histogram_quantile(0.95, rate(npgsql_connection_wait_time_seconds_bucket{service=~"$service"}[5m]))

# 2.2.3: P95 SQL query time
histogram_quantile(0.95, rate(npgsql_command_duration_seconds_bucket{service=~"$service"}[5m]))

# 2.2.4: Медленные запросы (> 500ms)
sum(rate(npgsql_command_duration_seconds_bucket{service=~"$service", le="0.5"}[5m]))

# 2.2.5: Ошибки БД по типу
sum by (result) (rate(npgsql_commands_total{service=~"$service", result!="success"}[5m]))

# 2.2.6: Transaction rollback rate (должно быть ~0)
rate(npgsql_transactions_total{service=~"$service", result="rolled_back"}[5m])
```

**Действия @BE:**
1. Добавить `Npgsql.Metrics` пакет (или `Npgsql.OpenTelemetry` для OTel-integration);
2. Включить в `Program.cs`: `builder.Services.AddNpgsqlDataSource(connectionString, ds => ds.EnableMetrics())`;
3. Для EF Core: `options.UseNpgsql(...)` — метрики включаются автоматически при OTel;
4. Если DTF обёртки над Npgsql не пропускают метрики — задача в `0-df-issue/`.

---

### 2.3. EventBus / Outbox (зона @BE, канон DTF)

> Метрики DTF-шины: публикация, доставка, лаг, dead-letter

| Метрика | Тип | Имя (предложение) | Что показывает |
|---|---|---|---|
| **Published events** | counter | `eventbus_published_total` | Количество опубликованных событий (по типу) |
| **Consumed events** | counter | `eventbus_consumed_total` | Количество обработанных событий (по подписчику) |
| **Consumer lag** | gauge | `eventbus_consumer_lag` | Насколько подписчик отстал от publisher |
| **Dead-letter count** | counter | `eventbus_dead_letter_total` | События, ушедшие в dead-letter (poison) |
| **Handler duration** | histogram | `eventbus_handler_duration_seconds` | Сколько времени обрабатывается событие |
| **Retry count** | counter | `eventbus_retry_total` | Количество ретраев (по типу события) |
| **Outbox size** | gauge | `outbox_pending_count` | Размер неотправленного outbox (если outbox включён) |

**Ключевые лейблы:** `event_type`, `consumer` (BC-получатель), `topic`/`queue`.

**PromQL:**

```promql
# 2.3.1: Published vs Consumed (расхождение = лаг)
sum by (event_type) (rate(eventbus_published_total{service=~"$service"}[5m]))
sum by (consumer) (rate(eventbus_consumed_total{service=~"$service"}[5m]))

# 2.3.2: Consumer lag (должно быть ~0)
eventbus_consumer_lag{service=~"$service", consumer=~"$consumer"}

# 2.3.3: Dead-letter rate (должно быть 0)
rate(eventbus_dead_letter_total{service=~"$service"}[5m])

# 2.3.4: P95 handler duration
histogram_quantile(0.95, rate(eventbus_handler_duration_seconds_bucket{service=~"$service"}[5m]))

# 2.3.5: Retry rate (постоянные ретраи = деградация)
sum by (event_type) (rate(eventbus_retry_total{service=~"$service"}[5m]))

# 2.3.6: Outbox pending (должно быть ~0, рост = доставка сломана)
outbox_pending_count{service=~"$service"}
```

**Действия @BE:**
1. Добавить `Meter` в DTF-шины (если `DigiTFactory.Libraries` не экспортирует — создать `0-df-issue/` gap);
2. Кастомные counters/histograms в `EventBus` адаптере (InMemory + Outbox);
3. Лейблы без PII — `event_type`, `consumer` (имя BC), не содержимое.

---

### 2.4. Circuit Breaker / Retry / Resilience (зона @BE)

> Polly / resilience pipelines: состояние и счётчики

| Метрика | Тип | Имя (предложение) | Что показывает |
|---|---|---|---|
| **Circuit state** | gauge | `circuit_breaker_state` | 0=Closed, 1=HalfOpen, 2=Open — по зависимости |
| **Circuit transitions** | counter | `circuit_breaker_state_transitions_total` | Количество переключений (Open→HalfOpen→Closed) |
| **Retry attempts** | histogram | `resilience_retry_attempts` | Сколько ретраев до успеха/отказа |
| **Fallback hits** | counter | `resilience_fallback_total` | Сколько раз использован fallback |
| **Timeout hits** | counter | `resilience_timeout_total` | Сколько вызовов упёрлись в timeout |

**Ключевые лейблы:** `dependency` (целевой сервис/БД), `operation`, `result` (success/failure/timeout).

**PromQL:**

```promql
# 2.4.1: Circuit breaker state по зависимостям (0=OK, 2=TRIP)
circuit_breaker_state{service=~"$service", dependency=~"$dependency"}

# 2.4.2: Retry distribution (сколько ретраев нужно)
histogram_quantile(0.95, rate(resilience_retry_attempts_bucket{service=~"$service"}[5m]))

# 2.4.3: Fallback rate (растёт = деградация)
rate(resilience_fallback_total{service=~"$service"}[5m])

# 2.4.4: Timeout rate
rate(resilience_timeout_total{service=~"$service"}[5m])
```

**Действия @BE:**
1. Если используется Polly v8: `resilience metrics` встроены (`AddResilienceHandler(...).EnableMetrics()`);
2. Если кастомные: `Meter.CreateCounter<int>("resilience_timeout_total")` в pipeline.

---

### 2.5. CPU / Throttling / Thread Starvation (зона @DO + @BE)

| Метрика | Тип | Источник | Что показывает |
|---|---|---|---|
| **CPU throttled** | counter | `container_cpu_cfs_throttled_periods_total` (cAdvisor) | K8s CPU limit: сколько периодов throttled |
| **CPU throttled %** | gauge | `container_cpu_cfs_throttled_ratio` | % времени, когда приложение throttled |
| **ThreadPool queue** | gauge | `dotnet_threadpool_queue_length` | Потоки ждут — starvation |
| **ThreadPool threads** | gauge | `dotnet_threadpool_thread_count` | Количество потоков (растёт = leak) |
| **Lock contention** | counter | `dotnet_monitor_lock_contention_count` | Конкуренция за lock — узкое место |
| **Gen2 GC rate** | counter | `dotnet_gc_collection_count{generation="2"}` | Gen2 = stop-the-world pause |

**PromQL:**

```promql
# 2.5.1: CPU throttling (K8s) — доля throttled периодов
rate(container_cpu_cfs_throttled_periods_total{pod=~"$pod", namespace="xdiary-pilot"}[5m])
/ rate(container_cpu_cfs_periods_total{pod=~"$pod", namespace="xdiary-pilot"}[5m])

# 2.5.2: ThreadPool starvation (queue > threads = голод)
dotnet_threadpool_queue_length{service=~"$service"} / dotnet_threadpool_thread_count{service=~"$service"}

# 2.5.3: Lock contention rate (растёт = deadlock risk)
rate(dotnet_monitor_lock_contention_count{service=~"$service"}[5m])

# 2.5.4: Gen2 GC pause impact (Gen2/sec > 0.5 = проблема)
rate(dotnet_gc_collection_count{service=~"$service", generation="2"}[1m])
```

**Действия @DO:**
- `container_cpu_cfs_throttled_*` — уже собирается cAdvisor'ом (в kube-prometheus-stack);
- Добавить панели на дашборд.

---

## 3. Layout — Dashboard «Dependencies»

### Row 1: Dependency Health Overview

| Панель | Тип | Data |
|---|---|---|
| Dependency selector (dropdown) | variable | `label_values(http_client_request_duration_seconds_count, server_address)` |
| Circuit breaker states (table) | table | `circuit_breaker_state{service=~"$service"}` — 0/1/2 по зависимостям |
| Outbound RPS (per dependency) | timeseries | `rate(http_client_request_duration_seconds_count{service=~"$svc", server_address=~"$dep"}[5m])` |
| Outbound error % (per dependency) | timeseries | по формуле 2.1.3 |
| Outbound P95 (per dependency) | timeseries | по формуле 2.1.2 |

### Row 2: Database (Npgsql)

| Панель | Тип | Data |
|---|---|---|
| Pool busy vs idle | timeseries | 2.2.1 |
| Connection wait P95 | stat | 2.2.2 (alarm >10ms) |
| SQL query P95 | timeseries | 2.2.3 |
| Slow queries (>500ms) | stat | 2.2.4 (alarm >0) |
| DB errors by type | timeseries | 2.2.5 |
| Rollback rate | stat | 2.2.6 |

### Row 3: EventBus / Outbox

| Панель | Тип | Data |
|---|---|---|
| Published vs Consumed (стек) | timeseries | 2.3.1 |
| Consumer lag (per subscriber) | timeseries | 2.3.2 (alarm >100) |
| Dead-letter count | stat | 2.3.3 (alarm >0) |
| Handler P95 | timeseries | 2.3.4 |
| Retry rate | timeseries | 2.3.5 |
| Outbox pending | stat | 2.3.6 (alarm >0) |

### Row 4: Resilience

| Панель | Тип | Data |
|---|---|---|
| Retry distribution (histogram) | timeseries | 2.4.2 |
| Fallback rate | timeseries | 2.4.3 |
| Timeout rate | timeseries | 2.4.4 |

### Row 5: Throttling / Starvation

| Панель | Тип | Data |
|---|---|---|
| CPU throttled % | timeseries | 2.5.1 (alarm >10%) |
| ThreadPool queue/thread ratio | timeseries | 2.5.2 (alarm >2) |
| Lock contention | timeseries | 2.5.3 |
| Gen2 GC rate | timeseries | 2.5.4 |

---

## 4. Alert Rules

| Alert | Condition | Duration | Severity |
|---|---|---|---|
| **Outbound Error Spike** | `outbound_error_pct > 5` | 5m | critical |
| **DB Pool Exhausted** | `pool_busy / pool_max > 0.8` | 2m | critical |
| **DB Slow Queries** | `slow_query_count > 10` | 5m | warning |
| **Consumer Lag High** | `consumer_lag > 1000` | 5m | warning |
| **Dead Letter Growing** | `dead_letter_rate > 0` | 1m | critical |
| **Outbox Stuck** | `outbox_pending > 0` | 5m | critical |
| **Circuit Breaker Open** | `circuit_state == 2` | 1m | critical |
| **CPU Throttled** | `throttled_pct > 10` | 5m | warning |
| **ThreadPool Starved** | `queue / threads > 2` | 2m | critical |
| **Gen2 GC Storm** | `gen2_rate > 1` | 5m | warning |

---

## 5. Распределение работ

| Зона | Задача | Ответственный | Сложность |
|---|---|---|---|
| HttpClient метрики | Включить `System.Net.Http` meter в OTel, enrichment `server_address` | @BE | низкая (встроено) |
| Npgsql метрики | `Npgsql.Metrics` / OTel integration, pool+command+transaction | @BE | средняя |
| EventBus метрики | Кастомные counters/histograms в шине + outbox | @BE | средняя (DTF gap?) |
| Resilience метрики | Polly v8 EnableMetrics или кастомные counters | @BE | низкая |
| Дашборд Dependencies | Создать в Grafana по этой спеке (6 строк, ~25 панелей) | @DO | средняя |
| Alert rules | Настроить в Prometheus/Alertmanager | @DO | низкая |
| CPU throttling | Панели уже доступны (cAdvisor) — добавить на дашборд | @DO | низкая |

---

## 6. Заметки

1. **Npgsql метрики:** Npgsql 8+ имеет встроенные метрики (`Npgsql.Metrics` namespace) — включаются одной строкой. Для EF Core — через OTel automatically.
2. **EventBus метрики:** `DigiTFactory.Libraries.EventBus.InMemory` может не экспортировать метрики — это **gap** в DTF, фиксируется в `0-df-issue/`. До решения библиотеки: кастомные метрики в адаптере.
3. **Имена метрик могут отличаться** — после первого деплоя проверьте через `curl /metrics | grep -E 'http_client|npgsql|eventbus|resilience|circuit'`.
4. **Лейблы без PII:** `server_address` = hostname (не IP с портом), `event_type` = имя класса события (не содержимое).
5. **Существующий дашборд** (microservice-overview) покрывает HTTP-серверные метрики; этот — **зеркальный** (HTTP-клиент + БД + шина + resilience + throttling).

---

*Автор: @AR, 2026-12-03. Спецификация для ADR-037 §4 (расширение метрик зависимостей).*

