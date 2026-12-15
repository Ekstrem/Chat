# Операторский rollout-gate Board (read-only)

Назначение: проверить, что **целевая ревизия** deployment действительно выкатилась и
стабильно обслуживает трафик. Это операторская проверка @DO, **не** автоматический GO,
**не** разрешение менять shadow/prod и **не** замена `externalSync`/ролевым квитанциям.
Скрипт: `rollout_gate.py` (рядом в этом каталоге). Только `kubectl`-чтение; без токенов,
kubeconfig, signing key и без записи в кластер; в Git не кладём секреты.

## Что проверяется

1. Ограниченное ожидание `kubectl rollout status deployment/<dep> --timeout=<T>`; таймаут/ошибка
   → `rc=2`, STOP.
2. `observedGeneration == generation`; `updatedReplicas`, `readyReplicas`, `availableReplicas`
   равны `spec.replicas`; `unavailableReplicas=0`.
3. Целевой ReplicaSet определяется по revision текущего deployment; проверяются его
   `spec.replicas`, `status.readyReplicas` и pods с его `pod-template-hash`.
4. В целевом ReplicaSet и target pods заданные **для этой выкатки**:
   - образ и `imageID` (`EXPECTED_IMAGE`, `EXPECTED_IMAGE_ID`);
   - `RulesEpoch` (монотонный), `Branch`, число `CardPaths`;
   - `ExternalSyncEnabled` и (если включён) `ExternalSyncSourceMode`.
   Значения **не зашиты** в скрипт: Epoch, ref, CardPaths, imageID и режим задаются целью
   конкретной выкатки. Значение 1/9 — пример dev-прогона, не константа.
5. Все target pods Running; контейнеры `board` и `repo-sync` Ready, `restartCount=0`;
   старых ревизий среди pods нет; Service endpoints указывают ровно на target pods.
6. Те же проверки повторяются через `STABLE` секунд; только затем PASS.
7. После PASS отдельно проверяются `externalSync` (по контракту @AR) и очереди ролей
   их собственными профилями. `/hc=200` от старого pod — доступность старой версии,
   не успешная выкатка.

## Команды (пример для изолированного dev)

```bash
export NS=board-extsync-dev DEP=extsync-board
export TIMEOUT=120 STABLE=5
export EXPECTED_IMAGE='localhost/board.api:arm64-<target-sha>'
export EXPECTED_IMAGE_ID='sha256:<image-config-digest-из-сборки-цели>'
export EXPECTED_RULES_EPOCH='<ожидаемая-эпоха>'
export EXPECTED_BRANCH='<ожидаемый-ref>'
export EXPECTED_CARD_PATHS='<ожидаемое-число-путей-манифеста>'
export EXPECTED_EXTERNAL_SYNC_ENABLED=true
export EXPECTED_SOURCE_MODE=fetch-status-v1   # только при enabled=true
python3 rollout_gate.py
echo rc=$?
```

Для цели без externalSync: `EXPECTED_EXTERNAL_SYNC_ENABLED=false`, `EXPECTED_SOURCE_MODE`
не задаётся; скрипт потребует отсутствия/выключенности sourceMode.

`EXPECTED_IMAGE_ID` берётся из сборки/реестра для целевой ревизии (например, из
`podman image inspect <image> --format '{{.Id}}'` до выкатки), а не из проверяемого pod,
чтобы проверка не была циклической.

## rc и действия

- `0` — PASS (все проверки и стабильное повторение); это факт операторской проверки,
  а не автоматическое разрешение на GO/изменение shadow/prod.
- `1` — bounded-проверки не выполнены (например, target pod NotReady/restart,
  updated/ready/available не совпали, old pod/endpoint остался).
- `2` — rollout status timeout/error или ошибка проверки.
- `64` — не заданы обязательные ожидания цели (скрипт не подставляет 1/9 по умолчанию).
- Любой ненулевой rc: STOP, не принимать rollout, разобрать причину; откат — по
  монотонной Epoch-схеме (старые правила на новой эпохе, без отмены Git-закрытий),
  затем повторить gate и сверку `externalSync`/очередей.

## Ограничения

- Скрипт не меняет стратегию RollingUpdate/Recreate, не создаёт алертов, не вводит
  порогов и не проверяет session isolation/broker.
- Не заменяет независимые квитанции ролей по их `my-actions`; чужие токены/inbox не
  используются.
- Изолированный dev smoke на `dcc45f7` (`audit/board-extsync-dev-smoke`,
  commit `e209e8370ab710ca0176811e73444af68b009e19`): PASS → намеренно сломанный rollout
  → FAIL (`rc=1`) → `rollout undo` → PASS. В том срезе при fault endpoints были пусты,
  в более раннем прогоне старый pod ещё отдавал `/hc=200`; в обоих случаях gate FAIL.
