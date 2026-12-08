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
| 1. Лимит CPU контейнера | жёсткий cgroup-потолок: даже при шторме контейнер не выйдет за `CHAT_CPUS` (по умолчанию 1.5 ядра из 4) | `deploy-chat.sh`, `--cpus` |
| 2. Защита от цикла | `--restart on-failure:5` вместо `unless-stopped`: после 5 падений контейнер лежит, а не жжёт CPU вечно | `deploy-chat.sh` |
| 3. Таймауты БД | `statement_timeout=30s`, `idle_in_transaction_session_timeout=60s`, `lock_timeout=10s` — только для БД `chat`, чужие БД не затронуты | `init-chat-db.sql` |
| 4. Сторож | каждые 60 с смотрит суммарный CPU (chat + pg); при ≥70% дольше 15 мин — снижает потолок до 0.5 ядра; при спаде возвращает; ловит цикл перезапусков и останавливает контейнер | `scripts/chat-cpu-watchdog.sh` + systemd timer |

Итог: **до 80% устойчиво не доходим** — даже при худшем сценарии (шторм миграций)
потолок держит контейнер в cgroup, а сторож реагирует за минуты, не за полчаса.

## Установка сторожа на сервере

```bash
# 1) файлы уже в /opt/chat/7-deploy (deploy приносит их с собой)
sudo install -d /opt/chat/7-deploy/scripts
sudo chmod +x /opt/chat/7-deploy/scripts/chat-cpu-watchdog.sh

# 2) настройки
sudo cp /opt/chat/7-deploy/chat-watchdog.env.example /opt/chat/7-deploy/chat-watchdog.env

# 3) systemd
sudo cp /opt/chat/7-deploy/systemd/chat-cpu-watchdog.service /etc/systemd/system/
sudo cp /opt/chat/7-deploy/systemd/chat-cpu-watchdog.timer   /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now chat-cpu-watchdog.timer

# 4) проверка
sudo systemctl list-timers chat-cpu-watchdog.timer
tail -20 ~/.chat-cpu-watchdog.log
```

Требование: у пользователя `deploy` должен быть доступ к `podman` (rootless) —
в текущей схеме это так, `sudo -n podman` используется как фолбэк внутри сторожа.

## Что смотреть

- `~/.chat-cpu-watchdog.log` — WARN/ACTION/OK с временем;
- `podman stats --no-stream` — текущий расход;
- `podman inspect chat-app --format '{{.HostConfig.NanoCpus}}'` — действующий потолок;
- `systemctl status chat-cpu-watchdog.timer` — работает ли сторож.

## Настройка порогов

`/opt/chat/7-deploy/chat-watchdog.env`:

| Переменная | По умолчанию | Смысл |
|---|---|---|
| `HIGH_CPU` | 70 | порог тревоги, % от ядра |
| `HIGH_WINDOW` | 15 | минут подряд выше порога |
| `LOW_CPUS` | 0.5 | потолок при тревоге |
| `NORMAL_CPUS` | 1.5 | штатный потолок |
| `RECOVER_CPU` | 25 | ниже какого % считать нормой |
| `PG_CONTAINER` | xdiary-pg | вторая цель (БД), пусто = не смотреть |

## Что осталось за @BE (корневое лечение)

Миграции на старте приложения — источник класса «плохой деплой = шторм». Правильно:
флаг `RunMigrations=false` в проде, а миграции выполнять **отдельным one-shot шагом**
деплоя с таймаутом: упала миграция → деплой падает, контейнер не перезапускается вообще.