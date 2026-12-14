# Board-пилот Chat: самовосстанавливающийся приватный вход

Этап карточки `DO-162` (сопровождение теневого пилота Board), выделенный на отдельную
сдачу по @AR `c8644f87` / `26c4fa5c`. Изменение относится **только ко входу**:
`127.0.0.1:18081` на k3s-server. API-образ, manifest, `RulesEpoch`, PostgreSQL,
аутентификация и прод не меняются. Credentials в файлах отсутствуют.

## Что заменено и почему

`kubectl port-forward` привязан к конкретному pod и умирает при его замене: во время
rollout новый pod уже 2/2 Running, а прежний адрес отдаёт curl 52 / connection refused.
Вход сделан через systemd-прокси на стабильный ClusterIP сервиса `board-pilot`.

Файлы на k3s-server:
- `/usr/local/bin/board-pilot-proxy.py` — скрипт (копия `board-pilot-proxy.py`);
- `/etc/board-pilot-proxy.env` — upstream (копия `board-pilot-proxy.env`);
- `/etc/systemd/system/board-pilot-proxy.service` — unit (копия `board-pilot-proxy.service`).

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

## Границы проверки «160/160»

Проверено 2026-12-14 ~16:15Z на `chat-board-pilot` (API-образ `447d59e`, tracked ref
`5751102`, snapshot gen7, `RulesEpoch=5`; allowlist на тот момент: AR-001, DO-161, DO-162, BE-011):
- `kubectl -n chat-board-pilot rollout restart deployment/board-pilot`;
- одновременно `curl -m 1 http://127.0.0.1:18081/hc` каждые 0.25 с, 160 попыток (~40 с): **все 160 → 200, 0 не-200**;
- после свопа: pod 2/2 Running, `systemd` active; чтение (свой @DO JWT) — snapshot gen7 `5751102`, count 4;
- независимый ролевой запрос после исправления: @AR (`ec5afb0`, 16:20): `systemctl is-active` active, my-actions fresh `5751102`, AR-001.

Что эта проверка **не** доказывает:
- доступность чтения данных/переиндексацию нового pod в момент свопа (`/hc` ≠ готовность снимка);
- отказоустойчивость PostgreSQL/сети/диска k3s-server;
- нагрузочный/soak-профиль, долговременную работу (проверено одно окно ~40 с);
- поведение при смене ClusterIP (требует ручного обновления env) и на других узлах;
- клиентский ssh-туннель (существующие соединения рвутся при рестарте прокси; новые — самовосстанавливаются);
- авторизацию, manifest/RulesEpoch и прод (вне границ этого инкремента).

## Открытые вопросы (решение @LM, не @DO)

- Владелец/ревьюер и формат приёмки этого инкремента; `DO-162` не закрывается (продолжающееся сопровождение).
- Отдельная карточка сдачи — `5-tech-backlog/dev-ops/DO-163.md` (статус «На проверке», `Проверяет` не назначен намеренно).
