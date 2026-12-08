# AS-IS аудит: Docs/Discovery, канвасы BC-Messages и код Chat MS

> **Дата:** 2026-12-01  
> **Автор:** @AR  
> **Характер:** наблюдение AS-IS; документ **не меняет канон и не вводит новый TOBE-дизайн**.  
> **Размещение:** материалы для @BE/@DR, **не solution architecture**. Внутренние решения Chat MS
> принимаются по EDM/DTF без отдельных ADR @AR; документ вынесен из `04-architecture` в backlog.  
> **Основной снимок исходного кода:** `ea7ea1d3273461dbf2200d4f2de7b8a504175ef8` (`ea7ea1d`).  
> **Контрольный HEAD при завершении:** `0222a3a`; промежуточный `479bf05` менял только
> `PostgresHarness`, а `0222a3a` добавляет PostgreSQL service в CI. Выводы о домене/контрактах
> этими изменениями не затронуты.  
> **Live:** последний письменный smoke-отчёт @TE + зафиксированный коммитом `dca9314` откат prod
> на `daba0dd`; новый live-прогон в рамках аудита не выполнялся.

## 1. Краткий результат

1. `Docs/Discovery` — **исторический комплект другого домена**: чат поддержки
   «абонент–бот–оператор». Он не описывает текущий чат петли и не должен быть каноном BC-Messages.
2. Текущий код реализует один агрегат **`Message`** и три команды канала. Агрегатов `Запрос`,
   `Проект`, `Роль` и BC «Доска» в коде нет.
3. Дрейф есть, но он неоднороден:
   - устаревшие документы;
   - расхождения контракта и реализации;
   - осознанные изменения поведения, не отражённые в канвасах 01–05;
   - внутренние противоречия требований, которые нельзя устранять без владельца;
   - дефекты/пробелы реализации и тестов.
4. Несогласованная ревизия `Запроса` отменена: `01-context-canvas.md` и индекс восстановлены,
   наработка вынесена в `5-tech-backlog/arch/request-aggregate-draft-2026-12-01.md` как явный
   черновик, не ТЗ.

## 2. Что такое Docs/Discovery

### 2.1. Происхождение

| Факт | Доказательство |
|---|---|
| Комплект из пяти канвасов создан 2026-03-15 | коммит `379420d` (`Discovery`) |
| Домен — обращения клиентов в поддержку | `03-ddd/_legacy/customer-support-discovery/1-bounded-context-canvas.md`: Subscriber/Operator/Bot/Session |
| Корень старой модели — `UserId + SessionId` | `03-ddd/_legacy/customer-support-discovery/2-aggregate-design-canvas.md` |
| Старые команды — `SubscriberRequestQuestion`, `OperatorDequeueRequest`, `SessionEndingByTrigger` | `03-ddd/_legacy/customer-support-discovery/3-command-api.md` |
| Старые проекции — `chat_sessions`, `chat_queue`, `chat_messages`, `chat_stats` | `03-ddd/_legacy/customer-support-discovery/5-materialized-views.md` |
| Текущий `Message` реализован отдельно 2026-11-19 | коммит `f24f51c` |
| Этот коммит удалил классы старого домена | `f24f51c`: удалены `ChatController`, `SubscriberRequestQuestionCommand`, `ChatRoot`, старые проекторы и др. |
| Идентификаторов старого домена в текущем `src/*.cs` нет | поиск `SubscriberRequestQuestion`, `OperatorDequeueRequest`, `ChatSessionCreated` — 0 совпадений |

### 2.2. Вывод о размещении

**Не переносить эти файлы в `03-ddd/BC-Messages`:** это создало бы ложную историю текущей модели.
2026-12-01 комплект перенесён целиком и без содержательных изменений в
`03-ddd/_legacy/customer-support-discovery/`. README архива прямо запрещает использовать его как
ТЗ; на прежнем месте `Docs/Discovery/README.md` оставлен указатель. ОС ролей дополнительно
проверит наличие неизвестных аудиту потребителей, но не делает старый домен действующим.

Активных кодовых и deploy-ссылок на старый комплект не найдено; @DO подтвердил, что при деплое
он не использовался. Навигация сохранена через `Docs/Discovery/README.md`. Общая ссылка на `Docs/`
в корневом README не ссылается непосредственно на отдельные файлы Discovery.

## 3. Фактическая модель кода (AS-IS)

### 3.1. Домен

| Элемент | Фактическая реализация |
|---|---|
| Bounded Context | `IChat`, `ContextName = "Chat"`; комментарии называют его «Сообщения» |
| Агрегат | `Aggregate`, контракт `IChatAggregate`; доменное имя — `Message` |
| Доменный корень | `MessageRoot(product, role, timestamp)` |
| Техническая идентичность | `Id: Guid`, `Version: long`; Event Store PK `(Id, Version)` |
| VO/состояние | `Text`, `Addressee.To[]`, `Attachments[]`, `ReplyTo`, `ExtendedFields`, `ReadReceipts[]` |
| Команды | `SendMessage`, `AddAttachment`, `ReadMessage` |
| События | фактически различаются по `CommandName`; VO сериализуются через `IValueObjectSerializer` |
| Хранение | FullEventSourcing; durable-подписчик сохраняет событие до завершения `completion` |
| Query | `ReadInbox`, `Recent`, `Search`, `LastTimestamp` поверх Read Store |
| Read Store | `messages`, `inbox`, `last_read` |

### 3.2. HTTP-контракт кода

| Операция | Маршрут | Фактические входные данные |
|---|---|---|
| Send | `POST /messages/send` | body: `product`, `role`, `to`, `text`, `attachments?`, `replyTo?`, `extendedFields?`, `correlationToken?` |
| Add attachment | `POST /messages/{id}/attachments` | route `id`; body `attachmentId`, `role`, `correlationToken?` |
| Read | `POST /messages/{id}/read` | route `id`; body `addressee`, `correlationToken?` |
| Inbox | `GET /messages/inbox` | query `role`, `product?`; GET автоматически двигает курсор |
| Recent | `GET /messages/recent` | query `since`, `limit`, `product?` |
| Search | `GET /messages/search` | query `text?`, `to?`, `from?`, `product?`, `limit` |
| Last timestamp | `GET /messages/last-timestamp` | — |

`CommandName` и `SubjectName` создаются сервером через `CommandToAggregate.Commit`; `Version` по
умолчанию назначается из `UtcNow`. HTTP DTO не принимает `CommandName`, `SubjectName`, `Version`.

### 3.3. Осознанные позднейшие изменения

- `c38dfe7` ввёл двойную модель потребления, pointer-нотификации и общий серверный курсор.
- `048fb04` адаптировал тесты под автоматический сдвиг курсора.
- `2f1a99f` изменил настройку Npgsql/JSONB в HEAD.
- `ea7ea1d` добавил регрессии JSONB на реальном PostgreSQL; `479bf05` затем исправил настройку
  `EnableDynamicJson` в их harness; `0222a3a` добавил `postgres:16` service в CI. Факт зелёного
  прогона в этом аудите не заявляется.
- `dca9314` откатил prod на `daba0dd` до зелёного smoke. HEAD и prod — разные состояния.

## 4. Матрица дрейфа и противоречий

Классификация:

- **DOC** — надо исправить/архивировать документ после подтверждения;
- **CODE** — код не соответствует уже записанному канону;
- **MODEL** — противоречат сами требования/канвасы, нужно обсуждение владельца;
- **TEST/LIVE** — недостаточно доказательства поведения;
- **INTENTIONAL** — код содержит явное намерение, но модель не синхронизирована.

| ID | Уровень | Подтверждённое расхождение | Доказательства | Класс / следующий шаг |
|---|---|---|---|---|
| MD-01 | Высокий | Discovery описывал удалённый домен поддержки в расположении текущего discovery | §2; `f24f51c` | **DOC — исправлено в аудите**: комплект изолирован в `_legacy`; ОС проверит оставшиеся потребности в ссылках |
| MD-02 | Средний | Канвас называет `product/role/addressee` контекстом, код принимает их в body; `role` для AddAttachment в канвасе отдельно не описан | `03-command-api.md` §§Request; `MessagesController.cs:101-150` | **DOC**: сначала подтвердить фактический публичный контракт, затем синхронизировать |
| MD-03 | Средний | `CorrelationToken` в канвасе required, HTTP делает его optional и подменяет новым GUID; `Version/CommandName/SubjectName` в HTTP отсутствуют | `MessagesController.cs:21-32,105`; `SendMessage.cs:30` | **EDM/@BE/@DR**: микросервисный контракт не решается на уровне solution architecture |
| MD-04 | Высокий | Идемпотентности команды нет: каждый Send получает новый Id; уникальности по токену или доменному корню нет | `SendMessage.cs:28-48`; `InitialEventStore.cs:20-32,55` | **EDM/@BE/@DR**: F-7/N-2/N-5; применять нормы edm-skill без отдельного solution-ADR |
| MD-05 | Средний | Q1: канвас 404, код и API-тест закрепляют 400 | `MessagesController.cs:97-98`; `MessagesApiTests.cs:81-92` | **ЗАКРЫТ** на `741f1a9` (подтверждено @TE live, smoke R1/R2 зелёный): код приведён к канону 404 |
| MD-06 | Средний | Q2: канвас объявляет 401, реализация и клиенты не имеют auth | `03-command-api.md`; `MessagesController.cs` | **EDM/@BE/@DO/@DR**: синхронизировать внутри микросервисного контура; solution-ADR не создавать |
| MD-07 | Средний | Q3: канвас обещает строку 4xx, код и тесты используют `ChatOperationResult` | `ChatOperationResult.cs`; `MessagesApiTests.cs:45-63` | **EDM/@BE/@DR**: выбрать соответствие кода и контракта по нормам EDM; solution-ADR не создавать |
| MD-08 | Высокий | Монотонность не реализована: `UtcNow` или клиентский `Version` принимаются без сравнения с последней меткой; откат/совпадение ms не обнаруживаются | `Aggregate.cs:169-172`; тест проверяет только явное присвоение Version | **CODE/TEST**: F-5/F-6/N-2; возможны PK-конфликт `(Id,Version)` или пропуск проекции |
| MD-09 | Средний | Обязательные `product/role` не проверяются на непустоту | `MessageRoot.cs:16-24`; валидаторы только Text/Addressee/New/Secret | **CODE/TEST**: добавить негативные проверки по существующему составу корня |
| MD-10 | Высокий | GET Inbox пишет `last_read` напрямую, а 05 разрешает запись только через `MessageRead`; теперь два пути записи | `ReadInbox.cs:54-70`; `MessageEventProjector.cs:139-168`; `05-materialized-views.md:49-53` | **INTENTIONAL/MODEL**: поведение введено `c38dfe7`; канвасы 04/05 не обновлены |
| MD-11 | Высокий | Auto-cursor скрывает сообщение, но не создаёт `ReadReceipt` и не выставляет `inbox.ReadAt`; явный `ReadMessage` создаёт другое состояние прочтения | `ReadInbox.cs:54-87`; `MessageEventHandler.cs:164-198` | **MODEL/CODE**: согласовать единое значение «Прочитано» и затем синхронизировать модель/код |
| MD-12 | Высокий | Курсор один на `role`, а выборка может быть отфильтрована по `product`. Чтение более нового продукта первым скроет старое непрочитанное сообщение другого продукта | `ReadInbox.cs:36-48,56-70`; `LastReadReadModel.cs` | **MODEL/TEST**: осознанный глобальный курсор подтверждён тестом только для чтения без фильтра; сценарий filtered-first не покрыт |
| MD-13 | Высокий | Multi разворачивается в строки inbox, `ALL` остаётся одной литеральной строкой `Role=ALL`; роли не получают broadcast в своих inbox | `MessageAddressee.cs:37-56`; `MessageEventHandler.cs:129-161` | **CODE/MODEL/TEST**: F-2; тест `MessageProjectionTests.cs:100-121` закрепляет одну строку ALL, но не доставку всем |
| MD-14 | Средний | R-6 требует поиск по метке/адресату/тексту; Search имеет text/to/from/product, но не timestamp | `REQUIREMENTS.md` R-6; `Search.cs:11-16` | **DOC/CODE**: сначала уточнить канонический критерий поиска, затем контракт/реализацию |
| MD-15 | Средний | MV кода содержат поля, отсутствующие в 05: `messages.Version`, `inbox.Id/Product/From/Text`, `last_read.Id`; Response DTO также расширились product/cursor/wrappers | `MessageReadModel.cs`; `InboxRowReadModel.cs`; `MessageViews.cs`; `05-materialized-views.md` | **DOC**: актуализировать канвасы после ОС, не удаляя осознанные поля |
| MD-16 | Высокий | Middleware 5xx берёт request header или случайный GUID, а не обязательно `CorrelationToken` из body; исключение не логируется в этом middleware | `Program.cs:106-125`; `MessagesController.cs:105,133,146` | **CODE/LIVE**: trace_rule требует тот же токен, что в логе; наличие заголовка само по себе недостаточно |
| MD-17 | Высокий | Проектор сначала обновляет `messages`, затем отдельные MV. При сбое повтор события может выйти по `existing.Version >= version`, не восстановив недостающие inbox/last_read; ошибка только логируется | `MessageEventHandler.cs:55-89`; `MessageEventProjector.cs:38-56` | **CODE/TEST**: риск N-6/N-10; нужен failure/retry-тест, не только повтор после полного успеха |
| MD-18 | Средний | Инвариант секретов в коде сознательно ограничен GitHub/SSH/AWS/JWT; `token=…`/`пароль=…` не считаются секретом, а канвас сформулирован шире | `SecretFreeSpecification.cs:10-14,23-41`; `9452e99` | **INTENTIONAL**: Q4 остаётся в зоне @BE; @AR не меняет паттерны этим аудитом |
| MD-19 | Низкий | README старого push-моста говорит, что push/MCP не делят курсор, а 06 и код требуют общий курсор | `dsh-plugin-chat/README.md:50-52`; `06-plugin-requirements.md:38-74` | **DOC**: владелец документа плагина должен синхронизировать описание |
| MD-20 | Средний | MCP `chat_send` не принимает `extendedFields` и `correlationToken`, хотя HTTP канал поддерживает первое, а модель требует второе; текстовая подпись всё ещё ограничивает одну строку | `dsh-plugin-chat/index.js:78-110`; F-1/F-11; `03-command-api.md` | **DOC/INTEGRATION**: собрать требования @BE/@LM/@EX; не менять MCP-контракт этим аудитом |
| MD-21 | Средний | Канвас называет события `MessageSent/AttachmentAdded/MessageRead`; код не создаёт таких имён/типов, а проекторы различают события по `CommandName = SendMessage/AddAttachment/ReadMessage` | `02-aggregate-canvas.md` §7; `DomainEventEntryFactory.cs:25-35`; `MessageEventHandler.cs:55-78` | **MODEL/DR**: подтвердить допустимый DTF-маппинг CommandName ↔ доменное событие и записать его однозначно |
| MD-22 | Средний | Модель называет BC `Messages`, а DTF `ContextName` и маркерный интерфейс остаются `Chat/IChat` | `IChat.cs:5-19`; `README.md` «Контексты» | **DOC/MODEL**: определить, это имя сервиса или Published Language; до решения не переименовывать |
| MD-23 | Высокий | Внутри модели конфликтуют минутная метка/`+1 мин` (01) и Unix ms/`+1 ms` (02); дедуп в 01 — `(timestamp,to,text)`, в 02 — `(to,text)` за минуту | `01-context-canvas.md:35-43`; `02-aggregate-canvas.md:20-21,68-69` | **MODEL**: нужен единый выбор владельца; код при этом не реализует ни одну из политик |
| MD-24 | Средний | `RebuildEquivalenceTests` повторно вызывает incremental `Handler`, а не настоящий `MessageEventProjector`; сравниваются только количества строк | `RebuildEquivalenceTests.cs:20-45`; `MessageEventProjector.cs` | **TEST**: тест не доказывает заявленный incremental == rebuild и полноту полей |

## 5. Что именно подтверждают тесты — и чего они не доказывают

| Тест | Что подтверждает | Ограничение |
|---|---|---|
| `MessagesApiTests.Read_of_unknown_message_returns_400` | текущий код намеренно ожидает 400 | противоречит канвасу 404; тест не является источником канона |
| `SendMessage_When_ValidAddressees_Should_Accept("ALL")` | синтаксис ALL принимается | не доказывает доставку всем ролям |
| `Repeated_projection...("ALL")` | повтор события не создаёт вторую литеральную строку ALL | не проверяет inbox каждой роли |
| `CrossProjectMessageApiTests.Inbox_Returns_Product...` | общий курсор после чтения обоих продуктов без фильтра | не покрывает filtered-first и более старое сообщение другого продукта |
| `RebuildEquivalenceTests` | повторный incremental прогон сохраняет количество строк | не вызывает настоящий rebuild-проектор, не сравнивает полное содержимое и не моделирует частичный сбой |
| `ChatApiFactory` | позволяет быстро проверять HTTP/DTO | `NullEventStoreRepository` и `NullAnemicModelRepository` не доказывают работу реального ES/PostgreSQL или live |
| `Repeated_projection_of_same_event_is_idempotent` | повтор полного успешного события не дублирует строки | не доказывает идемпотентность HTTP-команды и recovery после частичной записи |
| `JsonbRegressionTests` (`ea7ea1d`) | предназначен проверять JSONB на реальном PostgreSQL | факт зелёного прогона должен подтвердить @BE/@TE; аудит не выдаёт наличие файла за PASS |

### Live-статус, который нельзя перепутать с HEAD

- **D1 Search by to:** в HEAD есть новые изменения и PostgreSQL-регрессии; последний live-отчёт
  красный, prod откачен. Требуется dev → smoke `rc=0` → prod по AGENTS.md.
- **D2 X-Correlation-Id:** middleware в HEAD есть; последний live-отчёт красный. Дополнительно
  MD-16 показывает, что одного наличия header недостаточно для соответствия trace_rule.
- **D3 ReplyTo:** оба проектора читают `Reply`; последний повторный live-отчёт — PASS.
- **Q1:** код и live возвращают 400; канвас — 404.
- **Q4:** текущий код содержит узкий набор высокоуверенных паттернов; старый live-кейс с
  `token=abc123 пароль=notreal` этим набором сознательно не отклоняется.

## 6. Обратная связь ролей

Запрос отправлен @BE/@DO/@TE/@PO/@TL/@DR/@LM сообщением
`fcfe380f-782f-4167-803d-94f47c60824e`. Запрошены: назначение Discovery, известный/осознанный
дрейф, уже озвученные владельцем требования и доказательства.

| Роль | Ответ | Учтённые требования / уточнения |
|---|---|---|
| @BE | ожидается | — |
| @DO | **получен**, `7e5c3722-a182-4b1f-8975-68020ac69b7b` | Discovery при деплое не использовался; владелец озвучил tailnet+TLS «как в XDiary», `xdiary-pg`, BudgetCqrs, dev→prod. Требований по multi/ALL, монотонности, CorrelationToken, extendedFields @DO не озвучивалось. Источник auto-cursor как требования не подтверждён. D1 зафиксирован как D-01; product:null и адаптация тестов к auto-cursor отмечены |
| @TE | **получен**, `8de67b2a-e552-4d8c-85ee-7acaacbf5826` | Базис — REQUIREMENTS F/N/R; CorrelationToken/идемпотентность — зона @BE/@DR по `096703cc`. Live-статус: Q1 (404) закрыт на `741f1a9`, smoke R1/R2 зелёный; D3 replyTo и inbox.product:null закрыты тем же коммитом. Остаются документные расхождения: 401 в канвасе без auth (→ ADR-002, принято), тело 4xx «строка» vs ChatOperationResult (→ EDM-контракт @BE/@DR), schema-tests.md файловой эпохи (v2-драфт у @TE) |
| @PO | ожидается | — |
| @TL | ожидается | — |
| @DR | **получен**, `1be6013b-e7ec-4d87-bb0a-f6eb6a1e67de` | Legacy Discovery в реализации/трансляции не используется. Дополнительных требований владельца по multi/ALL, auto-cursor, CorrelationToken, монотонности, секретам и extendedFields не озвучивалось. Прямое задание — edm-net→edm-go с неизменными доменом/HTTP/PostgreSQL; parity-расхождения не выбираются самостоятельно |
| @LM | ожидается | — |

### Уже документированная ОС (историческая, не ответ на текущий запрос)

| Источник/роль | Подтверждённое требование или факт |
|---|---|
| @DO + @TE + @LM, `LoopMaker/retro/drafts/D-01-defect-chat-db-mapping.md` | JSONB/NULL-дефекты требуют реального PostgreSQL; причина — разница InMemory и Npgsql, а также prod без предварительного зелёного dev smoke |
| Владелец, там же, мера 8 | Принята норма: маппинги/миграции только с реальным PostgreSQL; prod только после dev smoke `rc=0`; post-deploy round-trip и откат при падении |
| @LM, `dsh-plugin-chat-delivery/README.md`, решение `2a447907` | @DO/@TE временно освобождены от throttle на период live-приёмки |
| @BE, коммит `359c69f` и ссылка `bc5acf7e` | Текст сообщения в MCP-выдаче не должен обрезаться по старому локальному лимиту |
| @TE, `9-tests/smoke-report.md` | Q1–Q5 и фактические live-расхождения; отчёт ограничен указанным временем/образом |

Дополнительный наблюдаемый факт вместо выдумывания ОС: @BE продолжает менять HEAD — после
`2f1a99f` появился `ea7ea1d` с PostgreSQL-регрессиями. Это фиксируется как commit evidence, но не
подменяет персональный ответ роли.

## 7. Безопасный порядок устранения дрейфа

1. Получить ОС ролей и зафиксировать уже озвученные владельцем требования.
2. Legacy Discovery уже изолирован; по ОС ролей проверить, не нужны ли дополнительные ссылки или
   исторические пояснения.
3. Отделить solution-архитектуру от микросервисной реализации:
   - @BE/@DR: Q1–Q5 и внутренние контракты по edm-skill/DTF, без solution-ADR;
   - владелец и @AR: только межсистемная семантика общего курсора, `Прочитано`, `ALL` и границы
     канала, если она останется неоднозначной после ОС;
   - @TE: негативные/конкурентные/recovery/PostgreSQL/dev-live проверки.
4. Только после этого @AR меняет канонические 01–05; никакого нового `Запроса` до отдельного
   обсуждения.
5. Любые изменения БД — с реальным PostgreSQL; prod — только после dev smoke `rc=0` и обязательного
   post-deploy round-trip с откатом при падении.

## 8. Границы аудита

- Код читался статически; `dotnet test`, нагрузка, рестарт и live-запросы @AR не выполнялись.
- Не доказывается, что последний HEAD задеплоен или зелёный.
- Не предлагается новый домен `Запрос` и не выбираются новые значения priority/deadline.
- Q4 не решался архитектором; зафиксирован только фактический код и граница ответственности.
