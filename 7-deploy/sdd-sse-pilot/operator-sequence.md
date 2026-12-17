# DO-168 — последовательность оператора после совместного ревью

**Пока только план.** Ничего из этого ранбука не выполнять до явного решения @AR по двум авторским Git-ревизиям DO-168 и TE-002. Сохранить ссылку на решение, обе ревизии, согласованное окно, идентификатор опыта и пару digest. Текущая проверяемая пара: Rust `9507…` → прежний .NET `e211…`. `2bf8158a…` не является запасной кнопкой этого опыта. Ранбук не берёт задачу за TE и не определяет её способ подсчёта эффекта.

## 0. Привязка окружения

- Сверить четыре файла с [OCI-lock](https://github.com/Ekstrem/Chat/blob/b75935499fc4d43ca744c97ba0f88fda898ba729/7-deploy/board-pilot/audits/do-168-image-review-lock.json) и [порядком staging](image-staging.md). Разрешить четыре точные ссылки в CRI целевого `k3s-server`, до запуска получить 4×PASS `check_local_images.py --verify-layer-bytes --snapshotter <проверенный-CRI-snapshotter> --json`; `listing-only` и `not-checked` недостаточны. Существующие теги/образы не менять. Убедиться, что целевой kube-context ведёт к согласованному dev, а `chat-sdd-pilot` не существует. Если namespace уже есть или контекст неоднозначен — STOP, не «усыновлять» его и не чистить.
- Следующие примеры — отдельные контрольные блоки, не общий исполняемый скрипт. `PILOT_CONTEXT` заполняет оператор после независимой сверки API-сервера и узла. Не переключать глобальный kube-context и не подставлять текущий контекст по умолчанию. Все namespaced вызовы проходят через `K` с проверкой UID созданного namespace:

```bash
K_api() { kubectl --context "${PILOT_CONTEXT:?reviewed dev context is required}" "$@"; }
K_pilot_uid_valid() { [[ "$1" =~ ^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$ ]]; }
K() {
    local actual_uid
    if ! K_pilot_uid_valid "${PILOT_NAMESPACE_UID:-}" ||
        ! actual_uid=$(K_api get namespace chat-sdd-pilot -o 'jsonpath={.metadata.uid}') ||
        [ "$actual_uid" != "$PILOT_NAMESPACE_UID" ]; then
        printf '%s\n' 'STOP: chat-sdd-pilot namespace UID not verified' >&2
        return 1
    fi
    K_api --namespace chat-sdd-pilot "$@"
}
```

Выполнить рендер `bootstrap`, `dotnet`, `rust` в три локальных JSON без секретов. Проверить, что все объекты относятся к `chat-sdd-pilot` и все Deployment содержат `replicas: 0`. Не применять документ, в котором изменился хотя бы один pin или scope. `base` содержит Namespace и годится для просмотра и сверки схемы, **не для пакетного `create`**.

## 1. Отдельная PostgreSQL и AccessControl

1. Создать namespace **отдельным запросом** и использовать UID из его ответа. При `AlreadyExists`, таймауте или пустом UID не применять `bootstrap.json` и не подхватывать найденный namespace по имени. Создание Namespace внутри списка подвержено частичному выполнению: ошибка одного объекта не защищает последующие.

```bash
K_bootstrap_pilot() {
    if [ -n "${PILOT_NAMESPACE_UID:-}" ]; then
        printf '%s\n' 'STOP: a namespace UID is already recorded; do not retry bootstrap' >&2
        return 1
    fi
    local created_uid
    if ! created_uid=$(K_api create namespace chat-sdd-pilot -o 'jsonpath={.metadata.uid}') ||
        ! K_pilot_uid_valid "$created_uid"; then
        printf '%s\n' 'STOP: namespace creation did not return a confirmed UID' >&2
        return 1
    fi
    PILOT_NAMESPACE_UID=$created_uid
    K create -f bootstrap.json
}
K_bootstrap_pilot
```

Продолжать только при коде `0`. Сохранить UID созданного namespace для следующей фазы и уборки: он сохраняется в shell и при ошибке пакетного `create`, если первоначальный ответ о создании namespace был однозначным. При частичном bootstrap остановиться и перечислить созданные точные ресурсы; не сбрасывать UID ради повторного запуска. Если ответ о создании namespace был неопределённым, не брать UID из последующего поиска по имени. В новом локальном каталоге квитанций получить полные, нефильтрованные списки **только** NetworkPolicy и Services пилота. Отдельная NetworkPolicy может добавить разрешённые потоки, поэтому выборка только по именам или меткам недостаточна:

```bash
K get networkpolicy -o json > policies.json &&
K get services -o json > services.json &&
K_api get namespace chat-sdd-pilot -o json > namespace.json &&
observed_at=$(date -u +%Y-%m-%dT%H:%M:%SZ) &&
python3 -B check_network_objects.py namespace.json policies.json services.json --namespace-uid "$PILOT_NAMESPACE_UID" \
    --run-id "$PILOT_RUN_ID" --phase bootstrap --observed-at "$observed_at" > network-bootstrap.json
```

`PILOT_RUN_ID` — ранее согласованный UUID опыта. Требовать `PASS`: четыре политики и три ClusterIP Service совпадают с рендером. Снимки не атомарны, UID проверяется до namespaced вызовов и на последнем снимке; не выполнять параллельных изменений namespace. Это проверка API-объектов, не проверка CNI, фактического трафика или иных средств публикации вне этих списков. Сохранить UID объектов и ClusterIP каждого Service. В каждой фазе сначала получить квитанцию готового endpoint, затем с тем же UUID снять `--phase rust` в `network-rust.json` или `--phase dotnet` в `network-dotnet.json`, и только после этого выполнять HTTP-проверку SSE с JWT. В Rust общий сетевой снимок также должен предшествовать NET-01–06; в .NET — контрольному reconnect. При расхождении — `STOP`, не удалять неожиданные объекты без отдельного разбора.

2. По [подготовке credentials](README.md#локальная-подготовка-пилотных-учётных-данных) получить два новых строго пилотных Secret. Применить в зафиксированный namespace без вывода тел. Срок машинного JWT должен пережить опыт; никакого `AuthMode=bypass` при истечении.
3. До первого запуска PostgreSQL снять read-only снимки `ConfigMap postgres-init` и `PVC postgres` через проверенный `K`. Получить `PASS` от [проверки начальных входов](README.md#квитанция-do-p2-входы-начальной-подготовки-postgresql), сохранить UID PVC. Не использовать привязанный или восстановленный том. Затем поднимать по одному компоненту, не раньше готовности предыдущего:

```bash
K scale deployment/postgres --replicas=1 && K rollout status deployment/postgres --timeout=120s
```

Перед запуском `access`: получить [квитанцию точного PostgreSQL pod и тома](README.md#квитанция-готового-postgresql-pod-до-accesscontrol), сохранить её для обеих фаз. Через этот pod получить [PASS двух TCP SCRAM-подключений и отказов на неверные пароли](README.md#tcp-scram-отдельная-проверка-обеих-ролей). Зафиксировать `system_identifier`, PVC UID и привязанный PV UID. На том же сервере получить [read-only PASS разделения двух ролей и баз](README.md#квитанция-do-p2-разделение-баз-и-ролей). При частичном bootstrap не очищать PVC автоматически. Только после этого:

```bash
K scale deployment/access --replicas=1 && K rollout status deployment/access --timeout=120s
```

Сетевые контроли выполнять только в пилоте по [матрице DO-P2](network-witness.md), окончательную сверку — после запуска Rust, до передачи стенда. Отдельный `CanWrite` preflight описан в [README](README.md#проверка-готовности-do-p2-машинный-jwt-и-canwrite).

## 2. Схема .NET, затем готовность Rust

Сначала поставить `dotnet.json` с `replicas: 0`, проверить pin `e211…`, поднять одну реплику. Дождаться миграций и health (**без** отправки A/B, паблишеров или рабочих подписок), сохранить квитанцию готовности `.NET` и получить [read-only PASS уникального CorrelationToken](README.md#квитанция-do-p2-уникальность-correlationtoken) с исходными `system_identifier` и `messagesDatabaseOid` из `database-roles.json`. Одного имени индекса или health недостаточно. Затем остановить Deployment Messages перед сменой шаблона:

```bash
K scale deployment/messages --replicas=0
K get deployment/messages -o json
K get pods -l app.kubernetes.io/part-of=chat-sdd-pilot,app.kubernetes.io/component=messages -o json
K get endpointslices -l kubernetes.io/service-name=messages -o json
```

Продолжать только после `PASS` в режиме `--stopped-after` [проверки endpoint](README.md#квитанция-do-p2p4-версия-единственного-endpoint-messages): пустые списки без согласованного контроллером поколения остановки недостаточны. Затем поставить `rust.json` также с `replicas: 0`, сверить `9507…`, поднять одну реплику и дождаться rollout. Для одного и того же Deployment сохранить UID; доказать запуск именно Rust по единственному endpoint, pod UID, фактическому `imageID`, `AuthMode=required` и ссылке на Secret. Не сохранять raw JSON с переменными и не публиковать его в Git. Сохранить `rust-ready.json` с `--observed-at` и получить `admission-rust.json` по [проверке SSE](README.md#проверка-готовности-do-p2-только-заголовки-sse): 401/403/200 и `text/event-stream` только через localhost и проверенный pod без `Last-Event-ID`. Отдельно проверить штатную доступность AccessControl из сети Messages, не делая send A/B.

На той же `messages_sdd` получить [read-only PASS истории Rust read-store](README.md#квитанция-do-p2-история-rust-read-store) с checksum из закреплённого ELF. Без него не передавать стенд для A/B; не править историю SQLx вручную.

**Готовность к передаче TE** — согласованная пара, 4×CRI PASS, неизменная тестовая PostgreSQL, зафиксированные живые контроли изоляции, одна работающая Rust-реплика и авторизованный SSE. До передачи получить [общую офлайн-сверку NET-01–06](network-witness.md#общая-сверка-перед-передачей-rust-в-опыт) для одного опыта, общих снимков и согласованного окна. `STOP` или отсутствие живого наблюдения не пропускает передачу; одна офлайн-квитанция не подтверждает CNI. Записать время, namespace/UID, источник данных и результаты DO-P1/P2, включая обе проверки схемы. Это готовность входов, не результат replay.

До A/B получить [отдельный CanWrite для пары `Chat`](README.md#проверка-готовности-do-p2-машинный-jwt-и-canwrite) и сохранить `chat-canwrite.json`. Синхронизировать шкалу наблюдений DO/TE до опытного подключения Rust: нужно зафиксировать закрытие подписки, начало отправки B и получение его успешного ответа с `messageIdB` в [timeline](README.md#сводка-передачи-do-p3p4), а не проставлять отметки после возврата.

## 3. Стык DO/TE при согласованном опыте

- После disconnect и B от TE, пока Rust ещё работает, получить read-only квитанцию [журнала A/B](README.md#квитанция-do-p3p4-факт-записи-ab-в-общей-бд), затем свежую квитанцию [endpoint](README.md#квитанция-do-p2p4-версия-единственного-endpoint-messages) и квитанцию [тома](README.md#квитанция-do-p2p4-тот-же-том-postgresql). Для **обоих** чтений журнала фиксировать начало/окончание и полученную SQL-отметку по [формату timeline](README.md#сводка-передачи-do-p3p4). До остановки требовать `PASS` от `check_rollback_handoff.py before-stop` и сохранить `before-stop.json` с `inputsSha256` для итоговой сводки. Команда сверяет в том числе свежий `storage-before.json` с исходным `postgres-ready.json`. Остальные предпосылки остаются обязательными. При `STOP` не переходить на .NET и не досылать B.
- Закрыть Rust port-forward, снова масштабировать только Messages до нуля и получить `PASS` в режиме `--stopped-after` с квитанцией работающего Rust. Для подтверждённой остановки Rust и готового endpoint .NET сохранить отдельные квитанции с `--observed-at`, как в [формате передачи](README.md#сводка-передачи-do-p3p4). Поставить `dotnet.json` с нулём реплик, сверить `e211…`, затем поднять ровно одну реплику. PostgreSQL и AccessControl не заменять. После rollout сверить тот же Deployment UID и новый .NET pod UID, тот же PVC/PV и `system_identifier`, те же A/B и Service endpoint именно нового pod. Любое расхождение — STOP, не retry через новое сообщение.
- Открыть **новый** forward командой `K port-forward --address 127.0.0.1 pod/<точный-проверенный-dotnet-pod> 18180:8080`. Forward на Service никогда не перепривязывать по предположению; сохранить HTTP-наблюдение без `Last-Event-ID`, затем снять тот же готовый endpoint повторно и сохранить подтверждённый `admission-dotnet.json` по инструкции допуска SSE. Пробная подписка закрывается по заголовкам. [Свести квитанции DO-P3/P4](README.md#сводка-передачи-do-p3p4) по одному UUID опыта и порядку фаз, передать TE .NET pod/digest, времена, идентификаторы A/B, исходный `eventId(B)`, результат предпосылок. Только затем TE проводит согласованную контрольную пробу. Новый send B, переписывание JSON, история/inbox и resync не подменяют replay.
- В сдаче отдельно фиксировать невалидные предусловия, отказ позиции A, полное/неполное окно, A/B-кадры и эффект. Если B не пришла после принятой A и полного окна, SSE DoD не пройден; [риск camelCase](https://github.com/Ekstrem/Chat/blob/615befdabdb71fb26d2b0483436a081565d25217/7-deploy/board-pilot/audits/do-168-legacy-json-case-20261215.md) остаётся гипотезой причины до живого подтверждения. Не объявлять отрицательный тест готовностью безопасного возврата.

## 4. Завершение

После передачи несекретной квитанции остановить forwards и workload. Удалять только по записанному UID `chat-sdd-pilot`: проверка через GET нужна оператору, а `DeleteOptions.preconditions.uid` проверяется API-сервером **в самом запросе**, даже если namespace пересоздали между GET и DELETE. Не заменять на удаление по имени.

```bash
K_delete_pilot() {
    local uid=${PILOT_NAMESPACE_UID:-} current
    if ! K_pilot_uid_valid "$uid" ||
        ! current=$(K_api get namespace chat-sdd-pilot -o 'jsonpath={.metadata.uid}') ||
        [ "$current" != "$uid" ]; then
        printf '%s\n' 'STOP: cleanup UID not verified' >&2
        return 1
    fi
    printf '{"apiVersion":"v1","kind":"DeleteOptions","preconditions":{"uid":"%s"}}\n' "$uid" |
        K_api delete --raw /api/v1/namespaces/chat-sdd-pilot -f -
}
```

Вызвать `K_delete_pilot` только после проверки остатков и сохранения квитанций. Любой конфликт UID или неопределённый ответ — STOP, не повторять без предусловия. Удаление асинхронно: проверить исчезновение именно ожидаемого UID и очистку **только известного** PV с `Delete`; не удалять PV с другим `claimRef`, не снимать finalizers вручную. Не делать prune и не удалять общие image refs. Закрыть тестовые credentials и убрать свои точные частные временные каталоги. Активный Board, существующий `chat-k3s`, рабочий DSH и prod вне ранбука.
