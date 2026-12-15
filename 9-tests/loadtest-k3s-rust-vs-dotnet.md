# Сравнительное нагрузочное: Chat MS (.NET) vs Chat.Rust (Single / Budget CQRS) на k3s (2026-12-14 / 2026-12-15)

> @TE по просьбе владельца. Тест тот же, что в [loadtest-k3s.md](loadtest-k3s.md):
> стенд `chat-k3s`, лимиты **сервис 0.5 CPU**, **БД 1 CPU**, генератор на `k3s-worker1`,
> тот же скрипт [scripts/loadtest_k3s.py](scripts/loadtest_k3s.py), профили
> write (send) / read (recent) / mixed 50/50, уровни 1..32 соединения по 15 с, сообщение 60 B.
> Видимость сообщения адресату (t0 send → inbox @TE) — раздел 8 (2026-12-15): [loadtest-visibility](loadtest-visibility/).

## 1. Что сравнивалось

| | .NET Chat MS | Chat.Rust (Single) |
|---|---|---|
| Ревизия | Chat `origin/main` (стенд 2026-12-14) | Chat.Rust `aa56282` + DigiTFactory.Rust.Libraries `53c806b` |
| Процесс | 3 пода: `chat-messages`, `chat-agents`, `chat-access` | 1 под: `chat-rust` (Axum, Single profile) |
| Порт | 8090 (messages) | 8080 |
| Хранилище | Postgres 16, БД `chat_messages` | Postgres 16 (тот же инстанс `chat-pg`), БД `chat_rust` |
| Auth | `AuthMode=bypass` | `CHAT_ALLOW_ANONYMOUS=true` |
| Размещение | node `k3s-server` | node `k3s-server` |

Сборка Rust: `docker build --build-context dtf-libs=... -t localhost/chat-rust:arm-k3s`
(rust:bookworm → `cargo build --release --locked -p chat-api` → debian:bookworm-slim),
образ 167 МБ (arm64), импортирован в containerd k3s. Манифест стенда —
[k8s/chat-rust-k3s.yaml](k8s/chat-rust-k3s.yaml). Схема БД создаётся миграциями
(sqlx) на старте: `Commands.{DomainEvents,Snapshots,AggregateStates}`, `ReadModel.{messages,inbox,last_read,integration_events}`.

API-совместимость проверена: `POST /messages/send` (тот же JSON: `correlationToken, product,
role, to, text`), `GET /messages/recent?limit=&product=` (`since` необязателен = 0), `GET /hc`.
Принято одинаково: `{"success":true,"messageId":...}`.

## 2. Оговорки к сравнению (что не одинаково)

- Rust — **один процесс**; у .NET в hot-path send/recent участвует `chat-messages`
  (`chat-access` в bypass-режиме не вызывается — `Identity.IsBypass` → `RequireProduct` = null;
  `chat-agents` в send/recent не участвует).
- **.NET пишет на каждый send ещё и integration_events** (журнал SSE-уведомлений,
  `IntegrationEventLog.AppendDomainEventAsync`). У Rust в этом билде SSE-маршрута нет
  (`/notifications/stream` отсутствует), `integration_events` = 0 при 22 585 событиях —
  т.е. .NET делает **на один INSERT в БД больше на сообщение**. Это в пользу .NET по
  «честности» работы и в пользу Rust по скорости.
- Разные БД в одном инстансе Postgres `chat-pg` (1 CPU), эфемерные.
- Rust измерялся позже; история: .NET ~10–40 тыс. событий, Rust 0 → 123 405 событий.
  Влияние истории на пропуск ранее проверено (TRUNCATE-эксперимент) — нет.
- Генератор и скрипт — одни и те же (k3s-worker1, 8 ядер, не конкурирует с сервисом).

## 3. Результаты при 0.5 CPU сервис / 1 CPU БД (пики по уровням)

| Метрика | .NET | Rust | Rust / .NET |
|---|---|---|---|
| write (send), msg/s | 46.1 (c=1) | **321.6** (c=8) | **×7.0** |
| read (recent), rps | 239.9 (c=2) | **1471.7** (c=4) | **×6.1** |
| mixed 50/50, rps | 68.5 (c=4) | **669.0** (c=4) | **×9.8** |
| ошибки | 0 | 0 | — |

### 3.1 Rust 0.5 CPU — детально (0 ошибок)

**Write (send):**
| Конк. | rps | p50, мс | p95, мс | p99, мс |
|---|---|---|---|---|
| 1 | 132.2 | 7.0 | 10.7 | 13.8 |
| 2 | 171.3 | 9.2 | 30.0 | 43.0 |
| 4 | 268.0 | 9.2 | 48.3 | 73.4 |
| 8 | 321.6 | 14.8 | 65.2 | 70.8 |
| 16 | 297.1 | 61.6 | 93.2 | 107.7 |
| 32 | 312.4 | 98.5 | 189.0 | 205.7 |

**Read (recent):**
| Конк. | rps | p50, мс | p95, мс | p99, мс |
|---|---|---|---|---|
| 1 | 513.9 | 1.8 | 2.8 | 3.3 |
| 2 | 1266.3 | 1.5 | 2.2 | 2.7 |
| 4 | 1471.7 | 1.8 | 4.2 | 34.6 |
| 8 | 1434.3 | 3.3 | 21.5 | 45.6 |
| 16 | 1438.1 | 6.2 | 47.9 | 58.2 |
| 32 | 1343.4 | 14.4 | 62.5 | 72.4 |

**Mixed 50/50:**
| Конк. | rps суммарно | из них send | p50, мс | p95, мс | p99, мс |
|---|---|---|---|---|---|
| 1 | 262.0 | ~131 | 3.7 | 6.6 | 7.5 |
| 2 | 497.5 | ~249 | 3.8 | 7.2 | 9.0 |
| 4 | 669.0 | ~335 | 5.5 | 14.8 | 30.6 |
| 8 | 646.8 | ~323 | 8.6 | 51.4 | 72.2 |
| 16 | 607.5 | ~304 | 15.2 | 82.2 | 97.5 |
| 32 | 547.1 | ~274 | 57.9 | 156.3 | 176.7 |

## 4. Где потолок: масштабирование CPU (БД 1 CPU)

| CPU сервиса | .NET write | .NET read | .NET mixed | Rust write | Rust read | Rust mixed |
|---|---|---|---|---|---|---|
| 0.5 | 46.1 | 239.9 | 68.5 | **321.6** | **1471.7** | **669.0** |
| 1 | 91.4 | 495.9 | — | 371.4 | 2279.1 | 757.4 |
| 2 | 175.9 | 870.8 | 271.8 | 491.9 | 2280.4 | 673.2 |
| 4 | 174.0 | 1440.1 | 340.6 | 517.7 | 2294.8 | 823.8 |
| потолок | ~175–176 (БД) | ~1440 | ~341 | ~500–518 (БД) | ~2295 | ~824 |

**Ключевое различие узких мест:**
- **.NET при 0.5 CPU — упёрся в CPU приложения** (cgroup 0.50/0.50, троттлинг ~100%,
  Postgres 0.08–0.30/1.0). До потолка БД он доходит только на 4 CPU (174 msg/s, БД throttle 59%).
- **Rust при 0.5 CPU — уже упёрся в БД**: на write c=8 (15 с) — Rust 0.395/0.5 CPU
  (не насыщен), **Postgres 0.976/1.0 CPU, троттлинг 80% периодов**. Пропуск Rust растёт
  с CPU сервиса слабо (322 → 371 → 492 → 518), потому что БД уже на пределе.
- Read Rust ~2 280–2 295 rps — плато уже при 1 CPU сервиса (дальше 1→4 CPU не растёт);
  .NET read растёт до 4 CPU (1440) — но и там упирается (App×CPU).

**Итого по сравнению (при 0.5/1, как просили):**
- Rust быстрее .NET в **7× на записи**, **6× на чтении**, **~10× на смешанном обмене**;
- при одинаковом «простое» (1 CPU БД) Rust доводит запись до **~500 msg/s** против
  **~175 msg/s** у .NET (×~3) — потолок у обоих уже БД;
- у .NET при 0.5 CPU огромный запас БД (до 0.3 CPU), у Rust — БД уже горячая: **у Rust
  эффективнее CPU сервиса, но он сразу упирается в Postgres**;
- **0 ошибок у обоих** — деградация мягкая (очереди/латентность), без отказов;
- **важно для честности**: .NET на каждый send пишет ещё `integration_events` (SSE-журнал),
  Rust в этом билде SSE не имеет (0 записей) — т.е. Rust делает меньше работы на сообщение;
  перед прод-выводами нужна паритетность фич (SSE/уведомления, auth-модель, агенты/доступы).

## 4.1 Память (cgroup v2; лимиты памяти не задавались)

`memory.current`/`memory.peak`, write-нагрузка по 30 с (22:00–22:02), значения включают page cache пода:

| Под | idle | под нагрузкой | peak |
|---|---|---|---|
| chat-messages (.NET) | ~130–200 МБ | ~266 МБ (write c=4, 20.9 msg/s) | 361 МБ |
| chat-agents / chat-access (.NET) | ~81 / ~82 МБ | — | 86 / 87 МБ |
| chat-pg (1 CPU) | ~760 МБ | ~790–850 МБ (page cache) | 891 МБ |
| **chat-rust (Single)** | **~2.4 МБ** | **~4.0 МБ (write c=8, 337.7 msg/s)** | **8.5 МБ** |

→ **Rust держит на два порядка меньше памяти на процесс**: ~4 МБ против ~266 МБ у .NET
`chat-messages` под нагрузкой (при этом Rust пропускает в ~16 раз больше сообщений/с).
`.NET` после нагрузки держит ~265 МБ (GC-heap не возвращается ОС). Основной потребитель на
стенде — Postgres (~760–890 МБ: shared_buffers 128 МБ + page cache).

## 5. Рекомендации

1. Rust Single — по пропуску на тех же лимитах существенно быстрее; ограничитель — БД 1 CPU
   (в write уже при 0.5 CPU Rust). Без расширения БД потолок Rust ~500 msg/s, .NET ~175 msg/s.
2. Для роста дальше — оптимизация записи БД (меньше коммитов/индексов) или больше CPU БД
   (решение владельца; сейчас БД не расширяем).
3. Привести функциональный паритет: SSE/уведомления (`integration_events`), auth-режимы
   (у Rust header-identity `x-chat-product`/`x-chat-role`, у .NET JWT — на стенде оба bypass),
   агенты/доступы (у .NET — отдельные сервисы; у Rust — Single).
4. Обе реализации деградируют мягко (0 ошибок) — для SLO смотреть p95/p99 и очередь.

## 6. Воспроизведение

```bash
# 1) сборка образа Rust (на k3s-worker1; исходники Chat.Rust + DigiTFactory.Rust.Libraries)
docker build --build-context dtf-libs=/tmp/chatrust/DigiTFactory.Rust.Libraries \
  -t localhost/chat-rust:arm-k3s /tmp/chatrust/Chat.Rust
docker save localhost/chat-rust:arm-k3s | gzip > /tmp/chat-rust-img.tgz
# 2) перенос на k3s-server и импорт
sudo k3s ctr -n k8s.io images import /tmp/chat-rust-img.tgz
sudo k3s kubectl apply -f 9-tests/k8s/chat-rust-k3s.yaml
# 3) нагрузка с k3s-worker1 (Chat.Rust)
python3 /tmp/loadtest_k3s.py --mode write --levels 1,2,4,8,16,32 --secs 15 --host 10.43.181.148 --port 8080
python3 /tmp/loadtest_k3s.py --mode read  --levels 1,2,4,8,16,32 --secs 15 --host 10.43.181.148 --port 8080
python3 /tmp/loadtest_k3s.py --mode mixed --write-ratio 0.5 --levels 1,2,4,8,16,32 --secs 15 --host 10.43.181.148 --port 8080
```

Стенд после прогонов: `chat-rust` 500m CPU (0.5), `chat-messages/agents/access` 500m,
`chat-pg` 1 CPU; лимиты возвращены к исходным. Образ/манифест Rust остаются в стенде.

## 7. Дополнение 2026-12-15: Messages Budget CQRS (Rust)

Стенд `chat-rust-bcqrs` в `chat-k3s` (node `k3s-server`, 500m CPU, порт 8080, `/hc` 200):
образ `localhost/chat-rust-bcqrs:arm-k3s` из Chat.Rust `f355d96` + DigiTFactory.Rust.Libraries `53c806b`
(`cargo build --release --locked -p chat-api`); `DEPLOYMENT_PROFILE=BudgetCqrs`,
`CHAT_ALLOW_ANONYMOUS=true`, `CHAT_POSTGRES_URL`=`CHAT_READ_POSTGRES_URL`=
`postgres://chat:chat@chat-pg:5432/chat_rust_bcqrs?sslmode=disable` (БД `chat_rust_bcqrs` в `chat-pg`, 1 CPU).
Манифест — [k8s/chat-rust-bcqrs-k3s.yaml](k8s/chat-rust-bcqrs-k3s.yaml). Схема Commands/ReadModel создаётся миграциями.
Отличия от Single: **durable SSE-журнал** (`integration_events` = 48 284, как events/MV/inbox — т.е. пишет журнал как .NET),
materialized views обновляются **асинхронно** (recent видит сообщение через ~2 с). Генератор — `k3s-worker1`, тот же скрипт/профили.

### 7.1 Результаты при 0.5 CPU / 1 CPU БД (0 ошибок)

**Write (send):**
| Конк. | rps | p50, мс | p95, мс | p99, мс |
|---|---|---|---|---|
| 1 | 154.3 | 6.4 | 8.5 | 10.9 |
| 2 | 230.8 | 6.8 | 22.0 | 38.8 |
| 4 | **349.0** | 7.3 | 43.0 | 48.0 |
| 8 | 334.6 | 13.9 | 60.0 | 63.2 |
| 16 | 346.8 | 31.4 | 72.6 | 76.0 |
| 32 | 346.3 | 95.2 | 103.5 | 113.1 |

**Read (recent):**
| Конк. | rps | p50, мс | p95, мс | p99, мс |
|---|---|---|---|---|
| 1 | 564.0 | 1.7 | 2.5 | 2.9 |
| 2 | 1263.1 | 1.5 | 2.1 | 2.6 |
| 4 | **1382.3** | 1.8 | 4.2 | 38.6 |
| 8 | 1332.0 | 3.4 | 28.0 | 49.6 |
| 16 | 1302.8 | 6.8 | 51.2 | 58.0 |
| 32 | 1159.2 | 16.5 | 65.6 | 74.2 |

**Mixed 50/50:**
| Конк. | rps суммарно | из них send | p50, мс | p95, мс | p99, мс |
|---|---|---|---|---|---|
| 1 | 234.6 | ~117 | 3.9 | 7.2 | 8.2 |
| 2 | 389.2 | ~195 | 4.5 | 10.3 | 27.3 |
| 4 | 379.1 | ~190 | 6.4 | 52.2 | 64.1 |
| 8 | 371.0 | ~186 | 11.0 | 75.7 | 92.2 |
| 16 | 503.4 | ~252 | 22.0 | 78.7 | 88.2 |
| 32 | **516.7** | ~258 | 69.2 | 99.9 | 110.7 |

### 7.2 Сводка трёх конфигураций (0.5 CPU сервис / 1 CPU БД)

| Метрика | .NET `chat-messages` | Rust Single | Rust Budget CQRS |
|---|---|---|---|
| write (send), msg/s | 46.1 | 321.6 | **349.0** |
| read (recent), rps | 239.9 | 1471.7 | **1382.3** |
| mixed 50/50, rps | 68.5 | 669.0 | **516.7** |
| ошибки | 0 | 0 | 0 |

**Узкое место BudgetCQRS:** на write c=4 (15 с) — Rust CPU 0.497/0.5 (throttle 53%), **Postgres 0.963/1.0 (throttle 62%)** —
БД на пределе, как и у Single (0.976/1.0 на write); память процесса ~6.2 МБ (peak 11.1) против ~2.4 МБ у Single (peak 8.5).

**Вывод:** BudgetCQRS ≈ Single по пропуску (write +8%, read −6%, mixed −23% — в пределах разброса и асинхронных MV+журнала);
оба ~7× быстрее .NET на записи. Ограничитель у Rust — БД 1 CPU (при 0.5 CPU сервиса БД уже ~0.96–0.98), у .NET на 0.5 CPU —
CPU приложения. Важно: BudgetCQRS пишет durable SSE-журнал (`integration_events`), как .NET, — сравнение «честнее», чем у Single.
## 8. Видимость сообщения адресату: t0 send → первое наблюдение в inbox @TE (2026-12-15)

**Вопрос владельца:** через сколько после начала `send` конкретное сообщение становится видимым адресату — сравнить .NET, Rust Single и Rust Budget CQRS при одинаковом входном потоке и лимитах.
**Метод:** [scripts/loadtest_visibility.py](scripts/loadtest_visibility.py), генератор на `k3s-worker1`, сервисы на `k3s-server` (0.5 CPU сервис / 1 CPU БД, те же образы/SHA, что в разделах 1–7). Один отправщик с пейсингом: **20 msg/s × 30 с = 600 попыток на повтор, 3 повтора на профиль**. Свой тестовый адресат **@TE** (`to=@TE`, `product=Chat`); чужие инбоксы не читались; inbox @TE — собственный (inbox двигает read-курсор @TE).
На каждое сообщение: монотонный **t0 (perf_counter) до POST** → `POST /messages/send` → HTTP-статус, `success=true`, фактический `messageId`; отдельно — HTTP-латентность (t_http − t0). Видимость — **первое появление именно этого `messageId` в `GET /messages/inbox?role=@TE&product=Chat`** (время наблюдения = момент получения ответа опроса). Опрос inbox: **интервал 100 мс**; **дедлайн видимости 30 с от t0 — экспериментальный** (согласованного SLO нет); после остановки потока — drain 15 с. **Не пропустить ID:** один поллер собирает все `messageId` из каждого ответа inbox; сверка по множеству отправленных; отчёт — attempts / accepted / seen_by_deadline / late / unseen; unique-ID проверены по сырым файлам (600 unique messageId, seen 600). `/recent?limit=5` как доказательство доставки НЕ использовался; общая проекция отдельно не измерялась.
**Контроль разрешения:** при опросе 20 мс (10 с, .NET и Single) p50 видимости ~80–90 мс — тот же порядок, что при 100 мс: задержка реальная (асинхронная проекция/inbox), а не шаг опроса.

### 8.1 Сырые результаты (по повторам; все — HTTP 200 + success=true + messageId, 0 ошибок)
| Профиль | Повтор | attempts | accepted | seen_by_deadline | late | unseen | HTTP p50/p95/p99, мс | vis p50/p95/p99, мс | vis min/max, мс |
|---|---|---|---|---|---|---|---|---|---|
| .NET `chat-messages` | 1 | 600 | 600 | 600 | 0 | 0 | 15.9 / 72.3 / 87.3 | 124.3 / 229.8 / 285.8 | 22.4 / 365.6 |
| .NET `chat-messages` | 2 | 600 | 600 | 600 | 0 | 0 | 16.0 / 86.8 / 94.2 | 127.5 / 272.0 / 294.4 | 20.1 / 301.3 |
| .NET `chat-messages` | 3 | 600 | 600 | 600 | 0 | 0 | 16.6 / 74.3 / 88.3 | 125.2 / 216.5 / 267.6 | 24.5 / 294.8 |
| Rust Single `chat-rust` | 1 | 600 | 600 | 600 | 0 | 0 | 8.0 / 31.5 / 37.3 | 130.6 / 237.6 / 316.2 | 41.6 / 399.1 |
| Rust Single `chat-rust` | 2 | 600 | 600 | 600 | 0 | 0 | 8.9 / 40.3 / 41.6 | 160.0 / 298.9 / 391.2 | 39.3 / 403.5 |
| Rust Single `chat-rust` | 3 | 600 | 600 | 600 | 0 | 0 | 8.3 / 15.9 / 64.4 | 133.2 / 262.3 / 305.0 | 38.9 / 375.4 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 1 | 600 | 600 | 600 | 0 | 0 | 7.9 / 45.9 / 47.4 | 112.4 / 199.0 / 247.7 | 27.5 / 298.3 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 2 | 600 | 600 | 600 | 0 | 0 | 7.3 / 9.0 / 10.8 | 92.6 / 157.3 / 179.7 | 25.8 / 244.8 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 3 | 600 | 600 | 600 | 0 | 0 | 7.6 / 9.5 / 10.8 | 89.9 / 151.1 / 176.3 | 24.6 / 183.8 |

**Знаменатель p50/p95/p99:** `seen 600 of accepted 600` в каждом повторе; таймауты (late/unseen) — 0, они не скрыты и перечислены отдельно. После остановки потока очереди догнать не потребовалось: остаток 0 (все 600 увидены до дедлайна; наблюдение завершено по all_seen, drain 15 с не понадобился).

### 8.2 Медианы по 3 повторам и вывод
| Профиль | HTTP p50, мс | vis p50, мс | vis p95, мс | vis p99, мс | accepted/seen |
|---|---|---|---|---|---|
| .NET `chat-messages` | 16.0 | 125.2 | 229.8 | 285.8 | 1800/1800 |
| Rust Single `chat-rust` | 8.3 | 133.2 | 262.3 | 316.2 | 1800/1800 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 7.6 | 92.6 | 157.3 | 179.7 | 1800/1800 |

**CPU (cgroup `cpu.stat` пода измеряемой реализации, среднее за повтор; PG — `chat-pg`):**
| Профиль | app CPU (3 повтора, из лимита 0.5) | app throttle | PG CPU (из 1.0) | PG throttle |
|---|---|---|---|---|
| .NET `chat-messages` | 0.42 / 0.39 / 0.41 | 186 / 139 / 156 | 0.30 / 0.29 / 0.30 | 0 / 0 / 0 |
| Rust Single `chat-rust` | 0.05 / 0.06 / 0.06 | 0 / 0 / 0 | 0.64 / 0.80 / 0.77 | 52 / 140 / 89 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 0.40 / 0.09 / 0.06 | 131 / 10 / 0 | 0.84 / 0.25 / 0.22 | 121 / 4 / 0 |

Оговорка по CPU: съём до/после повтора (31.5 с) даёт заметный разброс между повторами у Rust-профилей (вероятно фоновые операции БД/прогрев) — CPU здесь ориентир, не главный вывод.

**Вывод:**
- **Сообщение доезжает до адресата (inbox @TE) во всех трёх реализациях: 1800/1800 на профиль увидены до дедлайна 30 с, опоздавших и потерянных нет, ошибок нет.**
- **Сквозная задержка send → видимость адресату — порядка 100 мс (p50):** .NET ≈125 мс, Rust Single ≈133 мс, Rust BudgetCQRS ≈93 мс (медианы 3 повторов); p95 — ≈230 / ≈262 / ≈157 мс; p99 — ≈286 / ≈316 / ≈180 мс. Разница между реализациями — в пределах разброса; все три укладываются в ~0.4 с максимум.
- **HTTP-ответ заметно быстрее видимости** (и это не одно и то же): .NET p50 16 мс, Rust ~7–8 мс; т.е. основная часть сквозного пути — асинхронная проекция в inbox (адресату), а не HTTP 200.
- При 20 msg/s (тот же входной поток) .NET-пода потребляет ~0.4 из 0.5 CPU, Rust-пода — 0.05–0.09 CPU; БД у Rust-профилей загружена сильнее (0.2–0.84 из 1), но запас есть.
- Сырые данные: [loadtest-visibility/](loadtest-visibility/) — `vis-{dotnet,single,bcqrs}-r{1,2,3}.json` (per-message: seq, messageId, status, success, http_ms, vis_ms, t0_rel_ms, seen_rel_ms; плюс unseen_ids/late_ids).

**Команды:** `python3 /tmp/loadtest_visibility.py --profile dotnet --host 10.43.96.172 --port 8090 --rate 20 --seconds 30 --deadline-sec 30 --drain-sec 15 --poll-interval 0.1 --raw /tmp/vis-dotnet-r1.json` (аналогично `single` 10.43.181.148:8080 и `bcqrs` 10.43.175.104:8080).