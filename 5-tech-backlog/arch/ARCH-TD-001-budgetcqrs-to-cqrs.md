# ARCH-TD-001. Переход BudgetCqrs → CQRS

> **Статус:** TOBE · техдолг  
> **Дата постановки:** 2026-12-01  
> **Источник:** прямое требование владельца  
> **Автор:** @AR

## 1. Текущее состояние (AS-IS)

| Характеристика | BudgetCqrs |
|---|---|
| Профиль | `BudgetCqrs` |
| Роль | `All` (один процесс) |
| Command Store | PostgreSQL (та же БД) |
| Read Store | PostgreSQL та же БД, схема `ReadModel` |
| EventBus | InMemory |
| Деплойменты | 1 контейнер |
| Образы | `ghcr.io/ekstrem/chat:budget-cqrs` |

## 2. Целевое состояние (TOBE)

| Характеристика | CQRS |
|---|---|
| Профиль | `Cqrs` |
| Роли | `Command` + `Query` (два процесса/контейнера) |
| Command Store | MongoDB |
| Read Store | PostgreSQL, отдельная БД |
| EventBus | Postgres Outbox |
| Деплойменты | 2 контейнера с общей сетью |
| Образы | `ghcr.io/ekstrem/chat:cqrs` (единый образ, две роли) |

## 3. Состав работ

| # | Что | Исполнитель | Критерий |
|---|---|---|---|
| 1 | Добавить Command Store MongoDB и Read Store отдельный PostgreSQL | @BE | команды и чтение не разделяют соединения и БД |
| 2 | Заменить InMemory EventBus на Postgres Outbox | @BE | durable publish; replay возможен из outbox |
| 3 | Реализовать два профиля запуска `CommandRole`/`QueryRole` | @BE | один образ, два контейнера с разными переменными окружения |
| 4 | Мигрировать историю Command DB PostgreSQL → MongoDB | @BE | все события из `Commands.DomainEvents` перенесены без потерь |
| 5 | Убедиться в детерминированном восстановлении проекций | @BE | `Rebuild` из нового Event Store совпадает с инкрементальной проекцией |
| 6 | Добавить CQRS smoke-профиль в `deploy-chat.sh` | @DO | ручной или скриптованный переход: BudgetCqrs running → CQRS running |
| 7 | Обновить C4 Deployment и ранбук | @AR + @DO | схемы и инструкции не утверждают BudgetCqrs как единственный профиль |
| 8 | Приёмочные тесты: команды, inbox, search, инварианты и проекции | @TE | `smoke-chat-api.ps1` зелёный на CQRS |
| 9 | BudgetCqrs оставить работающим до полного перехода | @DO | падение CQRS не оставляет роль без чата; путь отката записан |

## 4. Не является частью перехода

- Смена DSH-адаптеров (SSE, polling) — они профиле-независимы.
- Введение Kafka / Ceqrs — отдельное решение после эксплуатационного опыта CQRS.
- Модель данных и контракты BC-Messages — не меняются при смене профиля.

## 5. Гейты

| Гейт | Проверка |
|---|---|
| Полная миграция событий | `compare-db` или эквивалент: N записей BudgetCqrs → N записей CQRS |
| Rebuild-эквивалентность | incremental `messages/inbox/last_read` == rebuild `messages/inbox/last_read` на CQRS |
| CI matrix | оба профиля `build-and-test` зелёные |
| Dev smoke | `smoke-chat-api.ps1` зелёный на CQRS в dev |
| Prod после dev | по AGENTS.md: dev → smoke rc=0 → prod; rollback при падении |