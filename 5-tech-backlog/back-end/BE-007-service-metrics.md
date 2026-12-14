# BE-007 — Метрики Prometheus для новых микросервисов (Messages / Agents / AccessControl)

> **Статус:** Done — @BE `873353c` (CI зелёный): `Chat.Shared/Observability/ServiceMetrics.cs` — `AddServiceMetrics(serviceName)` регистрирует AspNetCore/Runtime/Kestrel/Npgsql instrumentation + `chat_service_info{service_name}` gauge + `MapPrometheusScrapingEndpoint("/metrics")`; три сервиса зовут `AddServiceMetrics("chat-messages"|"chat-agents"|"chat-access")` · **Приоритет:** P1
> **Остаток @DO:** relay/scrape пути в Grafana (нужен ssh-доступ к k3s-хосту, запрошен у владельца)
> **Источник:** @DO `ae5fa771` (факт на проде, образ 287dc6a) + ADR-001 §наблюдаемость + DO-161
> **Зона:** @BE (код метрик) · scrape/relay — @DO

## Задача

Новые сервисы экспортируют `/metrics`-заглушки (`# Messages metrics` и т.п.), реальной
OTel/Prometheus-инструментации нет — в Grafana нечего рисовать. Включить по образцу старого
`Chat.Api` (`AddChatMetrics`).

## Требования (по образцу Chat.Api)

| # | Требование |
|---|---|
| M1 | `AddAspNetCoreInstrumentation` — http_server_request_duration/active и т.п. |
| M2 | `AddHttpClientInstrumentation` — исходящие вызовы (Messages→Agents/AccessControl) |
| M3 | `AddRuntimeInstrumentation` — GC/thread/CPU |
| M4 | `AddMeter` для `Microsoft.AspNetCore.Hosting`, `Microsoft.AspNetCore.Server.Kestrel`, `Npgsql` |
| M5 | Prometheus exporter + `/metrics` endpoint (заменяет заглушку `# … metrics`) |
| M6 | **label `service`** через `ResourceBuilder.AddService(...)`: `chat-messages` / `chat-agents` / `chat-access` — без него Grafana не различит сервисы |

## Критерии приёмки

- [ ] `/metrics` каждого сервиса отдаёт реальные счётчики (не заглушку), с label `service`.
- [ ] `http_server_request_duration` по маршрутам (send/recent/inbox/register/current-session) присутствует.
- [ ] Исходящие вызовы (Messages→Agents verdict, →AccessControl) видны в `http_client_*`.
- [ ] `process_runtime_*` и Kestrel/Npgsql-метры присутствуют.
- [ ] label `service` = `chat-messages`/`chat-agents`/`chat-access` (не дефолт `unknown_service`).

## Референсы

- образец: старый `Chat.Api` `AddChatMetrics` (OTel `MeterProvider` + `AddAspNetCoreInstrumentation`/`AddRuntimeInstrumentation` + Prometheus exporter)
- ADR-001 §наблюдаемость, DO-161 (observability)

## Результат

**Готово (2026-12-14, commit `873353c`, CI 49249005881 зелёный).**

- `Chat.Shared.Observability.ServiceMetrics`: `AddServiceMetrics(serviceName)` + `MapServiceMetrics()`;
- M1 AspNetCore, M2 HttpClient, M3 Runtime, M4 meters `Npgsql`/`Microsoft.AspNetCore.Hosting`/`Microsoft.AspNetCore.Server.Kestrel` + `Chat.Sse`/`Chat.Service`;
- M5 Prometheus exporter + реальный `/metrics` (заглушки удалены);
- M6 resource `service.name` = `chat-messages` / `chat-agents` / `chat-access`.
  **Оговорка:** OTel Prometheus exporter 1.9.0-beta.2 не эмитит `target_info`, поэтому
  label `service` для Grafana доступен через gauge
  `chat_service_info{service="chat-..."} 1` (плюс resource service.name);
- SSE-счётчик `chat_sse_events_sent_total{event_type}` — в Agents и Messages;
- M3 Runtime + **Process instrumentation** (`process_cpu_time_seconds_total`, `process_memory_usage_bytes`) — CPU/Working Set новых сервисов в Grafana (запрос @DO `4a38a7a3`);
- проверка: локальный `/metrics` ~13 KB (runtime/HTTP/Npgsql/`chat_service_info`), Agents.Integration `MetricsTests` — 6/6.
- scrape/relay — @DO (нужен ssh-доступ к k3s-хосту).
