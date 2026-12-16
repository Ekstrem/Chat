# DO-168: офлайн-наблюдение совместимости JSON журнала

Проверяемая пара остаётся прежней: Rust `1ee47b20f441026c1f5c347f9db60377a3b269d5` → .NET manifest `sha256:e211e8a2a7ca2b36c348b2a646db70f9bec65cdbdfad566c71753795ac27e6fb`. Это наблюдение о десериализации, **не** живой SSE replay, не новая роль или постановка и не разрешение на запуск.

## Наблюдение

1. Rust `integration_log.rs` описывает pointer через `serde(rename_all = "camelCase")` и записывает его посредством `Json(pointer)` в `ReadModel.integration_events.Payload`. Проверяемые файлы совпали с [ревизией Rust](https://github.com/Ekstrem/Chat.Rust/blob/1ee47b20f441026c1f5c347f9db60377a3b269d5/crates/chat-storage/src/integration_log.rs#L30-L51).
2. .NET [подключает `EnableDynamicJson()` без `ConfigureJsonOptions`](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.Api/Program.cs#L45-L46) на Read Store. [Адресный DTO](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.InternalContracts/AddressedIntegrationEvent.cs#L4-L17) имеет свойства PascalCase без переименования. [ReplayAfterAsync](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.Storage/IntegrationEventLog.cs#L70-L84) материализует `Payload`, затем оставляет только `Payload.Product == product`. Исходники входят в [сверенный срез старого образа](do-168-dotnet-return-source.md).
3. Из проверенного архива **именно `e211…`** взяты `Npgsql.dll` 8.0.9 (`1186a2b2cf826a65850159c25ee2a072d481b98eb48daa4a505ea3a0c8f6fb2b`) и `Messages.InternalContracts.dll` (`6a4855c8b6ec7c38ed28a5c931bd8277729efaba008c72593cd07b4a24c4c92e`). Отдельный локальный .NET 8 probe создал resolver `JsonDynamicTypeInfoResolverFactory` с параметрами по умолчанию, взял его `SerializerOptions` и десериализовал в точный DTO два синтетических payload с одинаковыми значениями. Никакого соединения с PostgreSQL или HTTP не открывал. Для сверки: [исходник resolver Npgsql 8.0.9](https://github.com/npgsql/npgsql/blob/v8.0.9/src/Npgsql/Internal/ResolverFactories/JsonDynamicTypeInfoResolverFactory.cs).

```text
Npgsql=8.0.9.0 transport=offline caseInsensitive=False
camel_product_match=False camel_event_id_empty=True
Pascal_product_match=True Pascal_event_id_match=True
```

**Риск на ревью:** при том же mapping сохранённая Rust-строка B может быть видна read-only запросом, но не пройти фильтр .NET по `Payload.Product` — известный `Last-Event-ID` сам по себе этого не предотвращает. Offline probe не моделировал запрос к живой БД, стартовый sync или реальный поток, поэтому не утверждает фактическую потерю B в пилоте. Готовность авторизованного SSE по заголовкам и успех AR-002 по истории/inbox не исключают этот риск.

## Контроль materialization через PostgreSQL, отдельно от пилота

На одноразовой локальной PostgreSQL **17.12** (SCRAM, loopback) повторили наблюдение через реальный `jsonb`, а не прямой вызов `JsonSerializer`. В probe проверены SHA-256 исходных и выходных DLL; `NpgsqlDataSourceBuilder.EnableDynamicJson()` без дополнительных опций, A/B в `camelCase` и отдельная контрольная строка в `PascalCase`, все в одной временной таблице. После позиции A запрос вернул две строки; `GetFieldValue<AddressedIntegrationEvent>()` материализовал DTO из прежнего образа, затем отдельно применили условие `Payload.Product == product`.

```text
Npgsql=8.0.9.0 transport=loopback-postgresql-fixture rows_after_A=2
B_durable_id_intact=True B_payload_event_id_empty=True B_product_matches=False
Pascal_control_event_id_matches=True retained_control_only=True
```

Различие подтверждено на связке JSONB → точная версия Npgsql → точный DTO → фильтр: физический ID B сохранён, но B не проходит фильтр. Фикстура остановлена. Это **не** опыт на PG16 из пилота, не вызов EF/`ReplayAfterAsync`, startup sync или SSE handler. Поведение полного приложения и причина возможного отрицательного результата пилота отдельно не установлены; pin и гейт ревью не меняются.

## Контроль точного ReplayAfterAsync с EF, без веб-хоста

Из проверенного архива `e211…` взята `Messages.Storage.dll` (SHA-256 `4203b8cc23b564eb9eb4aa6588604bdca6bd8f6a0ef8c37c94604c5827731af2`), а также точные DLL провайдера EF/Npgsql, DTO и зависимостей. Проверены SHA-256 ключевых DLL в probe. На **новой одноразовой PostgreSQL 17.12** с loopback и SCRAM создана только таблица журнала с identity и JSONB. Отдельная консольная программа .NET 8 создала `ReadDbContext` с `UseNpgsql(dataSource)` и `EnableDynamicJson()` без смены настроек JSON. Затем она вызвала [фактический `ReplayAfterAsync`](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.Storage/IntegrationEventLog.cs#L70-L84) из неизменённой DLL (EF Core **8.0.11.0**, Npgsql **8.0.9.0**), не копию реализации.

- С синтетическими A и B в `camelCase` вызов от позиции A **не отклонил позицию**, но вернул пустой список. Отдельное чтение подтвердило, что оригинальная B с позицией `2`, своим `Id` и исходным JSONB сохранилась.
- Когда **отдельной** строкой добавили контроль `PascalCase` того же продукта, запрос от A вернул только контроль с его ID, не B. B не переделывали и не досылали.
- Вызов без позиции вернул пустой список; неизвестный UUID дал `UnknownIntegrationCursorException` на уровне метода. Это не наблюдение HTTP-кода.

Одноразовый экземпляр остановлен и удалён. Проверен слой EF/replay в прежней DLL, а не приложение целиком: `Messages.Api` не запускался, не выполнялись миграции приложений, интеграция сетевых политик, стартовый sync/backfill, авторизованный SSE или wake. Условия пилота и пара образов не менялись.

## Контроль обработчика SSE в памяти: 200 не доказывает выдачу B

Отдельная проба с одноразовой PostgreSQL 17.12 и точным `Messages.Storage.dll` вызвала `StreamAsync` через `HttpContext` **в памяти**, без HTTP listener. Из [исходного файла .NET `ddc4fd9`](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.Api/Notifications/NotificationStreamEndpoint.cs) локально скомпилирован именно обработчик, SHA-256 исходника `aa25da2761dfd1267a0f12c34a34f0ad1b5b6b77e309c1d2872e3ac333c9e07b` совпал с [документом PDB `e211…`](do-168-dotnet-return-source.json#L63-L66). Middleware взято из точной `Chat.Shared.dll` (`f7d753f8…`), `Bypass=false`, `Optional=false`. Подавались синтетические `ClaimsPrincipal`, не bearer-токены; при первом flush проба отменяла подписку, чтобы не ждать heartbeat.

| Условие | Наблюдение в `HttpContext` |
| --- | --- |
| Principal отсутствует / principal другого продукта | `401` от middleware / `403` от обработчика |
| Тот же продукт, неизвестный `Last-Event-ID` | `400` |
| Тот же продукт, известный A, durable B в camelCase | `200` и `text/event-stream; charset=utf-8`, на первом flush нет data-кадра |
| Та же проба с отдельным контролем PascalCase | В буфере появился `id/event/data` контроля с его исходным ID; кадра B нет |
| Без позиции | `200`, начального replay нет |

Это проверка различия между статусом и содержимым ответа **в памяти**, не запуск ARM64 `Messages.Api`, не проверка JWT, сети, кадров через транспорт или полного окна. Старое приложение, Kubernetes и рабочий DSH не запускались; одноразовая БД остановлена. Для повторения этой пробы нужен отдельный флаг в рецепте ниже.

## Почему штатный backfill не доказательство восстановления B

Для одной синтетической пары сравнили `DeterministicId.For` из DLL прежнего `e211…` с вычислением по [правилу Rust, MD5 + UUID little-endian](https://github.com/Ekstrem/Chat.Rust/blob/1ee47b20f441026c1f5c347f9db60377a3b269d5/crates/chat-internal-contracts/src/lib.rs#L9-L13). На вход поданы тип `chat.message-addressed.v1`, `messageId=00000000-0000-0000-0000-000000000002` в формате `N`, продукт `SddReplayPilot` и роль `@SDDRecipient`. Обе стороны дали `0133d9b7-fb60-8395-a3ad-876875223673`. На .NET вызван метод из точной DLL; для Rust проверено правило исходника, Rust сервис не запускался. Состав входа совпадает в [формировании pointer Rust](https://github.com/Ekstrem/Chat.Rust/blob/1ee47b20f441026c1f5c347f9db60377a3b269d5/crates/chat-storage/src/integration_log.rs#L275-L287) и [фабрике .NET](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.Storage/AddressedIntegrationEventFactory.cs#L59-L67) при одинаково материализованном адресате.

[AppendAsync .NET](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.Storage/IntegrationEventLog.cs#L87-L105) берёт только отсутствующие `Id`; не обновляет `Payload` у уже записанной строки. Поэтому если исходная B существует и восстановление вычисляет тот же `Id`, backfill не должен переписывать `camelCase` в `PascalCase`.

**Отдельная проверка метода.** На новой одноразовой PostgreSQL 17.12 добавили синтетические `Commands.DomainEvents` для уже записанной B и отсутствующей контрольной строки. Envelope с `Root` и `To` подан в ожидаемом camelCase; это синтетический ввод, не запись Rust. Неизменённые `Messages.Storage.dll`, `Messages.DomainServices.dll` и DTF/EF/Npgsql из `e211…` выполнили [фактический `SynchronizeFromEventStoreAsync`](https://github.com/Ekstrem/Chat/blob/ddc4fd96cf363fabf574dfa49287597e6698b17a/src/Messages.Storage/IntegrationEventLog.cs#L42-L68). До вызова проверили, что фабрика из той же DLL действительно разбирает команду B и получает тот же ID, рассчитанный по правилу Rust: иначе сохранение строки могло бы означать пропуск несовместимого события.

Первый вызов добавил и опубликовал в **локальный in-process hub** только отсутствующий контроль. Для исходной B совпали `Payload::text` и `Sequence` до и после. Второй вызов не изменил строки и не опубликовал ничего. Вызов `ReplayAfterAsync(A)` после синка вернул контрольные строки, но не B. Фикстура остановлена. Это проверка двух методов и их взаимодействия, не проверка фактического envelope от Rust, таймера Startup, авторизации, SSE-кадров или wake рабочего DSH.

### Воспроизведение для ревью

[Запускатор](../fixtures/legacy-replay/run_fixture.py), [проект](../fixtures/legacy-replay/Probe.csproj) и [синтетическая программа](../fixtures/legacy-replay/Program.cs) содержат только исходники. На тестовой станции с .NET SDK, runtime .NET/ASP.NET Core 8, доверенными локальными бинарниками PostgreSQL и уже сохранённым архивом `e211…`:

```text
python -B 7-deploy/board-pilot/fixtures/legacy-replay/run_fixture.py --archive <путь-к-OCI> --pg-bin <локальный-каталог-bin-PostgreSQL> --dotnet <путь-к-dotnet>
```

Запускатор не принимает DSN. Он проверяет внешний SHA-256 и manifest, извлекает только проверенные DLL во временный каталог, собирает probe с отключёнными NuGet-источниками, создаёт собственный loopback PostgreSQL, затем останавливает его и убирает файлы. Из отдельного чистого каталога повторно получены оба результата на PostgreSQL 17.12. Подменённый архив отклонён до сборки и запуска БД. Архив образа, DLL, данные, пароли и исполняемые артефакты в Git не включены.

Чтобы добавить [проверку обработчика в памяти](#контроль-обработчика-sse-в-памяти-200-не-доказывает-выдачу-b), к той же команде добавить `--sse-repo <локальный-репозиторий-Chat-с-Git-объектом-ddc4fd9>`. После явного `git fetch --depth=1 --no-tags https://github.com/Ekstrem/Chat.git ddc4fd96cf363fabf574dfa49287597e6698b17a` подходит даже репозиторий без checkout приложения. Запускатор сам не загружает исходник: берёт закреплённый blob, сверяет PDB-хеш и только тогда компилирует обработчик вместе с [адаптером тестового HttpContext](../fixtures/legacy-replay/EndpointFixture.cs). Без этого флага по-прежнему проверяются только два метода из DLL. Оба режима повторены в чистом каталоге; при отсутствии Git-объекта расширенный режим остановился до сборки и БД. Прежнее приложение к архиву `00d6770` содержит только базовую пробу методов.

Для двухпланового ревью: не менять сохранённый payload вручную и не подменять replay новым send, историей, резервным образом или resync. При авторизованном контрольном опыте отдельно записать подтверждённую B в durable log и фактические SSE-кадры; если B не пришла, зафиксировать отрицательный результат и сверять mapping совместно с @AR. Исправление приложения, новая пара образов и изменение критерия — отдельные решения. До авторских ревизий и ревью стенд и прогон не запущены.
