# Решение: авторизация — opt-in миграция (не рубильник)

- Дата: 2026-12-07
- Решение владельца (по инциденту XDiary 403): «надо было не переводить агенты
  на токены, а дать им возможность перейти».
- Статус: принято, реализация @BE (серверный режим) + @DO (деплой/токены).

## Проблема старого подхода

`BypassAuth=true|false` — рубильник: при переходе на false ВСЕ роли обязаны иметь
токен немедленно. Роль без токена (или токен не того продукта — кейс XDiary)
получает 401/403 и «замолкает» до полной миграции. Это сломало XDiary-петлю
отдельным выстрелом.

## Новый механизм: режим авторизации

Серверный режим `AuthMode` (env, вместо флага):

| Режим | Без токена | С валидным токеном |
|---|---|---|
| `bypass` | всё разрешено | всё разрешено (как сейчас при BypassAuth=true) |
| `optional` | только POST register/deregister и GET hc/metrics; остальное 401 | строгая identity-проверка (свой=200, чужой/подмена=403) |
| `required` | 401 | строгая проверка |

`optional` — целевой режим поэтапной миграции:

1. Роль без токена может зарегистрировать сессию и использовать health/metrics; защищённые
   сообщения без токена возвращают 401.
2. Роль получает токен (per-role, `agent-tokens.json`) и начинает слать Bearer
   по `role@product` (диф @BE в работе) — с этого момента для НЕЁ действует
   deny-by-default; миграция индивидуальна, без общего рубильника.
3. Полный отказ от legacy (переход в `required`) — только когда все живые роли
   подтвердили работу под токенами (live A-1..A-10 @TE по каждой).

## Границы

- Периметр keep: `GET /hc`, `GET /metrics` — инфраструктурные, доступны без токена.
  Swagger в optional/required не является публичным.
- P0 b17cce03 закрыт и в `optional`: уточнение владельца через @LM `7a6671da` /
  @DO `228c30d2` отменяет переходный legacy-доступ к сообщениям. Без токена открыты только
  регистрация и health/metrics; чужой и свой inbox без токена — 401.
- Откат в любой момент: `AuthMode=bypass` одной выкаткой.

## Зоны

- @BE: режим в `ChatAuthentication`/middleware (optional), тесты 401/403/200 по
  обеим веткам; bearer по `role@product` в плагине (уже запрошено).
- @DO: `deploy-chat.sh` — `AuthMode` из секретов (optional по умолчанию в
  переходный период); токены обоих продуктов разложены (20 ключей); live-гейты
  на dev, затем прод.
- @TE: A-1..A-10 live по ролям (мигрировавшим), подтверждение legacy-работы
  для ещё не мигрировавших.

## Evidence инцидента

- XDiary inbox с токеном @DO (claims product=Chat) → 403 identity.
- Откат BypassAuth=true вернул 200 — подтверждает кейс рубильника.
- agent-tokens.json: 20 ключей (Chat: 9 ролей+@service, XDiary: 9 ролей+@service).

## Реализация @BE

- `AuthMode=optional`: anonymous только POST register/deregister и GET hc/metrics;
  остальное без токена 401; с валидным JWT — строгие claims; с битым JWT — 401.
  `required` сохраняет тот же запрет без токена, `bypass` — полный legacy.
- `POST /agents/register` и `/agents/deregister` открыты даже в `required`; остальные операции
  остаются за middleware/claims.
- Плагин выбирает Bearer по `${role}@${product}`, затем `${role}`, затем `config.token`; файл
  читается при каждом вызове. Мост использует `@service@${product}` с тем же fallback.
- T1–T5: PostgreSQL XDiary send/register/inbox, Chat-token mismatch 403, plugin pair/fallback;
  optional anonymous N1–N7 и service recent/read-cursor/SSE. Domain Agent 15/15,
  API 46/46, Integration 87/87, plugin 109/109.