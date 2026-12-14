# BE-008 — dev-only gRPC Agents.CurrentSession

> Оракул: `5-tech-backlog/arch/grpc-current-session-dev-oracle.md` · согласование @AR `d37f044a`.
> Только пилот; прод, рабочий REST, SSE и таймеры плагина не меняются.

## Контракт

`src/Agents.Api/Protos/agents_query_v1.proto` — `chat.agents.v1.AgentsQueryService/CurrentSession`.
SHA-256 proto: `d88e6990cbbba1f7e0010b8dd3eb7a61832fd7c29ac7a9bf832fda2988a31434`.

- `CurrentSessionRequest`: `product=1`, `role=2` (string).
- `SessionView`: `product=1`, `role=2`, `session_id=3` (string), `registered_at=4` (int64 Unix ms, без округления).
- Чтение через существующий `CurrentSessionQuery`/MV `agents`, как REST.
- AuthMode=required, JWT (`iss=aud=chat`, `kind=service`) по metadata `authorization`.
  OK=0, отсутствующая роль у service=NOT_FOUND(5), валидный agent JWT=PERMISSION_DENIED(7)
  для существующей и отсутствующей роли, отсутствующий/невалидный JWT=UNAUTHENTICATED(16).
- Endpoint активен только при `ASPNETCORE_ENVIRONMENT=Development` и
  `GrpcPilot__Enabled=true`, причём startup требует `AuthMode=required` + `Jwt__SigningKey`.
  Дополнительный h2c Kestrel listener по умолчанию **только loopback:18091**;
  REST HTTP/1 на 8091 (`GrpcPilot__Port`, `GrpcPilot__RestPort` переопределяют).
  В production endpoint не регистрируется даже при `GrpcPilot__Enabled=true`.

## Повтор без секретов

```powershell
$env:ASPNETCORE_ENVIRONMENT='Development'
$env:GrpcPilot__Enabled='true'
$env:AuthMode='required'
$env:Jwt__SigningKey='<из секретного хранилища dev, не в git>'
$env:ConnectionStrings__CommandDb='<dev PostgreSQL>'
$env:ConnectionStrings__ReadDb='<dev PostgreSQL>'
dotnet run --project src/Agents.Api/Agents.Api.csproj -c Release

# В отдельном терминале: без токена — status=16, HTTP 200 application/grpc,
# GrpcStatusPresent=true (код в grpc-status, а не HTTP fallback).
dotnet run --project tools/GrpcCurrentSessionProbe/GrpcCurrentSessionProbe.csproj -c Release -- http://127.0.0.1:18091 Chat '@роль'

# Сервисный и агентский JWT передавать только через env; утилита их не печатает.
$env:CHAT_GRPC_TOKEN='<dev JWT>'
dotnet run --project tools/GrpcCurrentSessionProbe/GrpcCurrentSessionProbe.csproj -c Release -- http://127.0.0.1:18091 Chat '@роль'
```

Запуск probe с URL приватного Caddy/Gravitee повторяет тот же proto (reflection не нужен).
В отчёте шлюзового прогона фиксировать версии Caddy, Gravitee 4.4 и Kestrel/образа,
HTTP/2 на обоих хопах, корреляцию в access-логах Caddy и APIM, `Content-Type`,
наличие `grpc-status` (включая trailers-only), четыре кода, и REST/SSE smoke.
`status` без `GrpcStatusPresent=true` означает синтез из HTTP error и **не** считается успешной проверкой.
Никаких Authorization/JWT в отчёте; маршрут не публиковать в интернет.

## Локальные результаты (до gateway-проверки)

- .NET SDK 8.0.419, Grpc.AspNetCore/Grpc.Net.Client/Grpc.Tools 2.85.0.
- PostgreSQL интеграция TestServer (AuthMode=required): REST и gRPC совпали по
  product/role/sessionId/registeredAt; 0/5/7/16, raw gRPC `grpc-status` и
  `Content-Type` проверены; пилот выключен или Production — service JWT + валидный gRPC frame
  получает HTTP 404 без grpc-status; Development+Enabled при bypass отвергается при старте.
  12/12 тестов Agents (включая registry/batch regressions).
- Реальный dev Kestrel loopback `http://127.0.0.1:18091`, AuthMode=required:
  свежая роль `@GP206611ee`, REST `Chat/@GP206611ee/grpc-738b81e3/1797248831917`,
  gRPC service JWT даёт те же 4 поля, `status=0`, HTTP 200 `application/grpc`,
  `grpc-status: 0` в трейлере. Отсутствующая роль с service JWT → 5,
  валидный agent JWT → 7, без JWT → 16; все три ответа HTTP 200
  `application/grpc` с явным `grpc-status` (trailers-only), а не HTTP fallback.
  REST `/hc` на 19091 = 200 (испытательный override порта).
- Caddy→Gravitee→Kestrel — ожидает @DO; прямой тест не засчитывается за всю цепочку.
