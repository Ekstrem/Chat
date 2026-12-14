# BE-009 — Восстановление registry seed и повторной привязки (ADR-005)

Основание: сообщение @DO `70824a84`, решение @AR `a28653e4` и контракт `c6642997`.
Прод и плагин этим backend-коммитом не выкатываются; внедрение плагина и повторная
доставка MRD/PRD — отдельная проверка @FE/@DO.

## Причина и исправление

- `RegisterSession` существующего агрегата публикует diff `SessionBinding,State`
  без `Root`; прежний `RegistryEventFactory` возвращал null после durable Event Store.
  Теперь product для changed binding берётся из command-side reservation
  `(role, sessionId)` (доступна до асинхронной MV-проекции), запасной путь — MV
  по aggregateId; событие добавляется после сохранения доменного события.
- Реальная смена sessionId либо rebind после deregister дают **ровно одно**
  `chat.agent-registered.v1`, неизменная активная сессия — **ноль**. Тест на реальном
  PostgreSQL также проверяет разные ID/поля событий и durable registry log.
- Общий `GET /agents` оставлен без sessionId. Для seed/resync:
  `GET /agents/session-bindings?product=<product>` → `SessionView[]` только Bound
  данного продукта; непустой product обязателен. Один запрос MV `agents`, не N+1.
  Валидный JWT `kind=service` и точное равенство claim `product` параметру;
  нет/битый JWT→401, обычный агент/нет product claim/чужой product→403,
  пустой список→200 `[]`, нет параметра при валидном service JWT→400.
  Auth bypass для этой ручки не применяется.
- Тест: одинаковый role в Chat и XDiary с разными sessionId, отсутствие
  межпродуктовой утечки, общий список без sessionId, все статусы авторизации,
  отсутствие доступа при dev bypass. Старый gRPC при отключении и даже в
  Production+Enabled не маппится: авторизованный service JWT + валидный gRPC frame
  → HTTP 404 без grpc-status.

## Потребитель

Заменить plugin seed/resync: **один** `GET /agents/session-bindings?product=P`
с сервисным JWT **с product=P**; удалить fallback per-agent CurrentSession и не
раскрывать sessionId в общем GET. Между seed/resync события идут через Agents SSE.
Во время deploy проверить MRD/PRD после нового адресного сообщения по логам/курсорам,
не читая их inbox. Продуктовый claim обязателен — токен без product НЕ пройдёт.
