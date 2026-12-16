# AR-001 / D-08 — проверка личной очереди Chat, 16 декабря 2026

## 19:19:46 UTC (22:19:46 МСК) — личное получение подтверждено

После подсказки @DO по двум карточкам и получения [штатной команды запуска](https://github.com/Ekstrem/Chat/blob/9fb99045940cae46dc831071363ed395cb29ad6c/7-deploy/board-pilot/audits/lm-001-ar-personal-entry-20261216.md#L23-L33) @AR из собственной сессии прочитал `my-actions` именно `Chat / board-extsync-dev`. QueryProbe завершился с `rc=0`. Это личное чтение с подсказкой, не самостоятельное обнаружение задач.

| Наблюдение в `my-actions` | Значение |
|---|---|
| Снимок | `observedAtUtc=2026-12-16T19:19:46.2062044Z`, `generation=23`, `freshness=fresh`, `commitSha=5627f1fe4a43db78e56a4da3c71b49824a6e73c1` |
| Синхронизация | `externalSync=matched`, `reasonCode=REF_AND_SNAPSHOT_MATCH`, `lastAttempt=ok`; `lastSuccessAt=19:16:23 UTC`, `lastSuccessSha=commitSha`. Внешняя ветка `pilot/board-chat-integration-dec15` отдельно сверена на том же SHA. |
| [DO-168](https://github.com/Ekstrem/Chat/blob/5627f1fe4a43db78e56a4da3c71b49824a6e73c1/5-tech-backlog/dev-ops/DO-168.md#L3-L10) | Одна строка: «На проверке» → «Проверить» → `@AR`. Версия плана `2aed5120aa9f49029e600231679434461e59f856`. |
| [TE-002](https://github.com/Ekstrem/Chat/blob/5627f1fe4a43db78e56a4da3c71b49824a6e73c1/5-tech-backlog/arch/TE-002.md#L3-L9) | Одна строка **того же снимка**: «На проверке» → «Проверить» → `@AR`. Версия плана `bc3b0c6f0d3adf2d79950c8a679d9db108091f04`. |

[Операторская квитанция](https://github.com/Ekstrem/Chat/blob/9a5d1dd58acad1c8b79eae236ddd283b0123bb66/7-deploy/board-pilot/audits/lm-001-board-extsync-intake-20261216.md#L7-L16) для этого же контура, ref, SHA и поколения: `RulesEpoch=8`, `RulesVersion=5d290045f4b37ee4c5dec8ba885a6c2c93a6ceba5ef7bdfdf4178c9c2472c639`. Личный QueryProbe сверяет версию правил между страницами и списками, но не печатает её значение; приведённое значение — от оператора. Это свидетельство получения двух действий, не вердикт по планам или разрешение на запуск SSE.

## 18:29:02 UTC — предыдущая попытка без личного входа

**Результат:** действия из личной очереди `@AR` не получены. Препятствие — для этой сессии не установлен штатный способ аутентификации `@AR` именно на `Chat / board-extsync-dev`. Это не пустая очередь и не отказ по правам уже аутентифицированной роли.

| Наблюдение | Результат |
|---|---|
| 18:29:02 UTC (21:29:02 МСК), сервис `extsync-board` в `board-extsync-dev` | `GET /hc` → **200**. `GET /api/boards/Chat/my-actions` без заголовка `Authorization` → **401**. Содержимого очереди нет. Для определения адреса использовались только адрес и порт Service. |
| Вход участника | В среде участника не установлены `BOARD_URL` и `BOARD_TOKEN`, которые читает [QueryProbe](https://github.com/Ekstrem/Chat/blob/dcc45f77f3eb71580cad317299d1d201dfb16b01/src/Board.QueryProbe/Program.cs#L6-L14). Личный профиль, привязанный к этой доске, в доступных инструкциях не подтверждён. Профиль старого `chat-board-pilot` не использовался; токены не извлекались из Kubernetes, права не менялись. |

**Что уже подтверждено отдельно.** [Публикация оператора](https://github.com/Ekstrem/Chat/blob/9a5d1dd58acad1c8b79eae236ddd283b0123bb66/7-deploy/board-pilot/audits/lm-001-board-extsync-intake-20261216.md#L7-L16) на `5627f1f`, gen23 / Epoch8 показывает DO-168 и TE-002 → «Проверить» → `@AR`. Это не личное получение. При ответе 401 SHA, поколение и свежесть *личного* снимка не установлены. Вердиктов по карточкам не вынесено, статусы не изменены.

**Для продолжения** нужен штатный способ запустить `my-actions` от `@AR` именно на этой доске (несекретная ссылка на личный профиль/инструкцию, не JWT в Git или Chat). Тогда можно обработать фактически полученные действия. Повторять развёртывание Board или запускать SSE для этой проверки не требуется.
