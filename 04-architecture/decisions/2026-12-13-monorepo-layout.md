# Monorepo-раскладка Chat (вариант В)

Дата: 2026-12-13. Заменяет §1 плана `2026-12-13-service-decomposition.md` в части
«отдельный репозиторий на BC». Границы BC не меняются: один BC = один сервис, свои
`.Api`, БД, порт и образ. Меняется только физическое размещение — всё в репозитории `Chat`.

## Целевое дерево

```
src/
  Chat.sln
  Chat.Shared/                    # общий проект (JWT, identity), не сервис
  Messages.Api/  Messages.Application/  Messages.Domain/
  Messages.DomainServices/  Messages.Storage/  Messages.InternalContracts/
  Agents.Api/    Agents.Application/    Agents.Domain/
  Agents.DomainServices/    Agents.Storage/    Agents.InternalContracts/
  AccessControl.Api/  AccessControl.Application/  AccessControl.Domain/
  AccessControl.DomainServices/  AccessControl.Storage/  AccessControl.InternalContracts/
  Chat.Domain.Tests/  Chat.IntegrationTests/  Chat.ApiTests/
  Messages.Domain.Tests/  Agents.Domain.Tests/  AccessControl.Domain.Tests/
  AccessControl.ApiTests/
deploy/
  microservices/docker-compose.yml
  Dockerfile.messages  Dockerfile.agents  Dockerfile.accesscontrol   # context = repo root
```

Порты/БД/образы:

| Сервис | Порт | БД | Образ |
|---|---|---|---|
| Messages | 8090 | `chat_messages` | `ghcr.io/ekstrem/chat.messages:budget-cqrs-<sha>` |
| Agents | 8091 | `chat_agents` | `ghcr.io/ekstrem/chat.agents:budget-cqrs-<sha>` |
| AccessControl | 8092 | `chat_access` | `ghcr.io/ekstrem/chat.accesscontrol:budget-cqrs-<sha>` |

## Маппинг существующего кода

| Сейчас | Куда |
|---|---|
| `Chat.Domain`, `Chat.DomainServices`, `Chat.Storage` (messages), `Chat.Application/Commands|Queries`, `Chat.InternalContracts` (messages) | `Messages.*` |
| `Chat.Agents.Domain` | `Agents.Domain` |
| Chat-часть Agents в `Chat.Api`/`Chat.Storage`/`Chat.DomainServices` | `Agents.*` |
| `Chat.AccessControl.Domain` | `AccessControl.Domain` |
| Chat-часть AccessControl в `Chat.Api`/`Chat.Storage`/`Chat.DomainServices` | `AccessControl.*` |
| `Chat.Api/Security/ChatIdentity`, `ChatAuthentication` | `Chat.Shared` (уже есть пакет 0.1.0) |

## CI

Один workflow `ci.yml`:

1. `dotnet build src/Chat.sln` + все unit/integration тесты;
2. job `images` (matrix `messages|agents|accesscontrol`):
   `docker build -f deploy/Dockerfile.<service> -t ghcr.io/ekstrem/chat.<service>:budget-cqrs-<sha> .`
3. push только на `main`; при отключённом GHCR — `podman build` локально по тем же Dockerfile.

## Этапы

1. Перенести проекты и namespace без изменения поведения; `Chat.sln` собирается.
2. Переключить `Chat.Api` на `Chat.Shared` (пакет уже подключён в новых сервисах).
3. Добавить три Dockerfile и compose; smoke трёх `/hc`.
4. Удалить/заархивировать отдельные репозитории после подтверждения владельца.
5. Cutover по `2026-12-13-cutover-runbook.md`.

## Риски

- **Collision имён**: `Chat.Shared` уже существует как NuGet-пакет; проект должен
  давать ту же сборку `Chat.Shared`, иначе два источника.
- **InternalsVisibleTo** при переносе: уже обновлены на `Messages.*`, `Agents.*`,
  `AccessControl.*` в отдельных репозиториях — перенести как есть.
- **Тесты**: текущие 100 integration Chat остаются; новые сервисные — 3 Agents, 1 AccessControl, 1 Messages.
- **CI-время**: три образа с общим restore; кэш NuGet обязателен.

## Открытое решение владельца

Целевой репозиторий: **существующий `Chat` (рекомендация @AR)** или новый `Chat.Services`.
До решения код не переносится; отдельные репозитории остаются private и не пушатся.
