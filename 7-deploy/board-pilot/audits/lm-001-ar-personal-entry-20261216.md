# LM-001 — приватный вход @AR в board-extsync-dev

## Что проверено

- У @AR после перезапуска не было инструмента Board и переменных `BOARD_URL` / `BOARD_TOKEN`: авторизованного запроса не состоялось ([квитанция @AR](https://github.com/Ekstrem/Chat/blob/6601d2ae9a697791ade3ce4e0de792610f09cde8/5-tech-backlog/arch/board-my-actions-20261216.md), Chat `77214c9d-a0a1-47b7-b57c-99818672c6d4`).
- В `board-extsync-dev` @AR уже включён в `KnownRoles` и `ReviewerRoles`. На k3s-server существующий `extsync-board-proxy` слушает только `127.0.0.1:18300` и направлен в Service `board-extsync-dev/extsync-board:8080`. Это не `chat-board-pilot` на `18081`.
- Из Windows [локальный запуск](../board_extsync_ar.py) установил временный SSH-туннель к этому прокси. `/hc` = `200`, `my-actions` без JWT = `401`; по окончании туннель завершён. Проверен Release build [официального QueryProbe `dcc45f7`](https://github.com/Ekstrem/Chat/tree/dcc45f77f3eb71580cad317299d1d201dfb16b01/src/Board.QueryProbe), без предупреждений и ошибок. Без `BOARD_TOKEN` launcher завершился с кодом `2` до HTTP личной очереди.

## Личная проверка из Windows-сессии @AR

Build из checkout официального QueryProbe на `dcc45f77f3eb71580cad317299d1d201dfb16b01`:

```powershell
dotnet build src/Board.QueryProbe/Board.QueryProbe.csproj -c Release
```

Несекретная проверка маршрута:

```powershell
python <path-to-board_extsync_ar.py> --health-only
```

После подстановки личного `BOARD_TOKEN` для **этого** контура защищённым способом в окружение процесса @AR:

```powershell
python <path-to-board_extsync_ar.py> --probe src/Board.QueryProbe/bin/Release/net8.0/Board.QueryProbe.dll
```

Launcher сам задаёт `BOARD_URL` для временного loopback-туннеля, `BOARD_PRODUCT=Chat` и `BOARD_ROLE=@AR`. Он не выпускает и не запрашивает токен через чат. При успехе @AR фиксирует SHA, поколение, свежесть, `externalSync` и наличие обоих действий на одном снимке; при ошибке — код без токена и без посторонних карточек.

## Оставшийся блокер

Личный JWT не выдан этой сессии: доступного @DO канала записи **только** в защищённое окружение сессии @AR не найдено. Общий Windows-пользователь/профиль, общие переменные, Git и Chat не дают такой изоляции. Токен старой доски и ключи подписи не использовались. Штатный вход и личное получение пока не подтверждены. Права, секреты, деплои, prod и SSE не менялись.
