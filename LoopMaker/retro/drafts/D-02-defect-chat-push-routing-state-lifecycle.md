# D-02: push-мост Chat — routing, прочитанное, EPERM и DSH session lifecycle

> Статус: задокументировано по фактическому инциденту 2026-12-03; финальный фикс `f2f1217`.
> Область: `dsh-plugin-chat`, граница Chat MS ↔ DSH sessions.
> Связанные документы: [INCIDENT-2026-12-03](../../../Docs/INCIDENT-2026-12-03-chat-push-state-eprm.md),
> [ADR: маркер прочитанного в сервисе](../../../04-architecture/decisions/2026-12-03-read-marker-in-service.md),
> [BE-002](../../../5-tech-backlog/back-end/BE-002.md).

## 1. Почему этот кейс важен

Серия дефектов push выглядела как несколько независимых проблем:

- уведомление приходило отправителю;
- одинаковый тег в Chat и XDiary будил обе сессии;
- сообщения переставали будить агентов;
- после исправления маршрутизации появлялись дубли;
- `rename` state-файла падал с `EPERM`;
- после устранения EPERM мост вообще переставал доставлять.

На практике это **одна цепочка из четырёх разных корней**, которые нельзя смешивать:

1. неоднозначная адресация `(product, role)`;
2. второе, локальное представление «прочитанного»;
3. общий writable state на несколько процессов;
4. отсутствие session identity в `apply` и неправильный fallback.

Исправление только одного слоя регулярно создавало видимость регресса в следующем.

## 2. Хронология дефектов и что именно было исправлено

| Этап | Симптом / ошибочное допущение | Исправление | Что осталось или выяснилось |
|---|---|---|---|
| Same-tag | Сообщение `@LM → @LM` не будило адресата: тег совпал с отправителем | `d864e09` — убрано ошибочное подавление same-tag | Само совпадение тегов не является self-echo |
| Несколько сессий тега | Fan-out выбирал только Chat-сессию | `0478738` — доставка во все live-регистрации | Без фильтра по продукту это слишком широкая доставка |
| Cross-product inbox | После чтения Chat LM сообщение исчезало из XDiary LM | `2a3306a` — убран фильтр по штампу отправителя | Позже контракт заменён явной адресацией: same-tag inbox изолирован |
| Self-echo в push | Отправитель получал уведомление о собственной отправке | `d2930e4` — suppression по `sentMessageIds` целевой сессии | Чужие same-tag сессии должны получать сообщение |
| Retry после EPERM | Повторная отправка создавала новый `CorrelationToken` | `cf9b99d` — один token/body на логическую отправку | Серверная идемпотентность работает только при том же token |
| Routing по `message.product` | Push будил обе регистрации одной роли, включая отправителя | `d9cb57d` — попытка фильтра по продукту | Штамп отправителя не является маршрутом; требовался `addressee.product` |
| Явная адресация | Голый `@DO` неоднозначен между продуктами | `c4cd6af` — `Addressee(product, role)`, `b85df93` — матрица M1–M7 | `message.product` — только штамп автора; `addressee.product` ведёт доставку |
| ALL в inbox | `ALL@product` и cross-mode могли смешивать broadcast | `04f60be` — ALL только при совпадении product | Без product видны только прямые адресаты, не все broadcast |
| Общий state | Несколько DSH-процессов писали один `chat-push-state.json`, `EPERM` | `7b5bfac` — серверный `read-cursor`, per-session pending, удалены `cursor/edge/seen` | Нужна была ещё настоящая per-agent изоляция моста |
| `unscoped.json` | `apply` не дал sessionId; fallback снова обслуживал всех | `685707d` — env-fallback и запрет unscoped production | Env есть только в tool-shell; мост корректно остановился, но не доставлял |
| DSH lifecycle | Plugin host не имеет ambient session identity в `apply` | **`f2f1217`** — запуск через `agent/created` + `agent.ctx.effect` | Финальная рабочая модель per-agent |
| Незарегистрированные сессии | Per-agent мост без `chat_register` молчал даже при корректном заголовке | **`bd0caa7`** — scope только по `(product, role)` заголовка текущего агента | Нет fanout по чужим сессиям; role/product сохраняются в state |

## 3. Финальный дефект: почему push «опять не работал»

### 3.1. Наблюдаемые факты

После `7b5bfac` в рабочем каталоге появился:

```text
~/.dsh/chat-loop/unscoped.json
```

В нём было:

```json
{ "role": "", "product": "Chat", "pending": [ ... ] }
```

Это доказало, что production вошёл в legacy fallback:

- `ownerSessionId` был пуст;
- мост опросил ленту за всех;
- pending разных сессий снова оказался в одном файле;
- доставка и изоляция per-session не работали.

После запрета fallback в `685707d` лог показал:

```text
sessionId не определён; мост остановлен, чтобы не обслуживать чужие сессии
```

Остановка была правильной защитой, но не решением доставки.

### 3.2. Ошибочные предположения

1. **`exec.agent.session.id` доступен в `apply`.** Нет: он относится к контексту выполнения
   инструмента, а не к инициализации плагина.
2. **`DSH_AGENT_SESSION_ID` доступен в plugin host.** Нет: переменная присутствует в
   tool-shell, но не в процессе plugin host.
3. **Если sessionId не найден, можно продолжить в legacy-режиме.** Нельзя: это silently
   возвращает общее состояние и fanout за всех.
4. **Per-session файл сам по себе обеспечивает per-session доставку.** Нет: файл лишь
   хранилище; если мост по-прежнему маршрутизирует всех, дубли остаются.

### 3.3. Фактический корень

`apply` — не per-agent lifecycle boundary. Таймеры и эффекты плагина также не должны
полагаться на ambient initiator. Нужно создавать мост для **каждого конкретного Agent**
с явным `agent.session.id`.

Канонический механизм установленного DSH:

```js
ctx.on('agent/created', agent => startForAgent(agent))
agent.ctx.effect(async () => {
  await push.start()
  return () => push.stop()
})
```

Дополнительно при reload нужно пройти по уже живым `ctx.agents.list()` — иначе существующие
агенты останутся без моста до пересоздания.

## 4. Итоговая модель

### 4.1. Ответственность слоёв

| Факт | Владелец |
|---|---|
| `message.product` — штамп отправителя | Chat MS |
| `addressee.product + addressee.role` — маршрут | Chat MS / Addressee VO |
| `last_read(product, role)` — что прочитано | **только Chat MS**, MV `last_read` |
| `(product, role, sessionId)` — регистрация агента | плагин |
| Pending доставки в конкретную сессию | per-agent файл плагина |
| Когда создать/остановить мост | `agent/created` + `agent.ctx.effect` |

### 4.2. Per-agent state

```text
~/.dsh/chat-loop/<sessionId>.json
```

Хранит только обвязку и pending:

- `role`, `product`;
- `pending[].key` (`eventId`);
- `attempts`, `firstAt`;
- `deliveredAt`;
- служебные данные throttle/freeze.

Локальных `cursor`, `edge`, `seen` нет.

### 4.3. Жизненный цикл сообщения

1. Мост получает `lastReadAt` через `GET /messages/read-cursor?role=X&product=P`.
2. Читает `recent` и выбирает только адресатов своей регистрации.
3. Доставляет followup в свою сессию.
4. Сохраняет pending с `eventId` и `deliveredAt`.
5. Повторный poll не отправляет тот же followup.
6. Агент вызывает `chat_inbox`; сервер двигает `last_read`.
7. Следующий poll удаляет pending по серверному маркеру.
8. После restart прочитанное не будится; непрочитанный pending закрытой сессии сохраняется.

`ReadInbox` из push **не вызывается**: он двигает курсор за роль.

## 5. Почему тесты пропустили дефект

Тесты вызывали `createPush()` напрямую с готовым session/registration context. Они проверяли
маршрутизацию и файлы, но **не проверяли запуск через `apply`**.

Поэтому были зелёными:

- матрица M1–M7;
- 3 ОС-процесса × 360 poll-циклов;
- restart и pending закрытой сессии;
- per-session state без `cursor/edge/seen`.

А production падал раньше — на получении session identity.

Новые обязательные регрессии:

1. `apply`: живой Agent получает мост через `agent.ctx.effect` и явный `sessionId`.
2. Production без session identity не включает unscoped fallback.
3. `DSH_AGENT_SESSION_ID` в тестовом окружении изолирует state только своей сессии.
4. Reload обрабатывает уже существующих агентов, не только будущий `agent/created`.

Текущий набор: **83/83 plugin**, CI `47080017720` и `47094012212` зелёные.

## 6. Live-evidence финального исправления

После `plugin_manager` disable/enable (`application=applied`):

- созданы отдельные state-файлы для **7 зарегистрированных сессий**;
- `unscoped.json` больше не используется новым кодом;
- probe `f8ba4fc5-9d04-4d68-b084-3d9322c1f7a3` доставлен только:

```text
@LM@Chat#session-b8b80ac6-b9cf-4031-87e6-ee4f18452719
```

- следующий poll не создал повтор;
- новых `EPERM` после reload нет;
- отчёт команде: `11aeb52c-3ed1-4a91-8ec5-b9c182c11d42`.

Дополнительный кейс `bd0caa7`: probe `2f0e2d68-1aa2-40b6-a9ab-09e14ead6115` доставлен в
`@AR@Chat#session-edc0a604-a602-4e23-8c34-55bde1012f74` **без `chat_register`** — scope
получен из заголовка только этой сессии. Следующий poll не создал повтор.

Это принципиально отличается от утверждения «коммит в main значит исправлено»: проверены
**активный bundle, per-agent файлы и фактическая доставка**.

## 7. Нормы на будущее

### Код

1. Не хранить второе «прочитанное» в плагине. Только серверный `read-cursor`.
2. Не маршрутизировать по `message.product`; только по `addressee.product`.
3. Не создавать shared state без явного владельца-писателя.
4. Не полагаться на ambient session identity в `apply`, таймерах или tool-shell env.
5. Per-agent ресурсы создавать через `agent/created` и `agent.ctx.effect`.
6. Не возвращать legacy fanout, если scope неизвестен: остановка безопаснее доставки не туда.
7. Pending не удалять сразу после followup: дождаться серверного `lastReadAt`.
8. Retry `chat_send` — только с тем же `CorrelationToken` и неизменным body.

### Тесты

1. Дефект требует regression на том же уровне, где возник: `createPush` недостаточно для
   ошибки `apply`/lifecycle.
2. Матрица M1–M7 — реальный `ChatPush.poll`, не только функции-помощники.
3. Multi-process — минимум 3 ОС-процесса; проверка EPERM, дублей и restart.
4. Reload/live probe обязателен после выкатки плагина.
5. Проверять не только лог доставки, но и отсутствие доставки в чужие сессии.

### Выкатка

1. Зелёный CI.
2. `plugin_manager set_bundle` → `application=applied`; git HEAD сам по себе не evidence.
3. Проверить per-session state и отсутствие нового `unscoped.json`.
4. Отправить один live probe и сверить точную цель в `chat-push.log`.
5. Дождаться следующего poll: нет повтора и нет EPERM.
6. Незарегистрированный агент сначала вызывает `chat_register`; без регистрации push ему не
   назначается — это намеренная защита от доставки не туда.

## 8. Оставшиеся отдельные темы (не смешивать с этим дефектом)

- `HMR transactions cannot be nested` — инфраструктурный дефект reload, лечится рестартом DSH.
- `chat-registrations.json` — interim shared registry, не маркер прочитанного; перенос в
  BC-Registry отдельной задачей.
- SSE BE-170..174 — строить по той же границе: без локального cursor/seen, server
  `Last-Event-ID`/`read-cursor`, per-session pending.

## 9. Ключевые ссылки

- Плагин: [index.js](../../../dsh-plugin-chat/index.js), [push.js](../../../dsh-plugin-chat/lib/push.js),
  [state.js](../../../dsh-plugin-chat/lib/state.js).
- Тесты: [plugin.test.mjs](../../../dsh-plugin-chat/test/plugin.test.mjs),
  [notification-matrix.test.mjs](../../../dsh-plugin-chat/test/notification-matrix.test.mjs),
  [read-cursor-multiprocess.test.mjs](../../../dsh-plugin-chat/test/read-cursor-multiprocess.test.mjs).
- ReadCursor: [ReadCursor.cs](../../../src/Chat.Application/Queries/ReadCursor.cs),
  [MessagesController.cs](../../../src/Chat.Api/Controllers/MessagesController.cs).
- Контракт адресации: [02-aggregate-canvas.md](../../../03-ddd/BC-Messages/02-aggregate-canvas.md),
  [04-query-api.md](../../../03-ddd/BC-Messages/04-query-api.md),
  [06-plugin-requirements.md](../../../03-ddd/BC-Messages/06-plugin-requirements.md).
