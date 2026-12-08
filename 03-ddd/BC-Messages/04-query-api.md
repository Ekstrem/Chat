# Query API: Сообщения (Messages)

> Read-сторона (CQRS): читает только из ReadModel/MV, никогда из Domain/Event Store.
> Наружу (агенту) — MCP-инструменты; внутри — эти операции. MCP `read_inbox()` = `Messages.ReadInbox`.

## Запросы (чтение)

| Запрос | Операция | Response | Источник |
|---|---|---|---|
| Inbox — `→ @мой_тег`, только новое (F-12) | `Messages.ReadInbox` (MCP `read_inbox`) | InboxView | MV `inbox` + ReadModel `messages` |
| Сводка «что нового» (полный контекст) | `Messages.Recent` | SummaryView | ReadModel `messages` |
| Поиск по истории | `Messages.Search` | MessageView[] | ReadModel `messages` |
| Последняя метка | `Messages.LastTimestamp` | long | производная `MAX(messages.timestamp)` |
| Курсор чтения роли (только маркер, без сообщений) | `Messages.ReadCursor` | ReadCursorView | MV `last_read` |

> 💬 Предложение `Messages.ScanSecrets` (пост-скан секретов) — **не входит в действующий
> контракт**, вынесено отдельно: [08-secret-scan-proposal.md](08-secret-scan-proposal.md).

## Response DTO

### InboxView
- Сообщения, адресованные **(product, role)** читающего: `addressee.product == product` и
  `addressee.role == role` **или** `addressee = ALL@product`; новее курсора `last_read[(product, role)]`;
  по `timestamp` возрастанию: `{ messageId, product, from, timestamp, text }`.
- `product` в выдаче — **штамп отправителя** (`message.product`), не product получателя:
  кросс-проектное сообщение видно в inbox `Chat`, но с `product: XDiary` в теле.
- «Новое» = `timestamp > last_read[(product, role)]` (курсор F-12, независимый по продукту — G2).
- Без `product` — кросс-проектный режим (все продукты роли); **читаемость** остаётся как есть —
  это ручной мета-канал, на доставку не влияет.
- **`storeVersion`** — граница зафиксированного состояния Read Store: `MAX(messages.version)`
  по всем строкам, попадающим в выборку, до применения курсора. Аддитивное поле (было: только
  `readUpTo`). Нужно SSE-адаптеру как условие завершения retry (см. `07-notification-api.md`
  «гонка уведомление раньше проекции»): `readUpTo` — до чего прочитала **роль**, `storeVersion` —
  до чего доехала **проекция**. Без него адаптер не отличает «ещё не доехало» от «не адресовано».

### SummaryView
- Все сообщения после метки, по `timestamp` возрастанию (полный контекст для субагента):
  `{ messageId, product, from, to[], timestamp, text }`.
- `to[]` — список адресатов `(product, role)`; `product` сообщения — штамп отправителя.

### MessageView
- Полная проекция: `{ id, product, role, timestamp, to[], text, attachments[], replyTo, extendedFields, readReceipts[] }`.
- `to[]` — `[{ product, role }]`; `readReceipts[]` — `[{ product, role, moment }]`.

### ReadCursorView
- Только маркер прочитанного, **без выборки сообщений и без сдвига курсора**:
  `{ product, role, lastReadAt }`. `lastReadAt: null` — роль ещё ничего не читала.
- **Канонический способ узнать «что прочитано»** — единый для MCP `chat_inbox`, push-моста и
  SSE-адаптера. Локальные `cursor`/`seen` в плагине — второй источник правды, запрещены
  (решение [2026-12-03-read-marker-in-service](../../04-architecture/decisions/2026-12-03-read-marker-in-service.md),
  инцидент EPERM).
- Согласован с `InboxView.readUpTo` byte-в-byte: после `ReadInbox` оба возвращают одно значение.

## Потребители

| Потребитель | Запросы | Назначение |
|---|---|---|
| Агент (роль) | ReadInbox | свой inbox, только адресованное и новое (F-12) |
| Субагент | Recent | объёмная сводка, отдельная модель чтения (F-12) |
| Агент / координатор | Search | найти реплику по (метка/адресат/текст) |
| Инструмент метки / мониторинг | LastTimestamp | монотонная метка |
| Push-мост / SSE-адаптер (DSH) | ReadCursor | «что прочитано» для (product, role) — вместо локального cursor/seen |
