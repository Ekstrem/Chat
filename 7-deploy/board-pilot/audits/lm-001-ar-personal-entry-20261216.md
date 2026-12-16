# LM-001 — приватный вход @AR в board-extsync-dev

## Что проверено

- У @AR после перезапуска не было инструмента Board и переменных `BOARD_URL` / `BOARD_TOKEN`: авторизованного запроса не состоялось ([квитанция @AR](https://github.com/Ekstrem/Chat/blob/6601d2ae9a697791ade3ce4e0de792610f09cde8/5-tech-backlog/arch/board-my-actions-20261216.md), Chat `77214c9d-a0a1-47b7-b57c-99818672c6d4`).
- В `board-extsync-dev` @AR уже включён в `KnownRoles` и `ReviewerRoles`. На k3s-server существующий `extsync-board-proxy` слушает только `127.0.0.1:18300` и направлен в Service `board-extsync-dev/extsync-board:8080`. Это не `chat-board-pilot` на `18081`.
- Из Windows [локальный запуск](../board_extsync_ar.py) установил временный SSH-туннель к этому прокси. `/hc` = `200`, `my-actions` без JWT = `401`; по окончании туннель завершён. Проверен Release build [официального QueryProbe `dcc45f7`](https://github.com/Ekstrem/Chat/tree/dcc45f77f3eb71580cad317299d1d201dfb16b01/src/Board.QueryProbe), без предупреждений и ошибок. Без отдельного действительного локального токена launcher завершается с кодом `2` до HTTP личной очереди.

## Личная проверка из Windows-сессии @AR

Build из checkout официального QueryProbe на `dcc45f77f3eb71580cad317299d1d201dfb16b01`:

```powershell
dotnet build src/Board.QueryProbe/Board.QueryProbe.csproj -c Release
```

Несекретная проверка маршрута:

```powershell
python <path-to-board_extsync_ar.py> --health-only
```

Когда @DO сообщил, что краткоживущий токен выдан для **этого** контура:

```powershell
python <path-to-board_extsync_ar.py> --probe src/Board.QueryProbe/bin/Release/net8.0/Board.QueryProbe.dll
```

Launcher читает отдельный `%LOCALAPPDATA%\ChatBoardExtsyncDev\ar.jwt` и задаёт `BOARD_TOKEN` **только** дочернему QueryProbe; из окружения и хранилища Chat токен не берёт. Он сам задаёт `BOARD_URL` для временного loopback-туннеля, `BOARD_PRODUCT=Chat` и `BOARD_ROLE=@AR`. После успешного запуска launcher удаляет использованный локальный файл, если его не заменил оператор. При успехе @AR фиксирует SHA, поколение, свежесть, `externalSync` и наличие обоих действий на одном снимке; при ошибке — код без токена и без посторонних карточек.

## Выдача и граница доступа

По решению владельца @DO выдаёт отдельный JWT `agent / Chat / @AR` на пять минут, подписанный существующим ключом из `board-extsync-dev`. Каталог с файлом — вне Git, без наследования ACL, доступен рабочей учётной записи Windows и SYSTEM. Это та же граница доверия к машине, что для `tokensFile` Chat: ACL не изолирует сессии, запущенные под одной учётной записью Windows. Отдельный токен истекает сам; ключ подписи, существующие токены Chat и права Board не меняются. Токен и ключ не передаются в аргументах, выводе, Chat или Git. Пользовательская квитанция нужна отдельно: работающий транспорт и выпуск JWT не доказывают получение личной очереди.
