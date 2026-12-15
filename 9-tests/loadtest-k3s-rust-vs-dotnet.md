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
**Метод:** [scripts/loadtest_visibility.py](scripts/loadtest_visibility.py), генератор на `k3s-worker1`, сервисы на `k3s-server` (0.5 CPU сервис / 1 CPU БД; те же образы/SHA, что в разделах 1–7). Один отправщик с пейсингом: **20 msg/s × 30 с = 600 попыток на повтор; 3 повтора на профиль**. Свой тестовый адресат **@TE** (`to=@TE`, `product=Chat`), его inbox — в изолированной БД стенда, конкурентного читателя нет; чужие инбоксы не читались; `/recent` как доказательство доставки не использовался.
На каждое сообщение: монотонный **t0 (perf_counter) до POST** → `POST /messages/send` → HTTP-статус, `success=true`, фактический `messageId`; отдельно — HTTP-латентность (t_http − t0). Видимость — **первое появление именно этого `messageId` в `GET /messages/inbox?role=@TE&product=Chat`**; время наблюдения = момент получения ответа опроса. **Опрос: интервал 100 мс. Дедлайн видимости: 30 с от t0 — экспериментальный** (согласованного SLO нет). **Наблюдение — до max(t0)+30 с, затем ещё 15 с; полное окно, без раннего выхода**: late = увидено после дедлайна, но в окне; unseen = «не увидено к концу наблюдения».
**Не пропустить ID:** один поллер собирает все `messageId` из каждого ответа inbox; полнота сверяется по множеству принятых (600 unique). inbox **не имеет limit/страниц**: .NET `ReadInboxHandler` и Rust `inbox_page` возвращают все строки новее курсора (роль+продукт), курсор → max(timestamp) возвращённых; за прогон все 600/600 unique увидены — сдвиг курсора ID не скрыл.
**Отправка (плановое/фактическое):** план i/20 с; факт t0 и lag = t0 − план; в отчёте — offered и actual (по последнему send), lag max/mean, число отправок lag>1 мс и HTTP>50 мс. Для .NET в повторе 3 отправщик не выдержал план (HTTP p50 87 мс) → фактический поток **16.0 msg/s, а не 20** (см. таблицу).

**Пилот (первый прогон, неполное окно):** первый прогон завершал наблюдение по all_seen (окно короче max(t0)+30+15) — сырые [pilot-*.json](loadtest-visibility/) (`pilot-{dotnet,single,bcqrs}-r{1,2,3}.json`): 600/600/600, late/unseen=0; медианы vis p50 .NET 125 / Single 133 / BudgetCQRS 93 мс. Помечен как пилот с неполным окном; ниже — полное окно.

### 8.1 Полное окно — сырые результаты (все: HTTP 200 + success=true + messageId, 0 ошибок; attempts=accepted=seen_by_deadline=600)
| Профиль | R | offered/actual, msg/s | send lag max/mean, мс | HTTP>50 мс (из 600) | HTTP p50/p95/p99, мс | vis p50/p95/p99, мс | vis min/max, мс | late | unseen |
|---|---|---|---|---|---|---|---|---|---|
| .NET `chat-messages` | 1 | 20 / 19.9 | 1381.6 / 375.9 | 259 | 18.1 / 99.4 / 129.9 | 189.8 / 300.3 / 359.1 | 22.3 / 399.9 | 0 | 0 |
| .NET `chat-messages` | 2 | 20 / 20.0 | 127.0 / 6.5 | 92 | 16.2 / 77.6 / 91.9 | 126.3 / 230.9 / 285.6 | 23.8 / 314.1 | 0 | 0 |
| .NET `chat-messages` | 3 | 20 / **16.0** | 7872.2 / 4226.8 | 375 | 87.0 / 97.4 / 99.9 | 203.3 / 299.4 / 375.2 | 77.7 / 386.5 | 0 | 0 |
| Rust Single `chat-rust` | 1 | 20 / 20.0 | 17.1 / 0.4 | 48 | 8.8 / 51.3 / 53.3 | 149.9 / 256.7 / 282.8 | 39.9 / 313.7 | 0 | 0 |
| Rust Single `chat-rust` | 2 | 20 / 20.0 | 31.7 / 0.5 | 6 | 9.7 / 33.8 / 37.7 | 191.7 / 302.6 / 379.0 | 49.1 / 402.6 | 0 | 0 |
| Rust Single `chat-rust` | 3 | 20 / 20.0 | 1.7 / 0.2 | 0 | 7.6 / 10.3 / 45.0 | 126.5 / 196.7 / 243.0 | 37.9 / 300.5 | 0 | 0 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 1 | 20 / 20.0 | 1.4 / 0.2 | 0 | 7.4 / 9.2 / 10.8 | 99.7 / 172.0 / 205.5 | 26.2 / 212.1 | 0 | 0 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 2 | 20 / 20.0 | 4.3 / 0.2 | 0 | 7.8 / 9.6 / 11.2 | 106.4 / 178.2 / 202.3 | 24.7 / 221.2 | 0 | 0 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 3 | 20 / 20.0 | 0.7 / 0.1 | 0 | 8.4 / 34.4 / 35.5 | 127.5 / 232.6 / 254.8 | 26.2 / 288.1 | 0 | 0 |

**Знаменатель** p50/p95/p99: `seen 600 of accepted 600` в каждом повторе; late/unseen = 0 (не скрыты). **После остановки потока (конец окна) остаток 0** — все 600 увидены до дедлайна, неувиденных к концу наблюдения нет.

### 8.2 Медианы 3 повторов и вывод
| Профиль | HTTP p50, мс | vis p50, мс | vis p95, мс | vis p99, мс | accepted/seen |
|---|---|---|---|---|---|
| .NET `chat-messages` | 18.1 | 189.8 | 299.4 | 359.1 | 1800/1800 |
| Rust Single `chat-rust` | 8.8 | 149.9 | 256.7 | 282.8 | 1800/1800 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 7.8 | 106.4 | 178.2 | 205.5 | 1800/1800 |

**CPU (cgroup `cpu.stat` пода измеряемой реализации, среднее за повтор; PG — `chat-pg`):**
| Профиль | app CPU (из 0.5) | app throttle (периодов) | PG CPU (из 1.0) | PG throttle |
|---|---|---|---|---|
| .NET `chat-messages` | 0.47 / 0.21 / 0.26 | 600 / 151 / 376 | 0.69 / 0.24 / 0.23 | 280 / 0 / 0 |
| Rust Single `chat-rust` | 0.03 / 0.03 / 0.02 | 0 / 0 / 0 | 0.73 / 0.77 / 0.50 | 119 / 359 / 21 |
| Rust BudgetCQRS `chat-rust-bcqrs` | 0.03 / 0.07 / 0.16 | 0 / 14 / 102 | 0.24 / 0.48 / 0.46 | 5 / 42 / 187 |

Оговорки: разброс между повторами значителен (хост/фон); CPU — ориентир. .NET при 20 msg/s работает у предела CPU-квоты (троттлинг), в повторе 3 не удержал поток 20 msg/s (факт 16.0).

**Вывод:**
- Во всех профилях **сообщение доезжает до адресата: 1800/1800 на профиль к дедлайну, late=0, unseen=0, ошибок 0**; остаток после остановки — 0.
- **Сквозная задержка send → видимость адресату** (полное окно, медианы 3 повторов): .NET ≈190 мс (p95 299, p99 359), Rust Single ≈150 мс (257, 283), BudgetCQRS ≈106 мс (178, 206). .NET в повторе 3 не выдержал 20 msg/s (16.0, lag до 7.9 с); Rust-профили поток 20 msg/s выдержали (lag ≤ 32 мс).
- HTTP-ответ быстрее видимости (p50: .NET 18, Rust 8) — HTTP 200 ≠ доставка; основная часть сквозного пути — асинхронная проекция в inbox.
- Пилот (неполное окно) дал те же качественные результаты (1800/1800, late/unseen=0); его vis p50 125/133/93 мс близки, но помечены.

**Сырые данные:** полное окно — [loadtest-visibility/](loadtest-visibility/) `vis-{dotnet,single,bcqrs}-r{1,2,3}.json`; пилот — `pilot-*.json`.
**Команды:** `python3 /tmp/loadtest_visibility.py --profile dotnet --host 10.43.96.172 --port 8090 --rate 20 --seconds 30 --deadline-sec 30 --drain-sec 15 --poll-interval 0.1 --raw /tmp/vis2-dotnet-r1.json` (аналогично `single` 10.43.181.148:8080 и `bcqrs` 10.43.175.104:8080).
## 9. CQRS split (Rust, Chat.Rust 24b8362) — Command + Query, 3 БД по 0.5 CPU (2026-12-15)

**Топология (подтверждена запросами к БД и пода́м, namespace `chat-cqrs`):**
- **pg-command** (БД `chat_command`): только `Commands.*` — `DomainEvents`, `AggregateStates`, `Snapshots`; `ChangedValueObjectsJson` = **jsonb**; `ReadModel` в этой БД **нет**. 36 773 события.
- **pg-read-primary** (БД `chat_read`): только `ReadModel.*` — `messages`, `inbox`, `last_read`, `integration_events` (+ `_sqlx_migrations`); `Commands` **нет**. 36 773 сообщений.
- **pg-read-standby**: физическая реплика `chat_read` — `pg_is_in_recovery()=t`; на primary `pg_stat_replication`: `walreceiver / streaming / async`, replay lag 0 байт; счётчики совпадают с primary (36 773).
- **Два деплоймента**: `messages-command` (`DEPLOYMENT_PROFILE=Cqrs`, `CHAT_CQRS_ROLE=command`; `CHAT_POSTGRES_URL`→pg-command, `CHAT_READ_POSTGRES_URL`→pg-read-primary) и `messages-query` (`Cqrs`/`query`; только `CHAT_QUERY_POSTGRES_URL`→pg-read-standby). Изоляция маршрутов: `POST /messages/send` на Query → 404; inbox @TE — только Command; recent — Query.
- **Лимиты** (по требованию владельца): каждый из 5 подов — 0.5 CPU: `messages-command` 0.5, `messages-query` 0.5, `pg-command` 0.5, `pg-read-primary` 0.5, `pg-read-standby` 0.5. Образ `localhost/chat-rust-cqrs:arm-k3s` (Chat.Rust `24b8362` + libs `53c806b`). Манифесты: [k8s/chat-cqrs-db.yaml](k8s/chat-cqrs-db.yaml), [k8s/chat-cqrs-app.yaml](k8s/chat-cqrs-app.yaml).

### 9.1 Пропускная способность (тот же скрипт, 1..32 конкуренции, 15 с на уровень; 0 ошибок)
| Профиль | c=1 | c=2 | c=4 | c=8 | c=16 | c=32 | пик |
|---|---|---|---|---|---|---|---|
| write (send → Command), msg/s | 136.1 | 153.5 | 240.8 | 239.4 | **250.4** | 229.7 | 250.4 |
| read (recent → Query), rps | 584.3 | 1243.8 | **1247.6** | 1245.8 | 1026.2 | 1009.2 | 1247.6 |
| mixed 50/50 (send→Command + recent→Query), rps | 231.5 | 382.9 | 320.4 | 289.9 | 423.9 | **486.8** | 486.8 |

**CPU за режим (cgroup, среднее за 106 с; лимит 0.5 на каждый под):**
| Под | write | read | mixed |
|---|---|---|---|
| messages-command | 0.33 | 0.00 | 0.38 |
| messages-query | 0.00 | 0.34 | 0.10 |
| pg-command | 0.30 | 0.02 | 0.24 |
| pg-read-primary | **0.38** | 0.02 | **0.43** |
| pg-read-standby | 0.10 | **0.38** | 0.18 |

Самое горячее место — **pg-read-primary** (0.38–0.43 из 0.5, троттлинг 602–714 периодов); pg-command 0.24–0.30; pg-read-standby 0.10–0.38.
Для справки: BudgetCQRS при 0.5 CPU сервис / 1 CPU одна БД давал пики write 349.0 / read 1382.3 / mixed 516.7 — лимиты БД там другие (1 CPU на одну БД против 0.5 на каждую из трёх), поэтому прямое сравнение некорректно; split при 0.5 на БД даёт 250 / 1248 / 487.

### 9.2 Видимость адресату и реплики (20 msg/s × 30 с, 3 повтора; полное окно max(t0)+30+15; опрос 100 мс; 0 ошибок, 600/600/600, late/unseen = 0)
| Повтор | HTTP p50/p95/p99, мс | первичная проекция (inbox @TE на Command) p50/p95/p99, мс | видимость на реплике (recent на Query) p50/p95/p99, мс | send lag max, мс |
|---|---|---|---|---|
| 1 | 7.6 / 10.6 / 20.0 | 100.3 / 163.7 / 190.9 | 72.8 / 126.0 / 137.4 | 19.9 |
| 2 | 7.7 / 11.7 / 27.1 | 104.4 / 185.8 / 209.4 | 72.0 / 125.6 / 138.8 | 27.5 |
| 3 | 9.2 / 39.1 / 87.3 | 148.8 / 301.7 / 354.8 | 87.8 / 150.0 / 163.1 | 39.8 |

- **HTTP ack** (send→200+messageId) — p50 7.6–9.2 мс; фактический поток 20.0 msg/s все повторы (lag ≤ 39.8 мс); 600/600 accepted/seen по обоим путям, late/unseen 0, остаток 0.
- **Первичная проекция** (inbox @TE на Command; inbox двигает read-курсор и пишет last_read) — p50 100–149 мс.
- **Реплика** (recent на Query, физический hot-standby) — p50 72–88 мс. Методы разные (inbox с записью курсора vs recent только чтение), поэтому числа не строго «одно и то же»; оба пути — порядка 100 мс.
- CPU подов в прогоне видимости: command 0.03–0.15, query 0.04–0.05, pg-command 0.02–0.05, pg-read-primary 0.22–0.35, pg-read-standby 0.04–0.05 (из 0.5).
- Сырые данные: [loadtest-visibility/cqrs-split-vis-r{1,2,3}.json](loadtest-visibility/).

**Вывод:** split-конфигурация при 0.5 CPU на каждую БД и на каждый хост работает: 0 ошибок на всех профилях; предел упирается в `pg-read-primary` (0.38–0.43/0.5 под смешанной нагрузкой) и частично в CPU Command при записи; сообщение доезжает до адресата (inbox на Command) и до асинхронной реплики (Query recent) за ~100 мс (p50), потерь нет.
## 10. Сравнительная таблица конфигураций Rust: Single / Budget CQRS / CQRS split (2026-12-15)

### 10.1 Что это за конфигурация

| | Single | Budget CQRS | CQRS split |
|---|---|---|---|
| Ревизия Chat.Rust | `aa56282` | `f355d96` | `24b8362` |
| Процессов (подов) | 1: `chat-rust` | 1: `chat-rust-bcqrs` | 2: `messages-command` + `messages-query` |
| PostgreSQL | 1 (`chat_rust`): `Commands.*` + `ReadModel.*` | 1 (`chat_rust_bcqrs`): `Commands.*` + `ReadModel.*` | 3: `pg-command` (`chat_command`: `Commands.*`, jsonb) → `pg-read-primary` (`chat_read`: `ReadModel.*`) → `pg-read-standby` (асинхронный физический hot-standby `chat_read`) |
| Проекция | in-process, в ту же БД | отдельные Command/Read pools (та же БД), async MV, durable SSE-журнал | проектор Command → read-primary; Query читает только read-standby (async, read-only) |
| Чтение | тот же процесс | тот же процесс | Query: recent/search/read-cursor/last-timestamp/notifications; inbox — только Command (двигает read-курсор) |
| SSE / журнал уведомлений | нет (`integration_events` = 0) | есть (durable SSE journal) | есть (`integration_events` в read store; `/notifications/stream` на Query) |
| Лимиты CPU (стенд) | 0.5 сервис / 1.0 БД | 0.5 сервис / 1.0 БД | 0.5 command + 0.5 query; по 0.5 каждая из 3 БД |

### 10.2 Пропускная способность (тот же тест: 1→32 конкуренции, 15 с на уровень; 0 ошибок)

| Метрика | Single | Budget CQRS | CQRS split |
|---|---|---|---|
| write (send), пик msg/s | 321.6 (c=8) | 349.0 (c=4) | **250.4** (c=16) |
| read (recent), пик rps | **1471.7** (c=4) | 1382.3 (c=4) | 1247.6 (c=4) |
| mixed 50/50, пик rps | **669.0** (c=4) | 516.7 (c=32) | 486.8 (c=32) |
| Узкое место | БД 0.976/1 CPU | БД 0.963/1 CPU | pg-read-primary 0.38–0.43/0.5; Command 0.33–0.38/0.5 |

### 10.3 Видимость (20 msg/s × 30 с, 3 повтора, полное окно, 600/600/600, late/unseen = 0)

| Метрика | Single | Budget CQRS | CQRS split |
|---|---|---|---|
| HTTP ack p50, мс | 8.8 | 7.8 | 7.6–9.2 |
| send→видимость p50 / p95 / p99 (inbox @TE), мс | 149.9 / 256.7 / 282.8 | 106.4 / 178.2 / 205.5 | первичная (inbox Command): 104.4 / 185.8 / 209.4 |
| Видимость на реплике (recent Query) p50/p95/p99, мс | — (реплики нет) | — | 72.8 / 126.0 / 138.8 |
| send lag max, мс | ≤ 31.7 | ≤ 4.3 | ≤ 39.8 |

### 10.4 Как читать сравнение (оговорки)

- **Лимиты БД разные:** Single/BCQRS — одна БД 1 CPU; CQRS split — три БД по 0.5 CPU и два хоста по 0.5. Поэтому пропускная способность не «при одинаковых лимитах»: у split суммарно 1.5 CPU БД, но каждая ограничена 0.5; в write/mixed он упирается в `pg-read-primary` (0.38–0.43 из 0.5) и `messages-command` (0.33–0.38 из 0.5), а Single/BCQRS — в единственную БД (0.96–0.98 из 1.0).
- **Single** — один процесс без SSE-журнала (в билде `aa56282` раздела уведомлений/журнала нет, `integration_events` = 0); **BCQRS и CQRS split** пишут durable SSE-журнал (`integration_events`), т.е. делают на запись больше — их сравнение с .NET «честнее».
- **CQRS split:** inbox — только Command (двигает read-курсор и пишет `last_read`), поэтому первичная видимость измерена через inbox, а реплика — через `recent` (только чтение); методы разные, оба ~100 мс. Для Single/BCQRS видимость — inbox @TE того же процесса.
- **Для справки .NET `chat-messages`** (0.5 CPU сервис / 1 CPU БД): write 46.1, read 239.9, mixed 68.5; HTTP p50 18.1; видимость p50/p95/p99 189.8 / 299.4 / 359.1.
- Числа — на этом стенде (k3s-server, Orange Pi) с наблюдаемым разбросом между повторами (см. §8–§9).
## 11. Графики: .NET vs Rust (2026-12-15)

Построены скриптом [scripts/make_charts.py](scripts/make_charts.py) (Pillow: matplotlib в окружении нет; рендер ×2 + LANCZOS) по данным разделов 3, 4, 8, 9, 10. Цвета: .NET — индиго, Rust Single — янтарный, Rust Budget CQRS — изумрудный, Rust CQRS split — фиолетовый.

**Пиковая пропускная способность** (0.5 CPU сервис / 1 CPU БД; CQRS split — 0.5+0.5 CPU, 3 БД по 0.5 CPU):

![Пиковая пропускная способность: .NET vs Rust](charts/01-throughput-peaks.png)

**Пропускная способность по числу соединений** (уровни 1→32, 15 с):

![Пропускная способность по числу соединений](charts/02-throughput-vs-concurrency.png)

**Видимость сообщения адресату** (send → первое появление ID у получателя, p50/p95/p99, медианы 3 повторов):

![Видимость сообщения адресату](charts/03-visibility.png)

**HTTP-ответ ≠ доставка** (send → HTTP 200 vs send → видимость, p50):

![HTTP-ответ ≠ доставка](charts/04-http-vs-visibility.png)

**Масштабирование по CPU сервиса** (.NET vs Rust Single, БД 1 CPU):

![Масштабирование по CPU сервиса](charts/05-cpu-scaling.png)