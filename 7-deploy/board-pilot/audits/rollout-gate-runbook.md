# Операторский rollout-gate Board (read-only)

Назначение: проверить, что **целевая ревизия** deployment действительно выкатилась и
стабильно обслуживает трафик. Это операторская проверка @DO, **не** автоматический GO,
**не** разрешение менять shadow/prod и **не** замена `externalSync`/ролевым квитанциям.
Файлы: `rollout_gate.py`, офлайн-фикстуры `test_rollout_gate_offline.py`.
Только чтение через `kubectl`; никаких токенов, kubeconfig, signing key, записи в кластер
и секретов в Git.

## Ожидания цели (задаются для конкретной выкатки)

Скрипт **не зашивает** Epoch, ref, CardPaths, image/imageID. Обязательные env:

- `EXPECTED_BOARD_IMAGE`, `EXPECTED_BOARD_IMAGE_ID` — образ/imageID контейнера `board`;
- `EXPECTED_REPO_SYNC_IMAGE`, `EXPECTED_REPO_SYNC_IMAGE_ID` — образ/imageID контейнера `repo-sync`
  (**отдельно**; разные образы допустимы, если каждый совпадает со своей целью);
- `EXPECTED_RULES_EPOCH`, `EXPECTED_BRANCH`;
- `EXPECTED_CARD_PATHS_FILE` — путь к JSON-массиву **точных упорядоченных путей** из
  независимой закреплённой версии конфигурации цели (не из проверяемого deployment);
- `EXPECTED_EXTERNAL_SYNC_ENABLED=true|false`; при `true` — `EXPECTED_SOURCE_MODE`
  (`fetch-status-v1` или `legacy-marker-only`).

`EXPECTED_*_IMAGE_ID` берутся из сборки/реестра целевой ревизии (например,
`podman image inspect <image> --format '{{.Id}}'`) до выкатки, а не из проверяемого pod.

## CardPaths: только точное значение по индексу

Сверяются `Board__Projects__Chat__CardPaths__<i>` для всех ожидаемых i: пропуск индекса,
лишний/нечисловой ключ, дубль env-ключа, дубль в ожидаемом списке или замена любого пути
**FAIL**, даже если количество прежнее. Пустой ожидаемый список — FAIL.

## Идентичность и стабильность

Проверяется target revision (Deployment annotation), его ReplicaSet по revision, UID
Deployment/RS/pods, `generation`/`observedGeneration`, счётчики updated/ready/available,
отсутствие старых pods, Ready/restartCount=0 для `board` и `repo-sync`, точное совпадение
множества UID готовых target pods и UID в Service endpoints, image/imageID по каждому
контейнеру и config.

После первого валидного замера скрипт ждёт полный интервал `STABLE`; **оба замера**
должны иметь одинаковый fingerprint: `deployment UID`, `deployment generation`,
`revision`, `target RS UID`, множество UID готовых pods, множество UID endpoints.
Если идентичность изменилась (смена ревизии/RS/pods/endpoints), прежний интервал НЕ
засчитывается: скрипт начинает новый полный интервал в пределах общего `TIMEOUT`;
не успев — FAIL.

## Команда (пример для изолированного dev)

```bash
export NS=board-extsync-dev DEP=extsync-board
export TIMEOUT=120 STABLE=5
export EXPECTED_BOARD_IMAGE='localhost/board.api:arm64-<target-sha>'
export EXPECTED_BOARD_IMAGE_ID='sha256:<image-id-цели-board>'
export EXPECTED_REPO_SYNC_IMAGE='<image-id-цели-repo-sync>'
export EXPECTED_REPO_SYNC_IMAGE_ID='sha256:<image-id-цели-repo-sync>'
export EXPECTED_RULES_EPOCH='<ожидаемая-эпоха>'
export EXPECTED_BRANCH='<ожидаемый-ref>'
export EXPECTED_CARD_PATHS_FILE='/path/to/pinned-card-paths.json'
export EXPECTED_EXTERNAL_SYNC_ENABLED=true
export EXPECTED_SOURCE_MODE=fetch-status-v1   # только при enabled=true
python3 rollout_gate.py
echo rc=$?
```

Пример `pinned-card-paths.json`: `["path/0.md","path/1.md", ...]` — из независимого
закреплённого конфига цели; для другой выкатки/ревизии файл и значения меняются.

Для цели без externalSync: `EXPECTED_EXTERNAL_SYNC_ENABLED=false`, `EXPECTED_SOURCE_MODE`
не задаётся; скрипт требует отсутствия/выключенности sourceMode/enabled.

## rc и действия

- `0` — PASS; зафиксированная ревизия и fingerprint стабильны `STABLE`; это факт
  операторской проверки, не автоматическое GO/право менять shadow/prod.
- `1` — bounded-проверки не выполнены (path/config/image не совпали, pod NotReady/restart,
  ready/available не совпали, старые pods/endpoints, смена идентичности и т.п.).
- `2` — rollout status timeout/error или ошибка проверки.
- `64` — не заданы/невалидны ожидания цели.
- Любой ненулевой rc: STOP, rollout не принят; разобрать причину; откат — по монотонной
  Epoch-схеме (старые правила на новой эпохе, без отмены Git-закрытий), затем повторить
  gate и отдельную проверку externalSync/очередей.

После PASS отдельно проверяются `externalSync` (контракт @AR) и очереди ролей их
собственными профилями; `/hc=200` старого pod — доступность старой версии, не успешная
выкатка.

## Офлайн-фикстуры

```bash
python3 test_rollout_gate_offline.py
```

Проверяют без кластера: положительный кейс с **разными корректными** образами board и
repo-sync; замену пути при том же количестве; лишний индекс CardPaths; дубль в ожидаемом
списке; неверный образ sidecar; смену ревизии между замерами (fingerprint различается,
стабильный интервал не засчитывается).

## Ограничения

- Не меняет стратегию RollingUpdate/Recreate, не создаёт алертов/GO-порогов и не проверяет
  session isolation/broker.
- Не заменяет независимые ролевые квитанции; чужие токены/inbox не используются.
- Изолированный dev smoke `dcc45f7`: PASS → намеренно сломанный rollout → FAIL (`rc=1`) →
  `rollout undo` → PASS (см. `audit/board-extsync-dev-smoke` e209e83; в том срезе при fault
  endpoints были пусты, в более раннем прогоне старый pod ещё отдавал `/hc=200`, gate в обоих
  случаях FAIL).
