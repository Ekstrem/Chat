# Command API: Сообщения (Messages)

> Команды → методы агрегата → события. Конвенция EDM/DF — **только POST**.
> Каждая команда — именованный интерфейс `ICommandToAggregate` (DigiTFactory.Libraries, `SeedWorks/Characteristics`): в запросе передаются **метаданные команды** + доменное тело.
> Правила: `request_rule` (обязательные поля + типы), `trace_rule` (X-Correlation-Id на 5xx), `error_body_rule` (тело ошибки 4xx — строка).

## Метаданные команды (ICommandToAggregate)

`ICommandToAggregate : IHasVersion, IHasCorrelationToken, ICommandSubject`. Метаданные есть у **каждой** команды:

| Поле | Тип | Обязательность | Смысл (из интерфейса) |
|---|---|---|---|
| `CorrelationToken` | Guid | required | «маркер корреляции» — идентификатор команды, создавшей новую версию |
| `CommandName` | string | required | «имя метода агрегата, который вызывает команда» |
| `SubjectName` | string | required | «имя инициировавшего событие» — субъект бизнес-операции (мапится на `NameLastModification`) |
| `Version` | long | **optional** | «дата создания версии» (Unix ms); без него фреймворк ставит текущее время — он же `CommandVersion` (параметр конструктора `commandVersion`) |

## Команды

| Команда | `CommandName` | Метод агрегата | Событие |
|---|---|---|---|
| `SendMessage` | `"SendMessage"` | `SendMessage(product, role, to, text, attachments?, replyTo?, extendedFields?)` | `MessageSent` |
| `AddAttachment` | `"AddAttachment"` | `AddAttachment(attachment)` | `AttachmentAdded` |
| `ReadMessage` | `"ReadMessage"` | `ReadMessage(addressee)` | `MessageRead` |

## SendMessage

`Messages.SendMessage` → `SendMessage(product, role, to, text, attachments?, replyTo?, extendedFields?)` → `MessageSent`

### Request (доменное тело)

| Поле | Тип | Обязательность | Источник |
|---|---|---|---|
| `product` | string | **required** | тело — **штамп отправителя** (изоляция лент/курсоров); не маршрут доставки |
| `role` | string | **required** | тело — роль-автор в product отправителя |
| `to` | string | required | тело — адресаты `@role[@product]` через ` + ` (см. ниже); **доставку ведёт `addressee.product`** |
| `text` | string | required | тело |
| `attachments` | UUID[] | optional | тело |
| `replyTo` | UUID | optional | тело |
| `extendedFields` | Dictionary<string, string> | optional | тело |

### Формат `to` — явная адресация

| Запись | Раскрывается в | Смысл |
|---|---|---|
| `@DO` | `(sender.product, @DO)` | роль `@DO` в **product отправителя** — convenience, без двусмысленности |
| `@DO@Chat` | `(Chat, @DO)` | роль `@DO` в **product получателя** `Chat` |
| `ALL` | `ALL` в `sender.product` | все роли product отправителя, кроме автора |
| `ALL@XDiary` | `ALL` в `XDiary` | все роли product `XDiary`, кроме автора |
| `@DO@Chat + @TE@XDiary` | два адресата | разные продукты в одном сообщении |

**Валидация (400):** роль или product пусты; `@` внутри имени; `ALL` вместе с конкретной ролью
того же product; невалидный токен. **Дубли** по `(product, role)` схлопываются, порядок сохраняется.

**Ключевое разделение:** `message.product` (штамп отправителя) **≠** `addressee.product`
(маршрут доставки). Кросс-проектное сообщение `XDiary → @LM@Chat` лежит в ленте `XDiary`,
но будит и читается в `Chat`. Routing по `message.product` будит отправителя — поэтому запрещён.

Метаданные `ICommandToAggregate`: `CorrelationToken` (Guid, required) · `CommandName` (string, required) · `SubjectName` (string, required) · `Version` (long, optional).

### Codes

| Код | Смысл |
|---|---|
| 200 | отправлено (`MessageSent`) |
| 400 | validation/invariant: текст пустой, > 32 КБ, невалидный `to`, секрет, кодировка |
| 401 | no-token (deny-by-default) |

## AddAttachment

`Messages.AddAttachment` → `AddAttachment(attachment)` → `AttachmentAdded`

### Request (доменное тело)

| Поле | Тип | Обязательность | Источник |
|---|---|---|---|
| `attachment.id` | UUID | required | тело |
| id сообщения | UUID | required | маршрут |

Метаданные `ICommandToAggregate`: `CorrelationToken` (Guid, required) · `CommandName` (string, required) · `SubjectName` (string, required) · `Version` (long, optional).

### Codes

| Код | Смысл |
|---|---|
| 200 | добавлено (`AttachmentAdded`) |
| 400 | validation |
| 401 | no-token |
| 404 | сообщение не найдено |

## ReadMessage

`Messages.ReadMessage` → `ReadMessage(addressee)` → `MessageRead`

### Request (доменное тело)

| Поле | Тип | Обязательность | Источник |
|---|---|---|---|
| `addressee` | string | required | контекст (кто читает) |
| id сообщения | UUID | required | маршрут |

Метаданные `ICommandToAggregate`: `CorrelationToken` (Guid, required) · `CommandName` (string, required) · `SubjectName` (string, required) · `Version` (long, optional).

### Codes

| Код | Смысл |
|---|---|
| 200 | отмечено (`MessageRead`) |
| 401 | no-token |
| 404 | сообщение не найдено |

## Общие правила (шапка api-index)

- **5xx → `X-Correlation-Id`** (trace_rule, rule [7]): значение — `CorrelationToken` (Guid) команды, тот же, что в логе сервиса.
- **Тело ошибки (4xx) — строка** (error_body_rule); структурированное тело — точечное исключение.
- **Не-nullable `string` = обязательное поле** (request_rule): `to`, `text`, `addressee`, `CommandName`, `SubjectName` — без `?`. `CorrelationToken` — `Guid` (не-nullable ⇒ required). `Version` — `long`, **optional** (фреймворк ставит текущее время Unix ms).

## Поверхность канала

| Направление | Файл | Инициатива |
|---|---|---|
| Команды | `03-command-api.md` | агент → сервис |
| Чтение | `04-query-api.md` | агент → сервис |
| Уведомления | `07-notification-api.md` | сервис → DSH-адаптер |
