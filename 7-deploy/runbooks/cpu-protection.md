# Защита от CPU-троттлинга (Chat MS)

## Проблема

Хостер троттлит VPS при устойчивой нагрузке **>80% CPU за 30 минут**. Причина штормов:
миграции выполняются **при старте приложения** (`src/Chat.Api/Program.cs`, `Database.Migrate()`),
а контейнер запускался с `--restart unless-stopped`. Если миграция падает — контейнер
перезапускается бесконечно, каждый цикл заново поднимает .NET, лезет в PostgreSQL,
ловит блокировки и жжёт CPU. То же на стороне БД: зависший запрос/транзакция держит
замки, остальные ждут — нагрузка растёт лавиной.

## Четыре слоя защиты

| Слой | Что делает | Где |
|---|---|---|
| 1. Квота CPU на слайс | `user.slice` ограничен **300%** (3 ядра из 4 = **75% хоста**) — даже при шторме физически не выйдем за порог троттлинга 80% | `systemctl set-property user.slice CPUQuota=300%` (drop-in, переживает ребут) |
| 2. Защита от цикла | `--restart on-failure:5` вместо `unless-stopped`: после 5 падений контейнер лежит, а не жжёт CPU вечно | `deploy-chat.sh` |
| 3. Таймауты БД | `statement_timeout=30s`, `idle_in_transaction_session_timeout=60s`, `lock_timeout=10s` — только для БД `chat` | `init-chat-db.sql` |
| 4. Сторож | каждые 60 с читает загрузку слайса из cgroup; при ≥60% дольше 15 мин — снижает квоту до 80% (0.8 ядра); при спаде возвращает 300%; ловит падения chat-app | `scripts/chat-cpu-watchdog.sh` + systemd timer |

**Ключевая гарантия:** суммарная нагрузка нашего workload ограничена квотой слайса,
поэтому порог хостера (80% за 30 минут) недостижим по построению.

## Почему не per-container `--cpus`

На проде **podman 3.4.4** и rootless-режим без делегированного контроллера `cpu`
(`user.slice/cgroup.subtree_control` = `memory pids`). Поэтому:
- `podman run --cpus` падает: `requested cgroup controller 'cpu' is not available`;
- `podman update --cpus` — такого флага в 3.4.4 нет.

Поэтому регулируется **квота слайса** (`CPUQuota`), которая покрывает все контейнеры
сразу. Память (`--memory`) работает штатно — контроллер `memory` делегирован.

## Установка сторожа на сервере

```bash
sudo chmod +x /opt/chat/7-deploy/scripts/chat-cpu-watchdog.sh
sudo cp /opt/chat/7-deploy/chat-watchdog.env.example /opt/chat/7-deploy/chat-watchdog.env

sudo cp /opt/chat/7-deploy/systemd/chat-cpu-watchdog.service /etc/systemd/system/
sudo cp /opt/chat/7-deploy/systemd/chat-cpu-watchdog.timer   /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now chat-cpu-watchdog.timer

# проверка
sudo systemctl list-timers chat-cpu-watchdog.timer
tail -20 ~/.chat-cpu-watchdog.log
```

Требование: пользователь `deploy` должен иметь `sudo -n` на `podman` и
`systemctl set-property` (сторож меняет квоту слайса). В текущей схеме это так.

## Что смотреть

- `~/.chat-cpu-watchdog.log` — WARN/ACTION/OK с временем;
- `cat /sys/fs/cgroup/user.slice/cpu.max` — действующая квота (300000 100000 = 3 ядра);
- `systemctl show user.slice -p CPUQuotaPerSecUSec` — та же квота со стороны systemd;
- `podman stats --no-stream` — расход по контейнерам;
- `systemctl status chat-cpu-watchdog.timer` — работает ли сторож.

## Настройка порогов

`/opt/chat/7-deploy/chat-watchdog.env`:

| Переменная | По умолчанию | Смысл |
|---|---|---|
| `HIGH_CPU` | 60 | порог нагрузки, % от всех ядер |
| `HIGH_WINDOW` | 15 | минут подряд выше порога |
| `LOW_QUOTA` | 80% | квота слайса при тревоге (0.8 ядра) |
| `NORMAL_QUOTA` | 300% | штатная квота (3 ядра) |
| `RECOVER_CPU` | 20 | ниже какого % считать нормой |
| `SLICE` | user.slice | что ограничиваем |
| `CONTAINER` | chat-app | за падением кого следим |

## Что осталось за @BE (корневое лечение)

Миграции на старте приложения — источник класса «плохой деплой = шторм». Правильно:
флаг `RunMigrations=false` в проде, а миграции выполнять **отдельным one-shot шагом**
деплоя с таймаутом: упала миграция → деплой падает, контейнер не перезапускается вообще.