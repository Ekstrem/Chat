# DO-168 — офлайн-черновик контура SSE replay

Техническое приложение к [плану DO-168](../../5-tech-backlog/dev-ops/DO-168.md) и [постановке TE-002](../../5-tech-backlog/arch/TE-002.md). Не изменяет их ревизии для ревью. **Не применять до ревью обоих авторских планов @AR.** Эта заготовка не создаёт ресурсов, секретов, сообщений и подписок. Пилот не подменяет PD-001 и не меняет рабочий DSH, SSE-настройки, активный Board или prod.

[Последовательность оператора после совместного ревью](operator-sequence.md) связывает проверки и описывает безопасное переключение. Команды из ранбука пока не выполнялись.

## Офлайн-сверка

Операторские проверки поддерживают Python 3.10+; для отметок наблюдений принимается явное UTC (`Z` или `+00:00`).

```text
python -B test_render.py -v
python -B test_prepare_pilot_credentials.py -v
python -B test_archive_cached_image.py -v
python -B test_check_local_images.py -v
python -B test_check_sse_ready.py -v
python -B test_check_access_ready.py -v
python -B test_check_messages_endpoint.py -v
python -B test_check_postgres_storage.py -v
python -B test_compare_journal.py -v
python -B test_check_rollback_handoff.py -v
python -B render.py base
python -B render.py bootstrap
python -B render.py dotnet
python -B render.py rust
```

`base` — полный набор **для ревью**, включая Namespace `chat-sdd-pilot`. `bootstrap` — те же namespaced ресурсы без Namespace: применять только после отдельного успешного создания namespace с фиксацией его UID, см. [ранбук](operator-sequence.md). `dotnet`/`rust` выбирают один и тот же Deployment `messages`. Все Deployment по умолчанию в 0 реплик (`Recreate`). Из команды рендера нельзя передать произвольный namespace или образ. Секреты в вывод не попадают. Проверки офлайн не валидируют допуск Kubernetes, подстановку credentials, миграции, CNI, работу образа или replay.

## Предусловия после ревью (не команды на запуск)

1. Проверить, что `chat-sdd-pilot` не занят, `local-path` доступен на выбранном ARM64-узле, а CNI применяет селекторы политик. Подготовить четыре точные ссылки по [плану staging и проверке образов](image-staging.md). `imagePullPolicy: Never`: любой `FAIL` — STOP до запуска. Для .NET `e211…` [проверенные 102 исходника соответствуют `ddc4fd9`](https://github.com/Ekstrem/Chat/blob/84bed62c518ec475a8377af32360791d70fdda9d/7-deploy/board-pilot/audits/do-168-dotnet-return-source.md); это не аттестация всей сборки. Образ остаётся кандидатом до решения по ревью.
2. Оператор создаёт уникальные для этого пилота `sdd-db` (`admin`, `messages`, `access`) и `sdd-auth` (`signing-key`, `access-service`) вне Git, без вывода значений. Ожидаемые пароли БД — случайные URL-safe строки, без разделителей Npgsql и спецсимволов URI. Использовать короткоживущие JWT тестовых отправителя и подписчика из одного синтетического продукта, отрицательный контроль с другим продуктом; машинный JWT только для HTTP AccessControl. Проверку вести в синтетическом контуре, не использовать токены Chat или Board.
3. Применить ресурсы только в пилоте. Поднять PostgreSQL и AccessControl по очереди отдельными действиями после проверки окружения, дождаться готовности каждого. На **пустом** PVC `initdb` явно включает SCRAM для TCP (включая loopback) и Unix socket; одного `POSTGRES_HOST_AUTH_METHOD` недостаточно, он дописывает правило, не заменяя более ранние. Readiness делает `SELECT 1` отдельными учётками в `messages_sdd` и `access_sdd`. До A/B один раз проверить отказ с заведомо неверным паролем на том же loopback-адресе и теми же несекретными параметрами (нужен отказ аутентификации, не недоступность сервера). Если bootstrap частично упал и оставил PVC, не продолжать и не чистить его автоматически — сначала диагностировать под и согласовать повтор на пустом тестовом PVC. Проверить NetworkPolicy фактическими разрешёнными/запрещёнными потоками после применения. Сеть приложения — только Messages → AccessControl/PostgreSQL, AccessControl → его БД на той же PostgreSQL, DNS; без Ingress/NodePort/публичного адреса. Операторский доступ — локальный Kubernetes port-forward. Проверить и зафиксировать ID кластера PostgreSQL и PVC без выгрузки секретов.
4. Инициализировать схему .NET на чистой тестовой `messages_sdd` без отправки A/B, затем остановить .NET, дождаться удаления pod и проверить пустой Service endpoint. Переключиться на Rust, поднять только один экземпляр и подтвердить `/hc`, SSE 401/403/200, `text/event-stream` и фактический digest образа (см. проверку DO-P2 ниже). `/hc=200` сам по себе не доказывает готовность SSE. Если `AccessControl`/PostgreSQL не готовы, авторизация не в `required` или окружение расходится с ожидаемым — STOP до A/B.
5. Контрольный опыт и возврат — по двум рассмотренным планам. До остановки Rust связать `messageId(A/B)` с `Id`, `Sequence` в durable log и сохранить проверяемую запись B. Закрыть Rust port-forward, остановить Rust и проверить отсутствие его pod/endpoints; переключить тот же Deployment на .NET с 0 реплик, затем поднять один экземпляр. После возврата подтвердить тот же PostgreSQL/PVC и исходный B. Пробу выполнять через **новый** loopback forward к **точному проверенному .NET pod**, проверить `/hc`+SSE admission без `Last-Event-ID` и закрыть этот пробный поток. Туннель на Service не подходит: pod выбирается при старте, а после переключения старый forward не перепривязывается. Если туннель старый или оборван, это STOP инфраструктуры, не потеря replay. Окно TE начинается только на отдельном новом подключении с `Last-Event-ID=eventId(A)`; не повторять send B и не выдавать dedup синтетического потребителя за wake рабочего DSH.
6. После опыта сохранить несекретную квитанцию версий, endpoint, времён, A/B и результатов. Убирать только точные ресурсы `chat-sdd-pilot`; заранее сверить политику удаления PV и убрать остаточные тестовые credentials. Не удалять PVC до сохранения квитанции и окончания сверок.

## Локальная подготовка пилотных учётных данных

Только **после обоих ревью** на доверенной Linux-станции оператора: `python3 -B prepare_pilot_credentials.py init` создаёт новый каталог `/tmp/do168-credentials-…` (0700) и два файла `sdd-db.json`, `sdd-auth.json` (0600). Поддерживается только `chat-sdd-pilot`; каждый запуск `init` выдаёт отдельные парольные значения, signing key и машинный JWT. В stdout выводится путь, не значения. Скрипт сам не обращается к API, не применяет Secrets и не меняет чужие токены. Сгенерированные файлы не хранить в Git или логах. Перед применением проверить kube-context и namespace; сразу до подъёма стенда проверить, что двухчасовой TTL машинной identity покрывает опыт.

Когда Services уже готовы, `python3 -B prepare_pilot_credentials.py probe <частный каталог>` выпускает 15-минутные JWT **только** для процедур DO-P2, без смены signing key и машинного JWT. Он создаёт новый файл `probe-….env` с режимом 0600; передавать эти переменные в проверки только локально, без трассировки shell и без копирования в профиль. Роли A/B согласуются с планом TE и этим шагом не назначаются. Для работы на другой операторской станции передавать только необходимые пробные данные через разрешённый защищённый канал. По окончании убрать секреты и точный временный каталог после проверки пути.

## Проверка готовности DO-P2: только заголовки SSE

После ревью и проверки единственного endpoint открыть **новый** loopback port-forward к проверенному pod Messages, а не к Service: `K port-forward --address 127.0.0.1 pod/<точный-pod> 18180:8080` (функция `K` из [ранбука](operator-sequence.md) использует заранее сверенный контекст и проверяет UID namespace). Перед отправкой JWT убедиться, что ожидаемый клиент `kubectl` успешно занял `127.0.0.1:18180` и всё ещё работает; если bind не удался, слушатель уже занят или pod UID изменился — STOP. Не посылать токен в ранее открытый или неизвестный туннель. HTTP-проверка сама не умеет связывать loopback listener с целевым pod и его образом.

Для `python -B check_sse_ready.py` нужны два JWT, выпущенные генератором DO-168, в переменных процесса `SDD_PROBE_JWT` и `SDD_OTHER_PRODUCT_JWT`. Не передавать их аргументами и не выводить в логи. До первого HTTP-запроса проверяется профиль генератора: UTF-8 JSON без повторяющихся имён, канонические сегменты base64url, ровно `alg=HS256`, `typ=JWT`, 32 байта в сегменте подписи и только ожидаемые claims. Пробные JWT: `iss=aud=chat`, `role=@SDDProbe`, `kind=agent`, продукты `SddReplayPilot` и `SddReplayControl`. Требуется `0 < exp - iat ≤ 15 минут`, без допуска для истёкшего токена и с допуском до 5 секунд для `iat` в будущем. При расхождении проверить часы и заново выпустить JWT пилота, не увеличивать TTL и не отключать авторизацию. Проверка формы **не проверяет подпись или происхождение JWT** — подпись проверяет сервер. Эти identities не назначают роли и идентификаторы опыта TE.

Проверка делает только `GET /hc` (200) и три `GET /notifications/stream` (без JWT → 401, другой продукт → 403, свой продукт → 200 + `text/event-stream`). На положительный ответ даётся socket timeout 25 секунд, чтобы дождаться заголовков, даже если они приходят с heartbeat. Требуется один однозначный заголовок `Content-Type`; дублированный или объединённый — STOP. Проба завершает соединение по заголовкам, не ждёт тела или EOF. Код не посылает `Last-Event-ID`, не читает SSE-кадры, не следует редиректам и не делает `send` или `inbox`. Выход показывает коды/результат без токенов. Это одна проверка готовности транспорта и обязательной авторизации, **не** проверка AccessControl для записи и **не** доказательство replay или wake.

## Проверка готовности DO-P2: машинный JWT и CanWrite

После ревью снять Deployment `access`, pods компонента `access` и EndpointSlices с меткой `kubernetes.io/service-name=access` строго в `chat-sdd-pilot`. `python -B check_messages_endpoint.py access access-deploy.json access-pods.json access-slices.json` должен дать `PASS`: единственный Ready endpoint на 8092, закреплённый образ, ожидаемые `AuthMode`, JWT и обе строки подключения к `access_sdd`. Затем открыть через `K` новый loopback port-forward **к этому pod** `127.0.0.1:18182 → 8092`, подтвердить bind ожидаемого клиента и запустить `python -B check_access_ready.py`. В переменной процесса `SDD_ACCESS_SERVICE_JWT` — тот же выпущенный генератором JWT, что в `sdd-auth/access-service` у обеих версий Messages (`iss=aud=chat`, `product=SddReplayPilot`, `role=@service`, `kind=service`, срок `exp - iat` не больше двух часов). Применяется та же проверка формы и допуск в 5 секунд только к опережению часов выпуска, не к истечению. `SDD_OTHER_PRODUCT_JWT` — ранее описанный короткоживущий агентский control JWT. Не выводить оба токена и не передавать через аргументы CLI. Это выделенная пара проверки; она не навязывает TE роли и идентификаторы A/B. Срок машинного JWT должен покрывать согласованный опыт; истечение — STOP, не причина переключаться на bypass.

Только read-only `GET /access/can-write`: без JWT → 401, с агентом контрольного продукта для субъекта пилота → 403, с машинным JWT для записи внутри продукта → 200/`allowed:true`, а в другой синтетический продукт без grant → 200/`allowed:false`. Ответ HTTP 200 без ожидаемого логического `allowed` не проходит. Код не создаёт grants, не посылает сообщений и не раскрывает ответы с токенами или другими данными. Успех проверяет endpoint и валидность тестовой identity, но не сетевой путь **из пода Messages** и не фактическую отправку A/B; их подтверждают отдельные шаги рассматриваемых планов.

## Квитанция DO-P2: уникальность CorrelationToken

После ревью, после начальных миграций .NET и **до первого запуска Rust**, выполнить [read-only SQL](command_schema_witness.sql) на проверенной `messages_sdd` под её тестовой идентичностью `sdd_admin`: `psql -X -qAt -v ON_ERROR_STOP=1 -v system_id=<из-квитанции-bootstrap> -f command_schema_witness.sql`. Способ подключения — только изолированный, как для проверки журнала; пароль в команду не включать. Запрос проверяет ожидаемый экземпляр БД и действующий уникальный индекс ровно по одной колонке UUID `CorrelationToken` на `Commands.DomainEvents`, без частичного предиката, выражения или `INCLUDE`. Проверяются btree, готовность и валидность индекса; наличие имени само по себе недостаточно, потому что `CREATE UNIQUE INDEX IF NOT EXISTS` не заменяет старый неуникальный индекс.

Сохранить JSON с `PASS`, scope `DO-P2/command-index-only` и OID индекса. Нулевой код `psql` не заменяет чтение `result`. `STOP`, пустой вывод или ошибка — не переключаться на Rust, не исправлять схему в ходе опыта. Эта квитанция не подтверждает историю миграций целиком, фактическое выполнение команды либо SSE.

## Квитанция DO-P2: история Rust read-store

После ревью, после rollout точного Rust `9507…`, но **до A/B**, под `sdd_admin` в той же `messages_sdd` выполнить [read-only SQL](rust_migration_witness.sql): `psql -X -qAt -v ON_ERROR_STOP=1 -v system_id=<из-квитанции-bootstrap> -f rust_migration_witness.sql`. Использовать только одобренное подключение в изолированном контуре. Проверка требует `public._sqlx_migrations` во владении `messages_sdd` и ровно одну успешную запись `version=1` с SHA-384 от **встроенных байтов CRLF** закреплённого Rust. LF-вариант исходника — тот же SQL, но другая контрольная сумма. См. [сверку ELF](https://github.com/Ekstrem/Chat/blob/a8618e517253eb331b470008e08ab69a0eff744d/7-deploy/board-pilot/audits/do-168-review-inputs-20261215.md#сверка-sql-внутри-закреплённого-rust-elf), форматы [хеширования](https://github.com/launchbadge/sqlx/blob/v0.8.6/sqlx-core/src/migrate/migration.rs) и [истории PostgreSQL](https://github.com/launchbadge/sqlx/blob/v0.8.6/sqlx-postgres/src/migrate.rs) в SQLx 0.8.6.

Сохранить JSON с `PASS` и scope `DO-P2/rust-read-store-history-only`. Нулевого exit code недостаточно. Другая БД, отсутствующая таблица, лишняя/неуспешная запись или другой checksum — STOP до передачи TE. Не обновлять историю вручную. Квитанция сверяет запись истории, не повторяет миграцию и не доказывает текущую схему целиком, применение DTF command-store, авторизацию или replay.

## Квитанция DO-P3/P4: факт записи A/B в общей БД

Только после ревью выполнить [read-only запрос](journal_witness.sql) дважды с **одним набором входов**: пока Rust ещё работает после записи B и после того, как .NET стал единственным endpoint, но до reconnect TE. Подключение только к `messages_sdd` точного тестового экземпляра под его отдельной идентичностью `sdd_admin`; не брать параметры подключения из рабочих профилей. Для `psql -X -qAt -v ON_ERROR_STOP=1` оператор передаёт `-v` с **несекретными** `run_id`, `system_id` (из квитанции подготовки этой PostgreSQL), `product`, `recipient` (точный адрес в pointer), `message_a`, `message_b`, `event_a` (SSE ID A, не ID сообщения). UUID опыта и пары A/B согласуются с планом TE. SQL не возвращает текст сообщений или полный payload: только выбранные идентификаторы, позиции и SHA-256 от `Payload::text` в UTF-8 для каждой из двух синтетических строк. Это отпечаток представления сохранённого JSONB, не хеш исходного HTTP-тела или байтов SSE. При несовпавшей БД/идентичности либо конфликте полей `camelCase` и `PascalCase` у подходящей строки ответ пуст; это STOP, а не повод подбирать другой регистр или переписывать журнал. Несовпадение `Payload.eventId` / `Payload.EventId` с `Id` строки также не допускается. Запрос читает каталог PostgreSQL и допускает только ожидаемую identity-последовательность `BY DEFAULT` с `CACHE 1`, шагом 1 и без циклического повтора; сравнение до/после требует тот же `sequenceOid`. При дрейфе — STOP, не менять последовательность или данные в ходе опыта.

Сохранить stdout каждого запроса в отдельную квитанцию. До остановки Rust получить `PASS` от `python -B compare_journal.py before.json --database-roles database-roles.json`: сверяются system ID и OID базы из исходной квитанции DO-P2. Отсутствие, неоднозначность, неверный порядок A/B или отсутствующий отпечаток — **STOP до переключения**. После возврата `python -B compare_journal.py before.json after.json --database-roles database-roles.json` проверяет ту же БД/систему/подписку, OID базы, таблицы и sequence, исходные `eventId(A/B)`, позиции и оба отпечатка; даже при прежних ID и Sequence иной отпечаток означает `STOP`, а не потерю B в SSE. При `PASS` утилита отдаёт TE исходный `eventId(B)` для сверки с потоком. Оператор отдельно фиксирует время и pod/endpoint каждой версии и факт, что запись B сделана после disconnect. Совпадение двух отпечатков не доказывает неизменность в промежутке, а квитанция не подтверждает SSE replay или эффект клиента. Inbox и его курсор запрос не читает и не меняет.

Отдельная регрессия SQL-квитанций, **не** пилот: `python -B test_journal_postgres_fixture.py --pg-bin <локальный-каталог-bin-PostgreSQL>`. Запускать обычной учёткой на тестовой станции с доверенными `initdb`, `pg_ctl`, `postgres`, `psql`. Тест не принимает адрес или строку подключения: сам создаёт одноразовый PGDATA, базу и синтетические записи, слушает только временный loopback-порт, останавливает свой экземпляр. Проверено на PostgreSQL 17.12. В обычной команде `python -B -m unittest` БД не стартует. Результат не подтверждает миграции приложений или живое replay.

## Квитанция DO-P2/P4: версия единственного endpoint Messages

После ревью, на стабильном rollout и в заранее сверенном kube-context, снять три **read-only** JSON: Deployment `messages`; все pods `app.kubernetes.io/part-of=chat-sdd-pilot,app.kubernetes.io/component=messages` (не фильтровать только Ready); EndpointSlices `kubernetes.io/service-name=messages`. Во всех трёх запросах указывать namespace `chat-sdd-pilot`. Не публиковать raw Pod spec или секреты — передаётся только вывод проверки и время наблюдения.

`python -B check_messages_endpoint.py rust deploy.json pods.json slices.json` — перед остановкой Rust; та же команда с `dotnet` — после запуска .NET и до reconnect TE. Скрипт проверяет свежесть Deployment generation, ровно один живой pod/endpoint, `targetRef.uid` и адрес этого pod, закреплённый image ref, фактический `imageID` и явный `AuthMode=required` с `sdd-auth/signing-key` в Deployment и pod. Окружение контейнера в шаблоне и живом pod должно совпасть с рендером, включая обе строки подключения к `messages_sdd`, порядок подстановки пароля, адрес AccessControl и ссылку на его машинный JWT. Дополнительные `env`, `envFrom`, `command` или `args` — STOP: они могут изменить БД, адрес AccessControl или команду запуска даже при правильном digest. Значения переменных не выводятся. Статусы SSE 401/403/200 сами не отличают `.NET optional` от `required` на защищённом маршруте. При подмене `.NET e211…` резервным digest, остаточном pod или endpoint и расхождении UID — STOP. Сверить один и тот же Deployment UID и разные pod UID в двух квитанциях. Даже при совпавшем image ID шаблон и фактический pod не проходят при `hostNetwork`/`hostPID`/`hostIPC`/`hostPort`, дополнительных контейнерах или томах, включённой автоподстановке service-account token, смене `imagePullPolicy`, seccomp или появлении повышенных привилегий. Это сверка PodSpec, не проверка CNI и не доказательство отсутствия параллельных изменений. Сам скрипт не вызывает Kubernetes; эти три снимка не атомарны, поэтому при продолжающемся rollout их не использовать. Между версиями отдельно засвидетельствовать удаление прежнего pod и пустой endpoint; база/PVC и replay проверяются другими шагами.

Между версиями, после масштабирования до нуля, но **до** замены шаблона, снять свежую тройку JSON теми же запросами. `python -B check_messages_endpoint.py rust stopped-deploy.json stopped-pods.json stopped-slices.json --stopped-after rust-ready.json` проверяет согласованное контроллером новое поколение того же Deployment на прежнем digest, ноль реплик и отсутствие pod и endpoint, в том числе terminating. При переходе с начальной .NET на Rust использовать `dotnet` и её квитанцию готовности. `PASS` относится к этим локальным снимкам; до замены шаблона оператор контролирует их свежесть и исключает параллельное масштабирование. В журнал опыта передаётся квитанция, а не исходные Kubernetes JSON.

## Квитанция DO-P2: входы начальной подготовки PostgreSQL

После ревью, при PostgreSQL в нуле реплик, снять в `chat-sdd-pilot` только `ConfigMap postgres-init` и `PVC postgres`. `python -B check_postgres_storage.py bootstrap init.json claim.json` сверяет точный bootstrap-скрипт с рендером и требует ожидаемый `local-path` PVC в `Pending`, без привязки, селектора и источника данных. Сохранить выданную квитанцию (UID и SHA-256 скрипта) как `bootstrap-pass.json` для обеих фаз. Это проверка API-снимков, не доказательство пустого каталога или работы provisioner: после запуска снова сверить тот же UID, его привязку и SCRAM. При расхождении остановиться до запуска, не удалять автоматически новый или занятый том.

### Квитанция готового PostgreSQL pod до AccessControl

После запуска только PostgreSQL через проверенный `K` снять свежие `PVC postgres`, указанный в нём PV, pods с labels `app.kubernetes.io/part-of=chat-sdd-pilot,app.kubernetes.io/component=postgres` и `ConfigMap postgres-init`. Использовать `bootstrap-pass.json`, снятый до запуска, и сохранить `PASS` в `postgres-ready.json`:

```text
python -B check_postgres_storage.py ready claim.json volume.json postgres-pods.json init-current.json bootstrap-pass.json --run-id <UUID-опыта> --observed-at <ISO-8601-UTC>
```

Эта квитанция не требует работающего Messages. Проверяются точный binding PV/PVC, исходный bootstrap, один готовый PostgreSQL pod, закреплённый образ, окружение и изоляция: без host namespaces/host ports, дополнительных контейнеров, токена service account и посторонних томов. Проверяются только два предусмотренных монтирования; фактическое исполнение NetworkPolicy проверяется отдельно. Для SCRAM и SQL использовать только `postgresPodName` из этой квитанции и сверить `postgresPodUid` перед `exec`, а не `deployment/postgres` или Service. При замене pod, изменении UID или сомнении в свежести — STOP. Проверка UID отдельно от вызова `exec` не атомарна; параллельный rollout исключён. Сохранять квитанцию, не raw API-снимки.

## Квитанция DO-P2: разделение баз и ролей

После запуска только PostgreSQL на утверждённом пилоте, до старта AccessControl, запустить [read-only SQL](database_roles_witness.sql) через уже сверенный точный PostgreSQL pod, в базе `postgres` от `sdd_admin`: `psql -X -qAt -v ON_ERROR_STOP=1 -v system_id=<зафиксированный-system_identifier> -f database_roles_witness.sql`. Пароль передаётся только штатным приватным способом, не аргументом. Требовать единственную JSON-квитанцию `PASS`, совпавший system ID и `serverVersionNum` PostgreSQL 16 (`160000`–`169999`). `STOP`, пустой вывод, SQL-ошибка или иное семейство версии не пропускают следующий шаг. Код завершения `psql=0` сам по себе не означает `PASS`. Сохранить исходную квитанцию как `database-roles.json` для обеих фаз; она содержит `messagesDatabaseOid`.

Проверка читает настройки и каталоги без паролей и записей: владельцы `messages_sdd`/`access_sdd` совпадают со своими двумя LOGIN-ролями, обе базы принимают подключения, между ними нет эффективного `CONNECT`, нет `PUBLIC CONNECT`, членства сервисных ролей в других ролях или привилегий администрирования. `password_encryption=scram-sha-256` проверяется как настройка, не как доказательство фактического HBA-правила или формата уже сохранённого пароля. Успешные TCP-подключения обеих ролей и проверка отказа при неверном пароле остаются обязательными. Это не сверка содержимого БД или доступности SSE.

### TCP SCRAM: отдельная проверка обеих ролей

Только после ревью, внутри **точно сверенного PostgreSQL pod**, через `K exec -i pod/<проверенный-postgres-pod> -- sh -s` подать этот блок на stdin. Фиксированный loopback не использует Service или сеть приложений. `require_auth=scram-sha-256` [требует успешного обмена SCRAM у libpq](https://www.postgresql.org/docs/16/libpq-connect.html#LIBPQ-CONNECT-REQUIRE-AUTH), в отличие от `SELECT 1` без этого параметра. В закреплённом OCI `d0205a11…` метаданные указывают PostgreSQL `16.16-1.pgdg13+1`; строка `require_auth` есть в ARM64 ELF `libpq.so.5.19` (`452320ae…`). Это статическая сверка, не запуск бинарника. Если клиент не принимает опцию или обмен не подтверждён, не ослаблять проверку.

```sh
set +x
set -eu
export LC_ALL=C
unset PGSERVICE PGSERVICEFILE PGOPTIONS
login() {
    PGPASSWORD="$2" psql -X -qAtw -v ON_ERROR_STOP=1 \
        -d "host=127.0.0.1 hostaddr=127.0.0.1 port=5432 dbname=$1 user=$1 connect_timeout=2 require_auth=scram-sha-256 passfile=/dev/null" \
        -c 'SELECT current_user, pg_catalog.current_database();'
}
probe_role() {
    wrong='do168-deliberately-wrong-test-password'
    [ -n "$2" ] && [ "$2" != "$wrong" ] || return 1
    before=$(login "$1" "$2" 2>/dev/null) && [ "$before" = "$1|$1" ] || return 1
    if denied=$(login "$1" "$wrong" 2>&1); then return 1; fi
    case "$denied" in *"password authentication failed for user \"$1\""*) ;; *) return 1 ;; esac
    after=$(login "$1" "$2" 2>/dev/null) && [ "$after" = "$1|$1" ]
}
if probe_role messages_sdd "${MESSAGES_PASSWORD:-}" && probe_role access_sdd "${ACCESS_PASSWORD:-}"; then
    printf '%s\n' '{"result":"PASS","scope":"DO-P2/loopback-scram-only","roles":2}'
else
    printf '%s\n' '{"result":"STOP","scope":"DO-P2/loopback-scram-only"}'
    exit 1
fi
```

Сохранять только результат. При сетевой ошибке, непонятной или локализованной диагностике отрицательной пробы результат `STOP`, а не «пароль отклонён». Проба не проверяет HBA для других адресов, шифрование транспорта, приложение или SSE; она дополняет SQL-квитанцию выше и сетевую матрицу.

## Квитанция DO-P2/P4: тот же том PostgreSQL

После ревью, в сверенном kube-context, снять свежие снимки так же, как при проверке готового PostgreSQL pod. Перед остановкой Rust и после запуска .NET сохранить отдельные результаты `python -B check_postgres_storage.py snapshot claim.json volume.json postgres-pods.json messages-endpoint.json init-current.json bootstrap-pass.json postgres-ready.json --run-id <UUID> --observed-at <ISO-8601-UTC>`. `init-current.json` снимается заново для каждой фазы; `bootstrap-pass.json` и `postgres-ready.json` — одни и те же исходные квитанции. Проверяются UID PVC/PV, ConfigMap, PostgreSQL pod и ID контейнера с момента `ready`, а также свежая квитанция endpoint Messages своей фазы и время UTC. Это не доказывает непрерывную неизменность между снимками или какие байты прочитал entrypoint. Сохранять вывод проверки, не raw Pod spec.

`python -B check_postgres_storage.py compare storage-before.json storage-after.json` — STOP при повторном использовании одной квитанции, несовпадении опыта, времени или Messages-версий, пересоздании PVC/PV даже с теми же именами, смене PostgreSQL pod или перезапуске контейнера. Квитанции не подписаны, свежесть исходных захватов фиксирует оператор. Это проверка двух Kubernetes-снимков; она не заменяет `system_identifier` и точные записи A/B из БД и не проверяет работу SSE.

## Сводка передачи DO-P3/P4

Перед reconnect TE сохранить наблюдения в `timeline.json`: `runId`, `namespaceUid` из успешного отдельного создания namespace, `messagesDeploymentUid`, `rustPodUid`, `dotnetPodUid`, `rustAbsentAt` и `dotnetReadyAt`. Для `rust-stopped.json` и `dotnet-ready.json` передать в `check_messages_endpoint.py --observed-at` время завершения съёма каждой свежей тройки снимков Deployment, pods и EndpointSlices. После `PASS` перенести `observedAt` из соответствующей квитанции в timeline. Для каждого SQL-запроса сохранить в `journalWindows.rust` или `journalWindows.dotnet` поля `startedAt` непосредственно перед запросом, `finishedAt` после получения результата и `dbReceiptUtc` (точная копия `utc` из **этой** SQL-квитанции). Использовать единые часы оператора в UTC для всех отметок `*At`, включая снимки PVC/PV и сетевых объектов. При скачке часов оператора или отсутствии интервала не восстанавливать отметки по памяти. Время PostgreSQL сравнивается только между SQL-квитанциями, не с часами оператора.

`python -B check_rollback_handoff.py journal-before.json journal-after.json storage-before.json storage-after.json timeline.json rust-stopped.json dotnet-ready.json database-roles.json network-rust.json network-dotnet.json` сверяет журнал с исходной квитанцией DO-P2 по system ID и OID базы и связывает квитанции с **одним** UUID опыта и своими экземплярами Messages. `rust-stopped.json` — вывод `--stopped-after` для Rust; `dotnet-ready.json` — та же квитанция готового .NET endpoint, которую передавали при получении `storage-after.json`. Сверяются UID Deployment, оба pod UID, поколения, image pin/ID .NET и обе отметки `observedAt`. Ноль реплик относится к поколению строго между работающими Rust и .NET. Первое чтение SQL должно **завершиться до** подтверждения остановки Rust, второе — **начаться не раньше** готовности .NET; снимки тома должны быть на своей стороне перехода. Для [сетевых квитанций](operator-sequence.md#1-отдельная-postgresql-и-accesscontrol) проверяются те же границы по времени завершения снимка, UID namespace из timeline и неизменные UID всех семи объектов. Два совпавших снимка не доказывают непрерывное действие политик или доступность маршрутов. Квитанции не подписаны, отметки и свежесть снимков подтверждает оператор. Это `PASS` только передачи входов DO-P3/P4, не приёмка replay. Любая несогласованность — STOP перед reconnect, без заявления о потере B. Как проверять принятие A, считать SSE-кадры и фиксировать эффект клиента, определяет авторский план TE.
