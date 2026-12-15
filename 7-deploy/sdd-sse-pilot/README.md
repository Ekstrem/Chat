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
5. Контрольный опыт и возврат — по двум рассмотренным планам. До остановки Rust связать `messageId(A/B)` с `Id`, `Sequence` в durable log и сохранить проверяемую запись B. Закрыть Rust port-forward, остановить Rust и проверить отсутствие его pod/endpoints; переключить тот же Deployment на .NET с 0 реплик, затем поднять один экземпляр. После возврата подтвердить тот же PostgreSQL/PVC и исходный B. Прежний `port-forward service/messages` выбирает pod при старте и не перепривязывается к новому pod: запустить новый loopback forward к **точному проверенному .NET pod**, проверить `/hc`+SSE admission без `Last-Event-ID` и закрыть этот пробный поток. Если туннель старый или оборван, это STOP инфраструктуры, не потеря replay. Окно TE начинается только на отдельном новом подключении с `Last-Event-ID=eventId(A)`; не повторять send B и не выдавать dedup синтетического потребителя за wake рабочего DSH.
6. После опыта сохранить несекретную квитанцию версий, endpoint, времён, A/B и результатов. Убирать только точные ресурсы `chat-sdd-pilot`; заранее сверить политику удаления PV и убрать остаточные тестовые credentials. Не удалять PVC до сохранения квитанции и окончания сверок.

## Локальная подготовка пилотных учётных данных

Только **после обоих ревью** на доверенной Linux-станции оператора: `python3 -B prepare_pilot_credentials.py init` создаёт новый каталог `/tmp/do168-credentials-…` (0700) и два файла `sdd-db.json`, `sdd-auth.json` (0600). Поддерживается только `chat-sdd-pilot`; каждый запуск `init` выдаёт отдельные парольные значения, signing key и машинный JWT. В stdout выводится путь, не значения. Скрипт сам не обращается к API, не применяет Secrets и не меняет чужие токены. Сгенерированные файлы не хранить в Git или логах. Перед применением проверить kube-context и namespace; сразу до подъёма стенда проверить, что двухчасовой TTL машинной identity покрывает опыт.

Когда Services уже готовы, `python3 -B prepare_pilot_credentials.py probe <частный каталог>` выпускает 15-минутные JWT **только** для процедур DO-P2, без смены signing key и машинного JWT. Он создаёт новый файл `probe-….env` с режимом 0600; передавать эти переменные в проверки только локально, без трассировки shell и без копирования в профиль. Роли A/B согласуются с планом TE и этим шагом не назначаются. Для работы на другой операторской станции передавать только необходимые пробные данные через разрешённый защищённый канал. По окончании убрать секреты и точный временный каталог после проверки пути.

## Проверка готовности DO-P2: только заголовки SSE

После ревью и проверки единственного endpoint на нужном pod оператор открывает локальный port-forward `127.0.0.1:18180` к `service/messages:8080` **только** в `chat-sdd-pilot`. Проверка не умеет обнаруживать неверно направленный port-forward: сначала сверить kube-context, namespace, pod и его образ.

Для `python -B check_sse_ready.py` нужны два отдельно выпущенных JWT изолированного контура в переменных процесса `SDD_PROBE_JWT` и `SDD_OTHER_PRODUCT_JWT`. Их не указывать в команде, не писать в файлы/логи и удалить по окончании. Пробные JWT: `iss=aud=chat`, `role=@SDDProbe`, `kind=agent`, продукты соответственно `SddReplayPilot` и `SddReplayControl`, остаток TTL не больше 15 минут. Локальная сверка claims отсекает рабочие и сервисные identities, но не проверяет подпись — это делает проверяемый сервер. Эти продукты нужны для проверки допуска SSE и не определяют идентификаторы опыта TE.

Проверка делает только `GET /hc` (200) и три `GET /notifications/stream` (без JWT → 401, другой продукт → 403, свой продукт → 200 + `text/event-stream`). На положительный ответ даётся socket timeout 25 секунд, чтобы дождаться заголовков, даже если они приходят с heartbeat. Код не посылает `Last-Event-ID`, не читает SSE-кадры, не следует редиректам и не делает `send` или `inbox`. Выход показывает коды/результат без токенов. Это одна проверка готовности транспорта и обязательной авторизации, **не** проверка AccessControl для записи и **не** доказательство replay или wake.

## Проверка готовности DO-P2: машинный JWT и CanWrite

После ревью оператор отдельно проверяет port-forward `127.0.0.1:18182` к `service/access:8092` именно в `chat-sdd-pilot` и запускает `python -B check_access_ready.py`. В переменной процесса `SDD_ACCESS_SERVICE_JWT` — тот же тестовый JWT, что в `sdd-auth/access-service` у обеих версий Messages (`iss=aud=chat`, `product=SddReplayPilot`, `role=@service`, `kind=service`, остаток TTL не больше двух часов). `SDD_OTHER_PRODUCT_JWT` — ранее описанный короткоживущий агентский control JWT. Не выводить оба токена и не передавать через аргументы CLI. Это выделенная пара проверки; она не навязывает TE роли и идентификаторы A/B. Срок машинного JWT должен покрывать согласованный опыт; истечение — STOP, не причина переключаться на bypass.

Только read-only `GET /access/can-write`: без JWT → 401, с агентом контрольного продукта для субъекта пилота → 403, с машинным JWT для записи внутри продукта → 200/`allowed:true`, а в другой синтетический продукт без grant → 200/`allowed:false`. Ответ HTTP 200 без ожидаемого логического `allowed` не проходит. Код не создаёт grants, не посылает сообщений и не раскрывает ответы с токенами или другими данными. Успех проверяет endpoint и валидность тестовой identity, но не сетевой путь **из пода Messages** и не фактическую отправку A/B; их подтверждают отдельные шаги рассматриваемых планов.

## Квитанция DO-P3/P4: факт записи A/B в общей БД

Только после ревью выполнить [read-only запрос](journal_witness.sql) дважды с **одним набором входов**: пока Rust ещё работает после записи B и после того, как .NET стал единственным endpoint, но до reconnect TE. Подключение только к `messages_sdd` точного тестового экземпляра под его отдельной идентичностью `sdd_admin`; не брать параметры подключения из рабочих профилей. Для `psql -X -qAt -v ON_ERROR_STOP=1` оператор передаёт `-v` с **несекретными** `run_id`, `system_id` (из квитанции подготовки этой PostgreSQL), `product`, `recipient` (точный адрес в pointer), `message_a`, `message_b`, `event_a` (SSE ID A, не ID сообщения). UUID опыта и пары A/B согласуются с планом TE. SQL не возвращает текст сообщений или полный payload; он выводит один JSON с выбранными идентификаторами и позициями либо ничего при несовпавшей БД/идентичности.

Сохранить stdout каждого запроса в отдельную квитанцию. До остановки Rust получить `PASS` от `python -B compare_journal.py before.json`; отсутствие, неоднозначность или неверный порядок A/B — **STOP до переключения**. После возврата `python -B compare_journal.py before.json after.json` проверяет ту же БД/систему/подписку, исходные `eventId(A/B)` и позиции, затем отдаёт TE исходный `eventId(B)` для сверки с потоком. Оператор отдельно фиксирует время и pod/endpoint каждой версии и факт, что запись B сделана после disconnect. Сам JSON не доказывает момент остановки Rust, версию endpoint, SSE replay или эффект клиента. Inbox и его курсор запрос не читает и не меняет.

## Квитанция DO-P2/P4: версия единственного endpoint Messages

После ревью, на стабильном rollout и в заранее сверенном kube-context, снять три **read-only** JSON: Deployment `messages`; все pods `app.kubernetes.io/part-of=chat-sdd-pilot,app.kubernetes.io/component=messages` (не фильтровать только Ready); EndpointSlices `kubernetes.io/service-name=messages`. Во всех трёх запросах указывать namespace `chat-sdd-pilot`. Не публиковать raw Pod spec или секреты — передаётся только вывод проверки и время наблюдения.

`python -B check_messages_endpoint.py rust deploy.json pods.json slices.json` — перед остановкой Rust; та же команда с `dotnet` — после запуска .NET и до reconnect TE. Скрипт проверяет свежесть Deployment generation, ровно один живой pod/endpoint, `targetRef.uid` и адрес этого pod, закреплённый image ref, фактический `imageID` и явный `AuthMode=required` с `sdd-auth/signing-key` в Deployment и pod. Статусы SSE 401/403/200 сами не отличают `.NET optional` от `required` на защищённом маршруте. При подмене `.NET e211…` резервным digest, остаточном pod или endpoint и расхождении UID — STOP. Сверить один и тот же Deployment UID и разные pod UID в двух квитанциях. Сам скрипт не вызывает Kubernetes; эти три снимка не атомарны, поэтому при продолжающемся rollout их не использовать. Между версиями отдельно засвидетельствовать удаление прежнего pod и пустой endpoint; база/PVC и replay проверяются другими шагами.

Между версиями, после масштабирования до нуля, но **до** замены шаблона, снять свежую тройку JSON теми же запросами. `python -B check_messages_endpoint.py rust stopped-deploy.json stopped-pods.json stopped-slices.json --stopped-after rust-ready.json` проверяет согласованное контроллером новое поколение того же Deployment на прежнем digest, ноль реплик и отсутствие pod и endpoint, в том числе terminating. При переходе с начальной .NET на Rust использовать `dotnet` и её квитанцию готовности. `PASS` относится к этим локальным снимкам; до замены шаблона оператор контролирует их свежесть и исключает параллельное масштабирование. В журнал опыта передаётся квитанция, а не исходные Kubernetes JSON.

## Квитанция DO-P2/P4: тот же том PostgreSQL

После ревью, в сверенном kube-context, снять `PVC postgres` в `chat-sdd-pilot`, только тот `PV`, который назван в `PVC.spec.volumeName`, и pods `app.kubernetes.io/part-of=chat-sdd-pilot,app.kubernetes.io/component=postgres` в этом namespace. Не просматривать остальные PV. Перед остановкой Rust и после запуска .NET сохранить отдельные результаты `python -B check_postgres_storage.py snapshot claim.json volume.json postgres-pods.json messages-endpoint.json --run-id <UUID> --observed-at <ISO-8601-UTC>`. Передаются свежий результат проверки endpoint для соответствующей фазы, один UUID опыта и фактическое время UTC наблюдения Kubernetes-снимков. Проверяются Bound PVC/PV по `claimRef.uid`, закреплённый образ PostgreSQL и монтирование `PGDATA` на нужный PVC. Сохранять вывод проверки, не raw Pod spec.

`python -B check_postgres_storage.py compare storage-before.json storage-after.json` — STOP при повторном использовании одной квитанции, несовпадении опыта, времени или Messages-версий, пересоздании PVC/PV даже с теми же именами, смене PostgreSQL pod или перезапуске контейнера. Квитанции не подписаны, свежесть исходных захватов фиксирует оператор. Это проверка двух Kubernetes-снимков; она не заменяет `system_identifier` и точные записи A/B из БД и не проверяет работу SSE.

## Сводка передачи DO-P3/P4

Перед reconnect TE сохранить несекретную временную отметку наблюдений в `timeline.json`: `runId`, `messagesDeploymentUid`, `rustPodUid`, `dotnetPodUid`, `rustAbsentAt` (Rust pod и endpoint отсутствуют), `dotnetReadyAt` (ровно один проверенный endpoint .NET). Время указывать в UTC, проверить согласованность часов PostgreSQL и оператора. Файл фиксирует наблюдения оператора, не создаётся по предположению из команд переключения.

`python -B check_rollback_handoff.py journal-before.json journal-after.json storage-before.json storage-after.json timeline.json rust-stopped.json` повторяет обе независимые сверки и дополнительно проверяет, что они относятся к **одному** UUID опыта и своим экземплярам Messages. `rust-stopped.json` — вывод `--stopped-after` для Rust. Должны совпасть UID Deployment, прежний pod и поколение до остановки; подтверждённый ноль реплик относится к поколению строго между работающими Rust и .NET. Обе первые квитанции предшествуют подтверждённому отсутствию Rust, обе вторые — не раньше готовности .NET. Квитанции не подписаны, отметки времени привязывает оператор. Это `PASS` только передачи входов DO-P3/P4, не приёмка replay. Любая несогласованность — STOP перед reconnect, без заявления о потере B. Как проверять принятие A, считать SSE-кадры и фиксировать эффект клиента, определяет авторский план TE.
