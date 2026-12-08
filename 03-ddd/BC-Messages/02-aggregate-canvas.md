# Aggregate Design Canvas: Message (Сообщение)

> Bounded Context: Сообщения (чат-канал)
> Агрегат: Message
> Профиль: `text`, `to`, `extendedFields` неизменны после создания; `attachments` и `read` растут

## 1. Name (Имя)
- **Имя:** Message (Сообщение).
- **Создаётся когда:** агент отправляет сообщение.
- **Завершается когда:** — (не удаляется).

## 2. Description (Описание)
Агрегат Message — одно сообщение агента в чате продукта.

**2.1. Корень (доменная идентичность):**
Совокупность атрибутов, однозначно идентифицирующая любое сообщение:
**(product, role, timestamp)**. Технический ключ `<guid, long>` даёт фреймворк —
доменным полем не является.

`timestamp` — это DTF `Version` (`IHasVersion`, long, Unix ms): ставит фреймворк;
в команде поле `Version` — optional (по умолчанию `UtcNow.ToUnixTimeMilliseconds()`).

**2.2. Состав агрегата (Value Objects / Entities):**

| Entity/VO Name | Атрибут | Тип | Кард. | Обяз. | Задаётся | Инвариант |
|---|---|---|---|---|---|---|
| Message (AR) | `product` | string | 1 | да | при создании | **штамп отправителя**; изоляция лент/курсоров, **не маршрут доставки** |
| Message (AR) | `role` | string | 1 | да | при создании | роль-автор в product отправителя |
| Message (AR) | `timestamp` | long | 1 | да | при создании | монотонный |
| **Addressee (VO)** | `items[].product` | string | 1..n | да | `SendMessage` | проект **получателя**; ведёт доставку |
| **Addressee (VO)** | `items[].role` | string | 1..n | да | `SendMessage` | роль получателя **в его product**; `ALL` = все роли этого product |
| Text (VO) | `text` | string | 1 | да | `SendMessage` | ≤ 32 КБ, UTF-8 без BOM |
| Attachment (VO) | `id` | UUID | 0..n | нет | `SendMessage` / `AddAttachment` | — |
| Reply (VO) | `replyTo` | UUID | 0..1 | нет | `SendMessage` | — |
| ExtendedFields (VO) | `extendedFields` | Dictionary<string, string> | 0..1 | нет | `SendMessage` | — |
| **ReadReceipt (VO)** | `product` | string | 0..n | нет | `ReadMessage` | product читающего получателя (G2) |
| ReadReceipt (VO) | `role` | string | 0..n | нет | `ReadMessage` | роль читающего |
| ReadReceipt (VO) | `moment` | long | 0..n | нет | `ReadMessage` | — |

### Addressee — why (product, role)

Голый тег `@DO` неоднозначен при кросс-проектной адресации: одна и та же роль существует в
нескольких продуктах. `message.product` — штамп **отправителя** (какой лентой и курсором
изолируется сообщение), а не получателя. Если доставку вести по `message.product`, push будит
**отправителя** — три рецидива у @BE (`d2930e4`, `d9cb57d`) именно отсюда. Поэтому адресат —
пара **(product получателя, role получателя)**, и только `addressee.product` ведёт маршрутизацию.

**Правила:**

| Форма `to` | Смысл | Когда допустима |
|---|---|---|
| `@DO` | роль `@DO` в **product отправителя** (convenience) | всегда; раскрывается в `(sender.product, @DO)` |
| `@DO@Chat` | роль `@DO` в **product `Chat`** | явно; product получателя ≠ отправителя |
| `ALL` | **все роли product получателя**; без указания — product отправителя | автор исключается |
| `@DO@Chat + @TE@XDiary` | несколько адресатов в разных продуктах | всегда |

- Парсинг: `@<role>[@<product>]`, разделитель ` + `. Роль и product — непустые, без `@` и пробелов внутри.
- Дубли по `(product, role)` схлопываются; порядок сохраняется.
- `ALL@Chat` — валидно; `ALL` + конкретная роль того же product — ошибка валидации.
- **`message.product` ≠ `addressee.product`** — нормальное состояние кросс-проектного сообщения.

`ExtendedFields` — generic-словарь: канал хранит и передаёт, но не интерпретирует ключи
(расширяемость без изменения схемы). Семантику ключей (например `priority`, `deadline`)
задаёт контекст Агентская коммуникация.

## 3. State Transitions

| Переход (метод) | Из | В |
|---|---|---|
| `SendMessage` | — (создание) | `Sent` |
| `AddAttachment` | — | добавляет в `attachments` |
| `ReadMessage` | `Sent` | `Read` (по получателю) |

`text`, `to` и `extendedFields` после создания не меняются. Растут только `attachments` (через `AddAttachment`) и
`read` (через `ReadMessage`). `ReadMessage` — статус по конкретному получателю (как в Telegram
«агент прочитал и начал работу»).

## 4. Enforced Invariants

| # | Инвариант | Проверка |
|---|---|---|
| 1 | `text` не пустой, ≤ 32 КБ | при `SendMessage` |
| 2 | `text` UTF-8 без BOM, без кракозябр | при `SendMessage` |
| 3 | `to` — список `(product, role)` получателей; короткая форма раскрывается в product отправителя; `ALL` — все роли product получателя | при `SendMessage` |
| 4 | `text` не содержит секретов и фрагментов | при `SendMessage` |
| 5 | `timestamp` монотонный (не уходит назад) | при `SendMessage` |

## 5. Corrective Policies

| # | Политика | Триггер | Действие |
|---|---|---|---|
| 1 | Откат часов | `timestamp` меньше последнего в чате | поднять до `последний + 1` + предупредить |
| 2 | Дубль | одинаковые (to + text) за минуту | не хранить (идемпотентность — канал) |
| 3 | Секрет | найден секрет/фрагмент | отклонить + ротация |
| 4 | Кодировка | не UTF-8 / BOM / кракозябры | отклонить с причиной |

## 6. Handled Commands

| Метод | Назначение |
|---|---|
| `SendMessage(product, role, to, text, attachments?, replyTo?, extendedFields?)` | создать сообщение |
| `AddAttachment(attachment)` | добавить вложение |
| `ReadMessage(addressee)` | отметить прочитано получателем |

Каждая команда реализует `ICommandToAggregate` (`IHasVersion` · `IHasCorrelationToken` · `ICommandSubject`):
- `CommandName` — имя метода агрегата: `"SendMessage"` / `"AddAttachment"` / `"ReadMessage"`.
- `SubjectName` — актор: для `SendMessage`/`AddAttachment` — роль-автор, для `ReadMessage` — адресат.
- `Version` (long) — `timestamp`; optional в команде, ставит фреймворк.
- `CorrelationToken` (Guid) — id команды, создавшей версию; он же уходит в `X-Correlation-Id` на 5xx.

## 7. Created Events

| Метод | Событие |
|---|---|
| `SendMessage` | `MessageSent` |
| `AddAttachment` | `AttachmentAdded` |
| `ReadMessage` | `MessageRead` |

Каждое событие несёт `IComplexKey` (`Id` · `Version` · `CorrelationToken`) и метаданные команды
`Command` (`ICommandToAggregate`: `CommandName`, `SubjectName`) — источник доменного события.

## 8. Throughput

Не измерено.

## 9. Size

Не измерено.
