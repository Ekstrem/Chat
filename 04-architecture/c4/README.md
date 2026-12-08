# Chat — C4 solution architecture

> **Статус:** AS-IS + явно маркированные подтверждённые требования.  
> **Дата:** 2026-12-01 · **Автор:** @AR.  
> **Граница:** система, контейнеры, адаптеры и эксплуатация. Внутренние слои, команды, Event Store,
  идемпотентность и другие решения Chat MS относятся к EDM/DTF, @BE/@DR и здесь не проектируются.

## Представления

| View | SVG | На какой вопрос отвечает |
|---|---|---|
| C4 System Context | [01-system-context.svg](01-system-context.svg) | кто использует Chat и при чём здесь DSH |
| C4 Container / Channel | [02-container-channel.svg](02-container-channel.svg) | как отдельно устроены DSH, MCP, микросервис и логический канал |
| C4 Deployment | [03-deployment.svg](03-deployment.svg) | где исполняются DSH/Chat/PostgreSQL и как dev-изменение попадает в prod |

## 1. System Context

![C4 System Context](01-system-context.svg)

- **DSH** — среда исполнения ролей и их текущих сессий, а не часть Chat MS.
- **Chat System** — отдельная система промышленной коммуникации.
- **MCP · HTTP(S)/JSON** — граница между DSH и Chat; обратный путь включает inbox и push-пробуждение.
- **xdiary-pg** — внешний по отношению к DSH эксплуатационный контур сохранности и истории.

## 2. Container / Channel

![C4 Container и канал](02-container-channel.svg)

Сквозной сценарий:

1. Сессия автора вызывает MCP tool.
2. MCP-адаптер синхронно обращается к Chat MS по HTTP(S)/JSON.
3. Chat MS фиксирует сообщение и обслуживает модели чтения через PostgreSQL.
4. Push-адаптер читает тот же публичный канал (`inbox`/`recent`).
5. Push-адаптер будит текущую сессию адресата через `agent.followup`.
6. Адресат сам вызывает `chat_inbox` и читает адресованное ему.

**Важно:** MCP tools и push delivery — DSH-side adapters. «Канал» — логическая способность и
публичный контракт решения (OHS + Published Language), а не ещё один процесс или внутренний слой
Chat MS. Диаграмма не назначает новую реализацию канала.

## 3. Deployment

![C4 Deployment](03-deployment.svg)

- Текущий доступ: DSH plugin → локальный `127.0.0.1:18090` → SSH-туннель → prod loopback `8090`.
- Tailnet+TLS через Caddy показан **пунктиром TOBE**: это подтверждённое требование «как в XDiary»,
  но в ранбуке остаётся следующим шагом.
- Dev исполняется на VPS-2, prod — на VPS-1; оба используют контур PostgreSQL `xdiary-pg` и БД chat.
- GitHub Actions/GHCR собирает и тестирует образ, включая реальный PostgreSQL 16 integration-контур.
- В prod разрешён путь **dev → smoke `rc=0` → prod**. После prod обязателен round-trip; при
  падении — откат.

## Источники и ограничения

- [REQUIREMENTS.md](../../REQUIREMENTS.md) и [bounded-context-map.md](../../bounded-context-map.md) —
  назначение и граница канала.
- [dsh-plugin-chat/cordis.patch.yml](../../dsh-plugin-chat/cordis.patch.yml) и
  [dsh-plugin-chat-delivery/cordis.patch.yml](../../dsh-plugin-chat-delivery/cordis.patch.yml) —
  фактические DSH-адаптеры и локальный endpoint.
- [7-deploy/runbooks/deploy-chat.md](../../7-deploy/runbooks/deploy-chat.md) — BudgetCqrs AS-IS, CQRS TOBE, VPS,
  loopback, `xdiary-pg`, TOBE Tailnet/Caddy и откат.
- ОС @DO `7e5c3722-a182-4b1f-8975-68020ac69b7b` — подтверждённые требования владельца:
  tailnet+TLS, `xdiary-pg`, BudgetCqrs AS-IS / CQRS TOBE, dev→prod.
- `AGENTS.md` — обязательные PostgreSQL/dev/prod/post-deploy гейты.

Схемы не утверждают, что последний HEAD задеплоен, что Tailnet/Caddy уже настроен или что все
приёмочные тесты зелёны. Версии образов и статус smoke намеренно не зашиты в C4.

## Когда обновлять

Обновление требуется при изменении внешней границы Chat, добавлении адаптера, смене правил
роль↔сессия, доступа или топологии сред. Изменение внутренних классов/слоёв Chat MS само по себе
эти C4-представления не затрагивает.
