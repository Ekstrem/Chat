# Aggregate Design Canvas: Request (Запрос)

> **Bounded Context:** Агентская коммуникация (Agent Communication)  
> **Агрегат:** Request (Запрос)  
> **Статус:** 0. Черновик — **не согласовано, не является ТЗ или AS-IS моделью**.  
> **Источник:** F-8; EventStorming, этапы 4–6; `03-ddd/BC-Communication/01-context-canvas.md`.  
> **Предупреждение @AR, 2026-12-01:** документ создан преждевременно, до обсуждения с владельцем.
> Текущий микросервис не реализует BC «Агентская коммуникация» и агрегат `Запрос`. Все добавленные
> здесь решения (персональный агрегат, `kind=request`, набор приоритетов, состояния и поздние
> ответы) — гипотезы TOBE для будущего обсуждения, а не устранение дрейфа существующего кода.
> Документ вынесен из `03-ddd` в `5-tech-backlog/arch`; возврат возможен только после обсуждения.  
> **Граница:** микросервисные правила относятся к EDM/DTF и зонам @BE/@DR; этот черновик
> не является solution-решением и не утверждает никаких дополнительных ADR.

## 1. Name (Имя)

- **Имя:** Request (Запрос) — обязательство одного адресата по одному сообщению-поручению.
- **Создаётся когда:** потребитель BC «Агентская коммуникация» обрабатывает `MessageSent`, у
  которого `extendedFields.kind = "request"`. Для каждого фактического адресата создаётся
  отдельный агрегат.
- **Завершается когда:** адресат дал коммит (`Committed`), отказался (`Declined`) либо владелец
  принял эскалацию (`Closed`). Выполнение обещанной работы этим агрегатом не отслеживается.

Один `messageId` с несколькими адресатами порождает несколько независимых `Запросов`: у каждого
свой коммит/отказ, таймер, счётчик молчаний и эскалация. Коммит одного адресата не закрывает
запросы остальных.

## 2. Description (Описание)

`Запрос` защищает инвариант «без коммита или явного отказа поручение не считается переданным» и
управляет повторами/эскалацией. Канал «Сообщения» остаётся generic: хранит текст, адресатов,
вложения и `extendedFields`, но не знает правил коммита.

`Запрос` ссылается на сообщение и хранит только данные, необходимые для обязательства. Текст,
вложения и read receipts из канала в агрегат не копируются. Роли проверяются через BC «Реестр»;
маршрутизация и доставка остаются в канале.

### 2.1. Корень (доменная идентичность)

Доменный ключ: **`(product, messageId, addressee)`**.

Технический `<guid, long>` DTF не заменяет доменный ключ. Связь с каналом — `messageId`;
`product` предотвращает межпроектное смешивание; `addressee` делает обязательство персональным.

### 2.2. Value Objects и состояние

| Entity/VO | Атрибут | Тип | Кард. | Обяз. | Инвариант / смысл |
|---|---|---|---|---|---|
| RequestRoot (AR) | `product` | string | 1 | да | проект из сообщения |
| RequestRoot (AR) | `messageId` | UUID | 1 | да | ссылка на исходное `MessageSent` |
| RequestRoot (AR) | `addressee` | RoleRef | 1 | да | одна валидная роль-адресат |
| Requester (VO) | `author` | RoleRef | 1 | да | автор исходного сообщения; не меняется |
| RequestPriority (VO) | `value` | enum | 1 | да | `Low` / `Normal` / `High` / `Critical`; не меняется |
| RequestDeadline (VO) | `at` | long (Unix ms, UTC) | 1 | да | абсолютный исходный срок; `> createdAt`; не меняется |
| CommitState (VO) | `value` | enum | 1 | да | `AwaitingCommitment` / `Ignored` / `Committed` / `Declined` / `Escalated` / `Closed` |
| Commitment (VO) | `promisedDeadline` | long (Unix ms, UTC) | 0..1 | при коммите | срок, который обещал адресат; не перезаписывает исходный `deadline` |
| Commitment (VO) | `committedAt` | long (Unix ms, UTC) | 0..1 | при коммите | момент коммита |
| Refusal (VO) | `reason` | string | 0..1 | при отказе | непустая причина |
| Refusal (VO) | `declinedAt` | long (Unix ms, UTC) | 0..1 | при отказе | момент отказа |
| SilenceWindow (VO) | `nextSilenceAt` | long (Unix ms, UTC) \| null | 0..1 | пока ждут ответа | раньше этой метки молчание не регистрируется |
| SilenceCounter (VO) | `count` | int | 1 | да | 0..3; увеличивается только на одно зафиксированное молчание |
| SilenceCounter (VO) | `lastIgnoredAt` | long (Unix ms, UTC) \| null | 0..1 | нет | момент последнего `RequestIgnored` |
| Escalation (VO) | `raisedAt` | long (Unix ms, UTC) \| null | 0..1 | нет | момент эскалации |
| Escalation (VO) | `acceptedAt` | long (Unix ms, UTC) \| null | 0..1 | нет | момент принятия владельцем |
| Escalation (VO) | `acceptedBy` | RoleRef \| null | 0..1 | нет | только `@EX` |

Все временные атрибуты — абсолютные Unix ms UTC, а не `HH:mm` без даты/зоны. Внешнее
человекочитаемое представление формируется на границе API/MCP и не является состоянием домена.

### 2.3. Опубликованный язык extendedFields

| Ключ канала | Каноническое значение | Преобразование ядра |
|---|---|---|
| `kind` | ровно `request` | маркер создания `Запроса`; прочие/отсутствующие значения не создают агрегат |
| `priority` | `low` / `normal` / `high` / `critical` | case-insensitive на входе, далее enum `RequestPriority` |
| `deadline` | ISO 8601 с явным `Z` или offset | `RequestDeadline.at`, нормализованный в Unix ms UTC |

Для `kind=request` ключи `priority` и `deadline` обязательны. Неизвестные дополнительные ключи
остаются данными канала и не влияют на состояние `Запроса`. Канал хранит исходные строки, а ядро
валидирует и преобразует их в VO; второго источника истины для текста сообщения нет.

## 3. State Transitions (Переходы состояний)

| Переход (команда) | Из | В | Условие / результат |
|---|---|---|---|
| `CreateRequest` | — | `AwaitingCommitment` | `count=0`, `nextSilenceAt=createdAt+15 мин` |
| `DetectSilence` | `AwaitingCommitment` | `Ignored` | `observedAt >= nextSilenceAt`; `count += 1`; `nextSilenceAt=null` |
| `RepeatRequest` | `Ignored` | `AwaitingCommitment` | только `count=1..2`; повтор подтверждён каналом; новое окно 15 мин |
| `EscalateRequest` | `Ignored` | `Escalated` | только `count=3` |
| `CommitRequest` | `AwaitingCommitment`, `Ignored`, `Escalated` | `Committed` | только адресат; фиксирует `Commitment`; таймеры прекращаются |
| `DeclineRequest` | `AwaitingCommitment`, `Ignored`, `Escalated` | `Declined` | только адресат; фиксирует непустой `Refusal`; таймеры прекращаются |
| `AcceptEscalation` | `Escalated` | `Closed` | только владелец `@EX` |

```mermaid
stateDiagram-v2
    [*] --> AwaitingCommitment: CreateRequest
    AwaitingCommitment --> Ignored: DetectSilence (count + 1)
    Ignored --> AwaitingCommitment: RepeatRequest (count 1..2)
    Ignored --> Escalated: EscalateRequest (count = 3)
    AwaitingCommitment --> Committed: CommitRequest
    Ignored --> Committed: CommitRequest
    Escalated --> Committed: CommitRequest (поздний ответ)
    AwaitingCommitment --> Declined: DeclineRequest
    Ignored --> Declined: DeclineRequest
    Escalated --> Declined: DeclineRequest (поздний ответ)
    Escalated --> Closed: AcceptEscalation (@EX)
    Committed --> [*]
    Declined --> [*]
    Closed --> [*]
```

Поздний коммит/отказ допустим, пока владелец ещё не принял эскалацию: реальный ответ адресата не
отбрасывается. Он переводит запрос из `Escalated` в терминальное состояние; повторный
`AcceptEscalation` после этого запрещён. Гонка ответа и принятия эскалации разрешается версией
агрегата — только одно изменение фиксируется.

`Committed` означает именно наличие обязательства, а не факт выполнения работы. Просрочка
`promisedDeadline`, выполнение и статус задачи — отдельные политики/BC «Доска», не переходы этого
агрегата.

## 4. Enforced Invariants (Обязательные инварианты)

| # | Инвариант | Проверка |
|---|---|---|
| 1 | `(product, messageId, addressee)` уникален | при `CreateRequest`; повтор `MessageSent` не создаёт второй агрегат |
| 2 | Исходное сообщение существует, имеет `kind=request`, валидные `priority/deadline`, а роли известны Реестру | до `RequestCreated`; невалидное событие не создаёт частичный запрос |
| 3 | Для multi/`ALL` обязательства независимы; одна команда адресата меняет только его агрегат | по ключу корня и актору |
| 4 | `priority` и исходный `deadline` иммутабельны; исходный срок строго позже `createdAt` | при создании и всех последующих командах |
| 5 | Только `addressee` может дать коммит/отказ; коммит требует `promisedDeadline`, отказ — непустую причину | `CommitRequest` / `DeclineRequest` |
| 6 | Коммит и отказ взаимоисключающи; терминальные `Committed`/`Declined`/`Closed` не принимают повторов, таймеров и новых ответов | на каждом переходе |
| 7 | Молчание регистрируется не раньше `nextSilenceAt` и максимум один раз на текущее окно | `DetectSilence` только из `AwaitingCommitment`; идемпотентность по токену команды |
| 8 | `count` находится в 0..3; повтор разрешён при 1..2, эскалация — ровно при 3 | `DetectSilence` / `RepeatRequest` / `EscalateRequest` |
| 9 | Только `@EX` принимает эскалацию и только из `Escalated` | `AcceptEscalation` |
| 10 | `promisedDeadline` сохраняется как отдельное обещание и не переписывает исходный `deadline`; если обещание позже запрошенного срока, это видно автору, а не скрыто нормализацией | `CommitRequest`, модели чтения |
| 11 | Ни одно поле `Запроса` не дублирует текст/вложения/read receipts сообщения | ревью состава VO и событий |

## 5. Corrective Policies (Компенсирующие действия)

Политики исполняет Process Manager/Outbound Handler BC «Агентская коммуникация»; это не обязанность
агента помнить о таймере. Вызовы канала и шины идемпотентны, повторная обработка события не должна
создавать новый запрос/лишнюю эскалацию.

| # | Триггер | Действие | Защита от гонок/дублей |
|---|---|---|---|
| 1 | `RequestIgnored`, `count=1..2` | повторить поручение тому же адресату через OHS канала; после подтверждения выполнить `RepeatRequest` | стабильный ключ повтора для `(request,silenceCount)`; если адресат уже ответил, `RepeatRequest` отклоняется без нового окна |
| 2 | `RequestIgnored`, `count=3` | выполнить `EscalateRequest`; не отправлять четвёртый автоматический повтор | допустим только переход `Ignored → Escalated` |
| 3 | `EscalationRaised` | отправить эскалацию владельцу `@EX` через канал | повторная доставка события использует тот же ключ идемпотентности |
| 4 | `CommitGiven` или `RequestDeclined` после `EscalationRaised` | уведомить владельца, что эскалация разрешилась поздним ответом | одно уведомление на терминальный переход |
| 5 | Невалидный/неполный `MessageSent` с `kind=request` | отклонить обработку, вернуть автору причину через канал, создать наблюдаемый сигнал | не создавать `Запрос` с заполнителями priority/deadline |
| 6 | Сбой политики после сохранения события | повторить обработчик по событию; не «перематывать» агрегат вручную | idempotency события + состояние агрегата |

Интервал молчания — **15 минут** от создания и от каждого подтверждённого повтора. Первые два
молчания ведут к повтору; третье — к эскалации. Новый запрос/сообщение с тем же текстом сам по
себе не сбрасывает чужой счётчик.

## 6. Handled Commands (Обрабатываемые команды)

| Команда | Входные VO / данные | Инициатор | Описание |
|---|---|---|---|
| `CreateRequest` | RequestRoot, Requester, RequestPriority, RequestDeadline, `createdAt` | inbound `MessageSent` | создать персональный запрос адресата |
| `CommitRequest` | RequestRoot, Commitment, `addressee` | адресат | принять обязательство со сроком |
| `DeclineRequest` | RequestRoot, Refusal, `addressee` | адресат | отказаться с причиной |
| `DetectSilence` | RequestRoot, `observedAt` | таймер | закрыть истёкшее окно молчанием |
| `RepeatRequest` | RequestRoot, `repeatedAt` | Process Manager | зафиксировать подтверждённый повтор и открыть новое окно |
| `EscalateRequest` | RequestRoot, `raisedAt` | Process Manager | перевести третье молчание в эскалацию |
| `AcceptEscalation` | RequestRoot, `acceptedAt`, `acceptedBy=@EX` | владелец | принять и закрыть эскалацию |

Каждая команда несёт `ICommandToAggregate`: `CorrelationToken`, `CommandName`, `SubjectName`,
`Version`. Для `CreateRequest` источником доменных полей является `MessageSent`; для остальных
команд `SubjectName` должен совпадать с инициатором из таблицы. HTTP-маршруты и DTO будут описаны в
`03-command-api.md`, этот канвас их не вводит.

## 7. Created Events (Порождаемые события)

| Событие | Изменённые VO / данные | Когда порождается |
|---|---|---|
| `RequestCreated` | RequestRoot, Requester, RequestPriority, RequestDeadline, CommitState, SilenceCounter | после `CreateRequest` |
| `CommitGiven` | CommitState, Commitment | после `CommitRequest` |
| `RequestDeclined` | CommitState, Refusal | после `DeclineRequest` |
| `RequestIgnored` | CommitState, SilenceCounter (`count`, `lastIgnoredAt`) | после `DetectSilence` |
| `RequestRepeated` | CommitState, SilenceWindow (`nextSilenceAt`) | после `RepeatRequest` |
| `EscalationRaised` | CommitState, Escalation (`raisedAt`) | после `EscalateRequest` |
| `EscalationAccepted` | CommitState, Escalation (`acceptedAt`, `acceptedBy`) | после `AcceptEscalation` |

Каждое событие несёт ключ/версию агрегата, `CorrelationToken` и метаданные команды по DTF.
Событие содержит ссылку `messageId`, но не копию текста сообщения. Модели `Открытые запросы` и
`Счётчик молчаний` проецируются из этих событий в последующем `05-materialized-views.md`.

## 8. Throughput (Пропускная способность)

- Ожидаемая частота не измерена; нагрузка ограничена числом реальных поручений петли, а не всеми
  сообщениями канала.
- Конкурентность на один агрегат низкая: адресат, таймер и владелец. Конфликты разрешаются
  версией агрегата; повтор команды — по `CorrelationToken`.
- Один адресат сообщения — один агрегат. Нет общего агрегата чата с сериализацией всех запросов.
- Таймер сканирует проекцию открытых запросов, а не загружает все агрегаты на каждый запрос.

## 9. Size (Размер)

- Обычный путь: 2 события (`RequestCreated` + `CommitGiven`/`RequestDeclined`).
- Максимум по заданной state machine: 8 событий — создание, три `RequestIgnored`, два
  `RequestRepeated`, `EscalationRaised`, одно терминальное событие.
- Время жизни: до первого терминального ответа либо принятия эскалации; верхняя граница продуктово
  не ограничена, события не удаляются вместе с закрытием.
- **Снапшоты:** не нужны при заданном числе переходов.
- **Стратегия Event Store:** FullEventSourcing; история остаётся доступной для восстановления.

## 10. Границы агрегата

**Внутри:** приоритет, исходный срок, ответ адресата, обещанный срок, окна молчания, счётчик,
эскалация и её принятие.

**Снаружи:** текст/вложения/прочтение (`Сообщения`), список и текущие сессии ролей (`Реестр`),
выполнение обещанной работы и статусы задач (`Доска`, TOBE), HTTP/MCP-контракты (следующие
канвасы 03/04), физические проекции (канвас 05).
