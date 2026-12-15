# Board-пилот: проверяемый сигнал последнего успешного внешнего fetch

Кандидат по `DO-162` (поручение @AR `865de865`). Изменение относится только к
наблюдаемости внешней git-синхронизации; API, manifest, `RulesEpoch`, PostgreSQL,
образ и прод не меняются. Credentials не содержит. **На действующем стенде не
применялось** — проверено на изолированной копии, стенд не останавливался.

## Проблема

`freshness` Board считается по локальному опросу (`LastSuccessfulCheckAt`,
интервал `BoardPoller` 30с) и **не зависит от внешнего fetch**. Если fetch
остановился/сломался, локальный ref стоит, Board продолжает успешно его читать,
`freshness=fresh` и `lastCheckedAt` обновляются бесконечно; `snapshot.commitSha`
просто перестаёт двигаться. Нужен отдельный сигнал последнего успешного fetch.

## Предложение: метка после `rc=0`

Скрипт `repo-sync.sh` (сайдкар `repo-sync` в поде Board):
- цикл `git -C <repo> fetch --prune <remote> "+refs/heads/*:refs/heads/*"`;
- **только** при `rc=0` и успешной проверке нужного ref (`git rev-parse --verify
  refs/heads/<branch>^{commit}`) атомарно пишется файл
  `/git/chat.git/.last-fetch-ok`:
  `2026-12-14T16:54:22Z ref=<branch> sha=<commit> fetch_rc=0`;
- успех записи учитывается явно: `printf ... > tmp && mv tmp SIGNAL`; если запись или
  rename не удались, метка не считается успешной и в stderr пишется
  `repo-sync: signal write/rename failed for <SIGNAL> at <UTC>; signal NOT updated`;
- ошибка fetch и отсутствие целевого ref логируются отдельно:
  `git fetch failed at <UTC>` и `fetch rc=0 but ref refs/heads/<branch> not found at <UTC>`;
  в обоих случаях метка **не обновляется**;
- локальный опрос Board эту метку не трогает — сигнал независим от `freshness`;
- метка лежит на том же volume, что и bare-клон; Board монтирует его read-only,
  поэтому читает её, но не пишет.

Проверка оператором (без чужих credentials; только собственный/операторский доступ):
```bash
kubectl -n chat-board-pilot exec <pod> -c board -- cat /git/chat.git/.last-fetch-ok
# возраст метки: если > согласованного окна — @DO сообщает STOP координатору (@LM)
```
Сравнивать с `date -u`; окно и ответственного за возобновление согласовать с @LM
(предложение для обсуждения: 5 циклов = 5 мин при INTERVAL=60с). По STOP: сверка
git и возврат к прежней адресации Chat; это **не** обязательное отключение прокси
или откат манифеста. Действующий стенд без такого решения не останавливается.

Подключение (в следующей ревизии, по решению @LM/@AR):
- ConfigMap с `repo-sync.sh`, mount в `/opt/repo-sync`;
- сайдкар: `command: ["sh","/opt/repo-sync/repo-sync.sh"]`, env
  `REPO=/git/chat.git`, `BRANCH=<tracked>`, `INTERVAL=60`, `SIGNAL=/git/chat.git/.last-fetch-ok`;
- в `initContainer`/volume ничего не меняется; Board container mount остаётся readOnly.

## Изолированный тест (2026-12-14, namespace `board-fetch-signal-test`, затем удалён)

Стенд-копия: PG + Board (образ `localhost/board.api:arm64-447d59e`), bare-клон Chat,
`Branch=pilot/board-chat-shadow-candidate`, `PollSeconds=10`, `MaxAgeSeconds=30`,
сайдкар с `INTERVAL=20` и предложенным скриптом. Живой пилот `chat-board-pilot`
не изменялся, сеть не отключалась (в тестовом клоне менялся только remote URL).

| Момент | hc | cards (API) | Метка `.last-fetch-ok` |
|---|---|---|---|
| T0 16:52:30Z | 200 | 200, gen1 `ec5afb00`, fresh | `16:52:19Z ... fetch_rc=0` |
| T1 16:52:50Z | 200 | 200, gen1 `ec5afb00`, fresh, `lastCheckedAt` 16:52:50 | `16:52:40Z` (обновилась) |
| T2 16:53:20Z | 200 | 200, fresh, `lastCheckedAt` 16:53:20 | `16:53:21Z` (обновилась) |
| remote URL → `/tmp/missing-remote` | | | |
| T3 16:53:40Z | 200 | 200, fresh, `lastCheckedAt` 16:53:40, `snapshot` gen1 `ec5afb00` | **`16:53:21Z` — не обновилась** |
| T4 16:54:10Z | 200 | 200, fresh, `lastCheckedAt` 16:54:10 | **`16:53:21Z` — не обновилась** |
| remote URL восстановлен | | | |
| T5 16:54:30Z | 200 | 200, fresh, `lastCheckedAt` 16:54:30 | `16:54:22Z` (снова обновилась) |

Логи сайдкара при поломке: `fatal: '/tmp/missing-remote' does not appear to be a git
repository` и `repo-sync: fetch/ref verification failed at ...; signal NOT updated`.
Вывод: **API остаётся живым и `freshness=fresh` при сломанном fetch**; метка —
отдельный наблюдаемый сигнал, обновляемая только при `rc=0` и только для нужного ref,
и снова идущая после восстановления fetch.

Границы теста: проверена одна копия/один узел k3s-server, окно ~2 мин; не проверялись
алертинг/UI, долгий soak, несколько узлов, а также корректность содержимого после
fetch (`rc=0` не доказывает, что ожидаемые изменения доехали — сравнивать
`sha` метки с `snapshot.commitSha` и внешним `git ls-remote`). Сигнал не входит в
API/CLI и не заменяет согласование окна/роли STOP с @LM.

## Краевые случаи (a4bcc866, исправлено в этом коммите)

Проверено изолированно (namespace `board-fetch-signal-edge-test`, живой Board API,
затем namespace удалён; рабочий `chat-board-pilot` не менялся):

| Сценарий | Лог сайдкара | Метка | API |
|---|---|---|---|
| Норма (SIGNAL в bare-репозитории) | — | `16:57:22Z ... fetch_rc=0` записана | hc 200 |
| SIGNAL = `/opt/repo-sync/.last-fetch-ok` (readOnly mount) | `cannot create ... Read-only file system` + `repo-sync: signal write/rename failed ... signal NOT updated` | **не записана** | hc 200 |
| BRANCH = `pilot/no-such-branch-for-test` (fetch rc=0) | `repo-sync: fetch rc=0 but ref refs/heads/pilot/no-such-branch-for-test not found ... signal NOT updated` | **не записана** | hc 200 |

Исправление: `rc=0` теперь выставляется только после успешных `printf` и `mv`;
ошибки записи/rename, отсутствие ref и ошибка fetch имеют отдельные сообщения в stderr.
Старая метка при сбоях не обновляется (возраст сигнала остаётся защитой).

## Кандидат для read-only externalSync (ответ на d03466e1 / 7121b6a6 / 42dbadc6)

Этот вариант **не применён** к действующему сайдкару; ветка-кандидат для контракта @AR.

Вместо пары независимых файлов сайдкар на каждом цикле пишет **единый атомарный** файл
`/git/chat.git/.last-fetch-status.json` (переменная `STATUS`, tmp+rename):

```json
{"schema":"fetch-status-v1","lastSuccess":{"ref":"...","sha":"...","atUtc":"..."},"lastAttempt":{"atUtc":"...","result":"ok","errorCode":null,"ref":"...","sha":"..."}}
```

При ошибке `lastSuccess` остаётся прежним (или `null`, если успеха ещё не было), а
`lastAttempt` содержит `{"atUtc":"...","result":"error","errorCode":"fetch_failed|ref_missing|marker_write_failed","ref":"..."}`.
Только безопасные поля/коды; без stderr/URL/секретов. Существующая метка `.last-fetch-ok`
сохранена для совместимости и обновляется только при успехе. Если **status-файла нет**,
но есть валидная метка успеха, допускается fallback `lastAttempt=null` (не выдумывать
попытку); если status-файл **присутствует, но повреждён/нечитаем/невалиден** — только
`unknown`, **без подмены старой меткой** (AR 107551de/a14f6047). Если нет и метки —
`unknown`. Несогласованное чтение двух файлов не допускается: внешний sync-сигнал
читается из единого статуса (или, только при его отсутствии, из одной метки успеха
с `lastAttempt=null`).

Семантика для Board-API (`externalSync`, реализация — @BE):
- `lastSuccess`/`lastAttempt` — из единого статуса; при отказе fetch/ref/записи `lastSuccess`
  сохраняется (как в `.last-fetch-ok`);
- `state=unknown` при отсутствии/нечитаемом/невалидном свидетельстве;
- отказ публикации самого status-файла НЕ маскируется как успех: writer пишет fatal в stderr,
  best-effort удаляет старый `STATUS` и завершает sidecar с ненулевым кодом (`exit 1`);
  при сверке учитывать неготовность/рестарт sidecar, а прежний JSON не считать сведениями
  о текущем цикле. Это не `marker_write_failed` (тот случай — ошибка записи `.last-fetch-ok`
  при успешной записи status);
- `state=stale` при известном отказе последней попытки/fetch или расхождении проверенных
  ref/SHA с настроенным ref/локальным ref/снимком; отдельного `state=error` нет —
  только `stale` с безопасным `reasonCode`;
- совпадение означает **«совпадало на lastSuccess»**, не гарантию текущего origin;
- возраст передаётся числом; порог 5 минут и автоматический STOP не зашиваются;
- `unknown` и `stale` не дают `healthy=true`; карточки последнего снимка остаются видимы
  с предупреждением; клиент не пишет в Git и не ходит в origin;
- `origin продвинулся после lastSuccess` без новой попытки fetch не детектируется —
  это недоказанная текущая актуальность, а не обещание магического обнаружения.

`repo-init` в dev-раскатке должен проверять настроенный `Board__Projects__Chat__Branch`,
а не старую `dev-board-pilot-smoke`. Изолированную проверку сценариев (нет метки, отказ
после успеха, расхождение/восстановление, ролевая изоляция) выполнять после сборки @BE
в отдельном dev-контуре; текущий `chat-board-pilot`, manifest, RulesEpoch и прод этим
кандидатом не меняются.
