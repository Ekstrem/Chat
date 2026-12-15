# DO-162: MRD-001 на изолированной dev-доске, 2026-12-15

**Область:** `board-extsync-dev/extsync-board`, только dev. Прямой запрос владельца разблокировать @MRD; согласование @AR `9f4a52eb-5898-4b49-80f9-b0121b5a5c8a`. Никаких изменений `chat-board-pilot`, `chat-k3s`, prod Chat, кода Board или Rust. Это квитанция публикации карточки, **не** личного входа @MRD, взятия карточки, Board-first и **не** dev-smoke Rust.

## Источник и изменение

- Утверждённый rebaseline: удалённая ветка `pilot/board-chat-integration-dec15` = локальная ветка sidecar = снимок `5e3a1a1ddaa2b508a0b0b297c277b270d8990a9c`. Проверено `git ls-remote`, `git rev-parse` внутри `repo-sync` и PostgreSQL read-model после публикации. Все 13 путей существуют на этом SHA; MRD-001 там `ToDo`, исполнитель `@MRD`. Ранее подготовленный локальный план `board-dev-mrd-3012562.json` ссылался на `3012562`, поэтому старый `sourceCommit` **не** выдаётся за текущий SHA. После проверки изменение удалённой ветки потребует повторной сверки.
- До изменения: 11 CardPaths (`0..10`), десять KnownRoles (`0..9`, без @MRD), ReviewerRoles `[@AR,@LM]`, RulesEpoch `4`, deployment generation `13`.
- Одним обновлением шаблона **только контейнера `board`** добавлены `CardPaths__11=5-tech-backlog/arch/AR-002.md`, `CardPaths__12=5-tech-backlog/arch/MRD-001.md`, `KnownRoles__10=@MRD`, `RulesEpoch=5`. Прежние 11 путей, Branch, ReviewerRoles, образы, sidecar и секреты не менялись.

Точный порядок CardPaths (`0..12`) после обновления:

```text
0  5-tech-backlog/arch/AR-001.md
1  5-tech-backlog/dev-ops/DO-161.md
2  5-tech-backlog/dev-ops/DO-162.md
3  5-tech-backlog/back-end/BE-011.md
4  5-tech-backlog/dev-ops/DO-164.md
5  5-tech-backlog/dev-ops/DO-165.md
6  5-tech-backlog/dev-ops/DO-166.md
7  5-tech-backlog/dev-ops/DO-167.md
8  9-tests/TE-001-g5-bridge-cold-start.md
9  5-tech-backlog/back-end/BE-006-utf8-invariants.md
10 5-tech-backlog/back-end/BE-012-outbound-metrics-evidence.md
11 5-tech-backlog/arch/AR-002.md
12 5-tech-backlog/arch/MRD-001.md
```

## Постпроверка

- `rollout status` — success. Независимый `rollout_gate.py` с зафиксированным массивом **всех 13 путей**: `rc=0`, stable PASS на generation `14`, revision `14`, один updated/ready/available pod и тот же единственный Service endpoint; образ обоих контейнеров `localhost/board.api:arm64-dcc45f7`, imageID `sha256:f57fb991c2ff915a947ee2098c6f69c23a5c062992fb691fcba01f3283637ee4`, Epoch `5`, прежняя Branch, `externalSync=fetch-status-v1`. Офлайн-фикстуры гейта: all passed.
- Дополнительная проверка не покрываемых гейтом полей: CardPaths — ровно 13 разных путей в согласованном порядке; KnownRoles — 11, `@MRD` один раз; ReviewerRoles — прежние `[@AR,@LM]`, без @MRD.
- Изолированный PostgreSQL Board read-model: `Chat`, активное поколение **11**, `LastAttemptResult=ok`, `snapshot.commitSha=5e3a1a1ddaa2b508a0b0b297c277b270d8990a9c`, `RulesEpoch=5`, `RulesVersion=79fcf1caf0b1a316a4c9f1f30002879145312c070d739c07164dd8f865385831`, **13 карточек**. `MRD-001`: `ToDo`, `nextRole=NULL`, `nextAction=Доступна к взятию`; `AR-002`: `В работе`, `nextRole=@AR`. При этом `ToDo` не является назначенным личным действием: только сама @MRD должна взять карточку через Git и подтвердить свой доступ/следующее поколение.
- В sidecar `.last-fetch-status.json` schema `fetch-status-v1`: последняя попытка и успех `2026-12-15T16:29:06Z`, `result=ok`, ref и SHA совпадают со снимком; origin SHA повторно сверялся после rollout. `board_sync.LastAttemptResult=ok`, последняя успешная локальная проверка `2026-12-15T16:35:27Z`. `/hc=200`, без JWT Board API возвращает `401`; это **не** замена самостоятельной личной квитанции роли.

## Остаточные условия / STOP

1. @MRD проверяет доступ **своими** scoped credentials и сообщает: общий обзор MRD-001, ошибку 401/403/503 (если есть), затем берёт задачу через Git по принятому процессу. Оператор не читает чужую личную очередь и не берёт задачу за исполнителя. Ошибка доступа — не пустой список.
2. Кандидат Rust `55c75ee` **не выкатан** этим действием. Для его отдельной dev-поставки нужны доступный Git ref/SHA, immutable image digest, профиль, авторизованный `POST /messages/send`, дельта фактической HTTP-серии Rust и Prometheus/Grafana; не путать с imageID старого Rust или локальным mock. gRPC для первой HTTP-поставки не требуется.
3. Активный shadow/prod не переключать. При расхождении externalSync/ref/SHA, ошибке доступа или сбое нового rollout — STOP и явное разбирательство; не выдавать `/hc=200` старого pod за успех.
