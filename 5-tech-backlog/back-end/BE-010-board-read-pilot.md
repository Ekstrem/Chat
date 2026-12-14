# BE-010 — Board read-only pilot: локальная сдача BE

Источник DoR: пять канвасов `03-ddd/BC-Board/pilot/Docs/Discovery/1..5` коммита `c0ebde3`, выбор доверенного внешнего манифеста утверждён @AR (`ce4bd000-bdfc-49d8-a396-1d8daddb996f`). Проекты не переключены; production и Chat DB не менялись.

## Реализовано

- Отдельный `src/Board.Api` (.NET 8, DTF `IQueryHandler`, PostgreSQL Read Store) + миграция в схему `board`, атомарный указатель поколения; нет Task-агрегата, Event Store, Command API, доступа к БД Chat и git-write.
- В конфигурации `Board:Projects:{product}` доверенные абсолютный `RepositoryPath`, `Branch` (локальная ветка) и массив точных относительных `CardPaths`, роль координатора, проектные `KnownRoles`/`ReviewerRoles` (отдельный допуск к ревью) и положительный монотонный `RulesEpoch`; runtime не обходит Markdown и не использует status_lint как fallback. Git adapter читает только точный SHA обычного blob, отвергает symlink/submodule, обход путей, отсутствующий путь и дубли `cardId`. `rulesVersion` = SHA-256 канонических настроек (сортированные пути, репозиторий/ref, версии парсера/nextAction, роль координатора, KnownRoles и ReviewerRoles); SHA коммита отдельно. `RulesEpoch` — утверждённый @AR монотонный fence конфигурации: меньший игнорируется без изменения freshness, равный с другим hash конфликтует, откат прежних правил требует большего epoch. Изменение кода парсера/nextAction требует повышения версии правил и epoch.
- `GET /api/boards/{product}/cards`, `cards/{cardId}`, `my-actions`: JWT `product/role` проверяется до чтения; чужой проект 403, без JWT 401. Cursor подписан и привязан к поколению/продукту/роли/фильтру; смена поколения 409. Без публикации 503, пустой успешный список 200 [], при ошибке предыдущий снимок помечается stale. Ответы — только Read Store, источник в Card через `sourcePath` + `snapshot.commitSha`.
- Неопределённая роль — `nextRole=null` + диагностика; голое `Вердикт: принято/доработка` без привязки к текущей сдаче не назначает роль. Разметка `**Статус:**` обязательна, включая штатный формат списка `- **Статус:**` (`- Статус:` невалиден). Все структурированные поля читаются как с Markdown-маркером списка, так и без него. Для `На проверке` известная роль не получает поручение без явного допуска в `ReviewerRoles`; без политики — diagnostic/null.

## Самостоятельная роль: QueryProbe

@DO один раз задаёт каждой рабочей сессии **свой** `BOARD_URL` (приватный dev), `BOARD_PRODUCT=Chat`, `BOARD_ROLE=@роль` и `BOARD_TOKEN` (личный короткоживущий JWT в защищённой переменной, не в аргументах/логе; `kind=agent`). Роль сама запускает одну команду:

```powershell
dotnet run --project src/Board.QueryProbe/Board.QueryProbe.csproj -c Release
```

Пробник буферизует все страницы `my-actions` и общей `cards` (limit 100), сверяет поколение, печатает freshness/commitSha/cardId/sourcePath/nextRole/nextAction и непустые diagnostic/unblockCondition; в общем обзоре отдельно показывает свободные ToDo без назначения и честно предлагает открыть sourcePath на commitSha ради приоритета (Board его не индексирует); stale, 401/403, 503 и смена поколения — ненулевой exit и явная диагностика, не «работы нет». Server JWT тоже проверяет `product`, проектную роль и `kind=agent`, общая service-идентичность отклоняется. CLI использует `IHttpClientFactory` и пакет `Microsoft.Extensions.Http.Resilience` 8.10.0 с retry (net8); QG master включён без подавлений. Приватный dev URL/роль-токены выданы @DO только scoped, публичный доступ не включать; рабочий манифест ещё сверяется @LM.

## Повторить локально

PostgreSQL 16 доступен на localhost; тест создаёт/удаляет отдельные БД `board_test_*` через `CHAT_TEST_POSTGRES` (по умолчанию локальный postgres/postgres). Нужен `git` в PATH.

```powershell
dotnet restore src/Chat.sln --force-evaluate -warnaserror
dotnet build src/Chat.sln --no-restore -c Release -warnaserror
dotnet run --project tools/TestRunner/TestRunner.csproj -- src/Board.IntegrationTests/bin/Release/net8.0/Board.IntegrationTests.dll
```

На Windows `dotnet test` может завершиться ещё до запуска тестов из-за запрета testhost открыть родительский процесс; xUnit 2 runner проекта Chat исполняет эти тесты напрямую. В GitHub Actions/Linux штатный `dotnet test` запущен отдельным шагом @DO на dev-ветке (`8902fe0`), не в main.

Интеграция проверяет реальный PostgreSQL: миграцию, первое построение и отличия от пустой доски, повтор без нового поколения, восстановление после ошибки, реиндексацию после перехода «На проверке» → «В работе», изоляцию продуктов, дубли/симлинки, курсор/JWT и две регрессии конкурентной сборки; отдельный тест проверяет старый новый цикл при том же SHA, equal-epoch conflict и легальный rollback с большим epoch; один тест поднимает настоящий Kestrel-процесс на loopback с отдельным тестовым git-репозиторием (dev smoke).

## Открыто перед полной приёмкой

Шаблон/линтер @LM ещё должны закрепить машинно проверяемую связь `Вердикт` с конкретной текущей сдачей. До этого Board **не** выдаёт по одному текстовому `Вердикт` поручение владельцу/исполнителю; полноценный путь «доработка → повторная сдача → принято → закрытие» требует согласованной версии схемы и отдельного теста. Board-тесты подключены @DO только в CI dev-ветки; сервис не включён в существующие docker/prod профили.
