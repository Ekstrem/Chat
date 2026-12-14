# Board-пилот Chat: самовосстанавливающийся приватный вход

Этап карточки `DO-162` (сопровождение теневого пилота Board), выделенный на отдельную
сдачу по @AR `c8644f87` / `26c4fa5c`. Изменение относится **только ко входу**:
`127.0.0.1:18081` на k3s-server. API-образ, manifest, `RulesEpoch`, PostgreSQL,
аутентификация и прод не меняются. Credentials в файлах отсутствуют.

## Что заменено и почему

`kubectl port-forward` привязан к конкретному pod и умирает при его замене: во время
rollout новый pod уже 2/2 Running, а прежний адрес отдаёт curl 52 / connection refused.
Вход сделан через systemd-прокси на стабильный ClusterIP сервиса `board-pilot`.

## Точное соответствие установленных файлов

Установленные на k3s-server файлы — **побайтные копии** blob'ов этого каталога:

| файл | путь на k3s-server | git blob | sha256 |
|---|---|---|---|
| `board-pilot-proxy.py` | `/usr/local/bin/board-pilot-proxy.py` | `7fb592ac09f943964966dc5cfc656e350db99307` | `7b28872f143160293fb6875bf070ce8c2071a14330b361e40347b11148932e8d` |
| `board-pilot-proxy.env` | `/etc/board-pilot-proxy.env` | `068a5b2cd4f53bd6168ff79707191fafb21113d5` | `1eeffa3ce629f9494cf386e9a12872bda192a92d64a4e6f5da7080bfbb2b8a1d` |
| `board-pilot-proxy.service` | `/etc/systemd/system/board-pilot-proxy.service` | `6cb655440f5b62343ad719958b7a239b396060f8` | `19cb64f0d5cea496abd97ef992fa744732e21eafca01781a34e4db44fb2add94` |

Проверка на k3s-server (2026-12-14 16:25Z): `git hash-object --no-filters <installed>`
совпадает с blob id выше для всех трёх файлов. До 16:25Z установленные `.py`/`.env`
отличались от blob'ов f45a3b3 **только** комментариями/докстрингом/аннотациями типов,
переносами строк и обёрткой верхнего уровня в `main()` (поведение идентично); это
устранено установкой точных копий и перезапуском прокси.

Установка/обновление:
```bash
sudo install -m 755 board-pilot-proxy.py /usr/local/bin/board-pilot-proxy.py
sudo install -m 644 board-pilot-proxy.env /etc/board-pilot-proxy.env
sudo install -m 644 board-pilot-proxy.service /etc/systemd/system/board-pilot-proxy.service
sudo systemctl daemon-reload
sudo systemctl enable --now board-pilot-proxy
```
Актуальный upstream:
```bash
kubectl -n chat-board-pilot get svc board-pilot -o jsonpath='{.spec.clusterIP}{":"}{.spec.ports[0].port}{"\n"}'
```
Если ClusterIP сервиса изменился — обновить `UPSTREAM_HOST` в `/etc/board-pilot-proxy.env`
и `sudo systemctl restart board-pilot-proxy`. Клиентская сторона (ssh-туннель
`ssh -N -L 18110:127.0.0.1:18081 k3s-server`) не меняется; новые соединения после замены
pod идут через прокси автоматически.

## Диагностика (порядок)

1. `systemctl is-active board-pilot-proxy` → `active`.
2. `ss -ltnp | grep 18081` → `LISTEN 127.0.0.1:18081` (процесс `python3`).
3. `curl -sS -m 5 -w '\n%{http_code}\n' http://127.0.0.1:18081/hc` → `Healthy` / `200`.
4. `kubectl -n chat-board-pilot get pods,svc board-pilot` → pod `Ready`, ClusterIP совпадает с `UPSTREAM_HOST`.
5. `sudo journalctl -u board-pilot-proxy -n 50 --no-pager` → строка `listening ...`, отсутствие циклов рестарта.
6. Клиентская сторона (localhost участника): `ssh -N -L 18110:127.0.0.1:18081 k3s-server` + `curl http://127.0.0.1:18110/hc`.
   Ошибки curl 52/refused на шаге 6 при активных 1–5 — искать в ssh-туннеле участника, не в прокси.
7. Пустой ответ не считается пустой очередью: API на отсутствие элементов отдаёт JSON
   `{"snapshot":{...},"items":[],"total":0}`; 401/403/503 имеют тело. Для Role-очередей
   проверка выполняется только своим JWT (без чужих helper/токенов).

## Откат ТОЛЬКО входа

```bash
sudo systemctl disable --now board-pilot-proxy      # закрывает 127.0.0.1:18081
# временно, если нужен прежний ручной вход (не самовосстанавливающийся):
kubectl -n chat-board-pilot port-forward svc/board-pilot 18081:8080
```
Повторное включение: `sudo systemctl enable --now board-pilot-proxy` (или вернуть
`kubectl port-forward`). Namespace, PostgreSQL/PVC, секреты, RBAC, деплой Board и его
образ при этом НЕ удаляются и НЕ меняются; это не финальная зачистка пилота
(финальная зачистка — только по решению @LM/@AR).

## Трассировка проверки «160/160» (обновлено 2026-12-14 16:27Z)

- ~16:15Z — первый прогон (160/160) выполнялся на **прежней установленной редакции**
  `.py`/`.env` (отличия от blob'ов f45a3b3 — только оформление, см. выше). К текущему
  артефакту этот результат **не привязан и не переносится**.
- 16:25Z — установлены точные копии blob'ов (таблица выше), прокси перезапущен.
- 16:25:40Z — прогон `rollout restart deployment/board-pilot`: `159/160` `/hc`=200,
  один не-200: код `000` (обрыв соединения на свопе pod).
- 16:27:01Z — повтор на тех же байтах: `159/160`, один не-200 в i=57: `000`, curl rc=56
  (`Failure receiving network data`); после свопа pod 2/2 Running.
- Вывод: вход восстанавливается **без ручного вмешательства**, но это **не zero-downtime**:
  при замене pod возможен единичный обрыв нового/текущего соединения. Прежнее
  утверждение «160/160» для текущего артефакта не заявляется.
- Границы проверки (что НЕ доказано):
  - доступность чтения/переиндексация нового pod в момент свопа (`/hc` ≠ готовность снимка);
  - отказоустойчивость PostgreSQL/сети/диска k3s-server;
  - нагрузочный/soak-профиль, долговременная работа;
  - отсутствие обрывов при смене ClusterIP (требует ручного обновления env);
  - клиентский ssh-туннель (существующие соединения рвутся при рестарте прокси/свопе; новые — самовосстанавливаются);
  - авторизация, manifest/`RulesEpoch` и прод (вне границ этого инкремента).

## Открытые вопросы (решение @LM, не @DO)

- Владелец/ревьюер и формат приёмки этого инкремента; `DO-162` не закрывается (продолжающееся сопровождение).
- Отдельная карточка сдачи — `5-tech-backlog/dev-ops/DO-163.md` (статус «На проверке», `Проверяет` не назначен намеренно).
