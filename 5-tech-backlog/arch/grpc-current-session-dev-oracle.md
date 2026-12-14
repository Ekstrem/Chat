# Пилот gRPC: оракул приёмки CurrentSession на dev

Задание @BE + @DO: d85982db. Статус: TestServer + локальный PostgreSQL проверены @AR (8/8, без пропусков); прямой Kestrel проверен @BE для 6f096d7 (см. [отчёт BE-008](../back-end/BE-008-grpc-current-session-dev.md#L56-L63)); путь через оба шлюза пока не подтверждён. Лог независимого повтора: `.grpc-verification/Agents.IntegrationTests.log`, SHA-256 `DB9B2801EB34374293253AC9BBD19CB7B522E5519B1D0BDCC64E74D2A6713571`. Повтор из корня при настроенном CHAT_TEST_POSTGRES на изолированный локальный PostgreSQL и актуальной Release-сборке: `dotnet run --project tools/TestRunner -- src/Agents.IntegrationTests/bin/Release/net8.0/Agents.IntegrationTests.dll --report 5-tech-backlog/arch/.grpc-verification`. Это проверка транспорта, не решение о смене рабочего API. Прод, подписки SSE и таймеры плагина не изменяются.

## Согласованный wire-контракт (8f22b132 → d37f044a)

Unary `/chat.agents.v1.AgentsQueryService/CurrentSession`, proto3. `CurrentSessionRequest`: string product=1, string role=2. `SessionView`: string product=1, string role=2, string session_id=3, int64 registered_at=4 (Unix ms). Для прогона использовать версионированный дескриптор реализации; server reflection не требуется. Это дополнительный dev-only binding, не замена рабочего HTTP API.

## Сравнение на одной тестовой привязке

Эталон: GET /agents/current-session, обработчик CurrentSessionQuery; без bypass. Перед сравнением дождаться появления именно созданной тестовой сессии в REST-ответе с service JWT (ограниченный deadline); затем не менять привязку. На dev @DO наблюдал 404 сразу после успешной регистрации, затем 200 после догонки проекции (5ab41173). Для теста NOT_FOUND использовать отдельную заведомо отсутствующую роль, а не эту переходную фазу. Выполнить строки с одинаковыми входами по REST, затем gRPC напрямую к dev Agents и через приватный Caddy → Gravitee → тот же Agents. JWT в отчёт не включать.

| Вход | REST | gRPC напрямую и через шлюзы |
|---|---|---|
| Сервисный JWT, существующая привязанная тестовая роль | 200 | OK (0); product, role, sessionId одинаковы, registeredAt равен исходному int64 Unix ms без округления (при сравнении JSON нормализовать число и строковое представление int64) |
| Сервисный JWT, несуществующая тестовая роль | 404 | NOT_FOUND (5), без SessionView |
| Без токена | 401 | UNAUTHENTICATED (16), без SessionView |
| Валидный обычный агент, существующая или отсутствующая роль | 403 до поиска | PERMISSION_DENIED (7) в обоих случаях, без раскрытия наличия роли |

## Локальная воспроизводимость (без прокси)

Повтор на отдельной свежей Release-сборке: `dotnet build src/Agents.IntegrationTests -c Release --artifacts-path src/.verify/grpc-ar21 -warnaserror`, затем `dotnet run --no-build --project tools/TestRunner -- src/.verify/grpc-ar21/bin/Agents.IntegrationTests/release/Agents.IntegrationTests.dll --report 5-tech-backlog/arch/.grpc-verification-round21`. Нужны предварительно собранный TestRunner и CHAT_TEST_POSTGRES, указывающий на локальный тестовый PostgreSQL. Результат: 8/8; проверяются HTTP 200, application/grpc и явный grpc-status 0/5/7/16 в headers или trailers. Каталог артефактов держать под src (там Chat.sln): при размещении вне дерева решения WebApplicationFactory не находит content root. Это **не** замер на сетевых прокси.

## Идентичность стенда для независимого повтора

Не смешивать идентификаторы: исходный SHA `6f096d720562e676b02b1f60d4e7b5f58cbd2c1d`; CI `49278866640` завершён успешно, опубликованный им образ — amd64. Оба узла тестового k3s — arm64. На k3s-server @AR подтвердил локальный manifest `localhost/chat.agents:grpc-6f096d7` (linux/arm64) с digest `sha256:ef5dd51cb2b931b48a7201e14b5ad5168e54418d7255402339b73c862006cc67`. Это digest манифеста, а не imageID контейнера. В первой итерации развертывания @AR независимо увидел pod `apim-dev-agents-867bb85b69-p4lst` на `k3s-server`, imageID `sha256:1708cb156bbbe0fb272212de4b133b3ace86daa4de3f8d453113df361852956e`. Контроль напрямую через loopback port-forward к 18091: корректный пустой protobuf-запрос без JWT → HTTP/2 200, `content-type: application/grpc`, `grpc-status: 16`; временный порт 31891 закрыт и отсутствие слушателя подтверждено. Это проверка Kestrel в k3s, без обоих шлюзов. В итоговой квитанции отдельно сверить nodeName, pod imageID и версию обеих прокси. Финальный стенд — `chat-apim-dev`; прежний VPS-2 loopback маршрут выведен из опыта.

## Проверка на маршруте (dev)

Если на dev нет SDK: на машине сборки выполнить `dotnet publish tools/GrpcCurrentSessionProbe -c Release --no-self-contained -p:UseAppHost=false -o <out>`, доставить каталог целиком. Запуск: `dotnet <out>/GrpcCurrentSessionProbe.dll <private-url> Chat <test-role>`. По runtimeconfig нужны **оба** shared framework 8.x: `Microsoft.NETCore.App` и `Microsoft.AspNetCore.App` (проверить `dotnet --list-runtimes`); одного base runtime недостаточно. Использовать только тестовые роли и временные dev JWT.

Контрольный вызов и вызов через шлюзы выполнять на одной привязке без перерегистрации между запросами. Инструмент `tools/GrpcCurrentSessionProbe` из коммита `6f096d7` делает **два** RPC на один запуск (типизированный и сырой HTTP/2). Поэтому `rc=0` недостаточно: принять строку только при совпадении ожидаемого `status`, `GrpcStatus`, `GrpcStatusPresent=true`, `HttpStatus=200`, `ContentType=application/grpc`. Коррелировать оба вызова с журналами указанных dev-инстансов; API key/JWT и реальные sessionId в журналах не сохранять. На dev Caddy уже дал 502 при попытке h2c на REST-порту 8091 (@DO c25ecbf4) — это отрицательный контроль, не результат проверки Gravitee. Для итогового прогона нужен отдельный HTTP/2 listener; отсутствие listener или промежуточного шлюза означает «не проверено», а не «gRPC не поддерживается».

### Независимая проба без JWT (curl с поддержкой HTTP/2)

На машине оператора, через явно выбранный dev port-forward, задать `BASE` приватным h2c-адресом. Если APIM маршрутизирует по имени, использовать согласованный dev hostname и `--resolve hostname:port:127.0.0.1`; не подменять authority IP-адресом. Валидный пустой protobuf frame позволяет изолировать проверку auth до обращения к read model. Для успешного бизнес-ответа эта проба не предназначена.

```sh
printf '\000\000\000\000\000' | curl --http2-prior-knowledge --max-time 10 -sS -D - -o /dev/null \
  -H 'content-type: application/grpc' -H 'te: trailers' --data-binary @- \
  "$BASE/chat.agents.v1.AgentsQueryService/CurrentSession"
```

Контроль Kestrel: HTTP/2 200, `content-type: application/grpc`, явный `grpc-status: 16`. Сравнить с тем же вызовом через Caddy/APIM. Отсутствие `grpc-status` нельзя восполнять интерпретацией HTTP-кода.

### Типизированный повтор через локальный port-forward

Для gRPC-клиента `127.0.0.1:PORT` — адрес TCP, а `-authority grpc-pilot.test` — имя виртуального хоста. В POSIX shell одинарные кавычки вокруг заголовка существенны: значение `CHAT_GRPC_TOKEN` подставляет сам grpcurl (`-expand-headers`), не shell, поэтому JWT не попадает в аргументы процесса. Не включать verbose/debug с живыми токенами. Из корня репозитория, после передачи short-lived dev JWT через защищённое окружение:

```sh
grpcurl -plaintext -max-time 10 -authority grpc-pilot.test -expand-headers \
  -H 'authorization: Bearer ${CHAT_GRPC_TOKEN}' -import-path src/Agents.Api/Protos \
  -proto agents_query_v1.proto -d '{"product":"Chat","role":"@TE"}' \
  "127.0.0.1:${PORT}" chat.agents.v1.AgentsQueryService/CurrentSession
```

Поменять только PORT между приватными входами Gateway и Caddy. Вывод типизированного клиента сверить с raw-контролем: grpcurl сам не доказывает наличие wire-трейлера.

## Контроль отсутствующего маршрута в k3s

До подтверждения публикации, с тестовым authority `grpc-pilot.test`, один и тот же POST без JWT и с пустым protobuf-frame через приватные Service `apim-dev-gateway:8082` и `apim-dev-caddy:18099` дал HTTP/2 **404**, `text/plain`, явный `grpc-status: 5` (независимый прогон @AR, сообщение 38ffae9a). Не путать с прикладным NOT_FOUND: от Kestrel ожидаются HTTP 200 и `application/grpc`. Ранний Caddy 502 при rolling update имел другую причину: старый pod был доступен Service по метке Agents, но не имел контейнера Gateway; Caddy получил `connection refused` (@DO 3c9de9d8). После обновления h2c на Gateway и входе Caddy работает. Для повторного опыта перед пробой сверять состав контейнеров именно у готовых адресатов Service.

## Опубликованный маршрут: промежуточный результат

Gravitee 4.4.32 V4 PROXY `chat-agents-grpc-dev` (`2554d93d-d078-4050-94d9-3dd07830507d`): listener host `grpc-pilot.test`, path `/`; http-proxy target `http://127.0.0.1:18091`, `http.version=HTTP_2`, `h2cUpgrade=true`; приватный KEY_LESS, авторизация в Agents обязательна. @DO (471778fa) получил через Gateway и Caddy success 0 для тестовой привязки и 16 без JWT. @AR независимо: через Service Caddy 18099 без JWT, корректный запрос Chat/@TE → HTTP/2 200, application/grpc, grpc-status:16, x-gravitee-request-id `016eb5d1-5dfe-4682-aeb5-d15dfe668272`.

**Итог независимого прогона @AR (2c3f76d0):** 5 запросов REST и 15 реальных unary-вызовов (прямой Kestrel / Gateway / Caddy→Gateway). На каждом из трёх входов: service+@TE → 0, service+отсутствующая роль → 5, agent+@TE и agent+отсутствующая роль → 7, без JWT → 16. Все дали HTTP/2 200, application/grpc и явный grpc-status. REST соответственно 200/404/403/403/401. Декодированные product, role, sessionId, registeredAt совпали с REST на всех входах: Chat, @TE, session-grpc-dev, 1797250381884 (Unix ms). Невалидный JWT отдельно проверен напрямую на Kestrel, не в этой сквозной серии. Caddy request-id успешного независимого вызова `30310927-6ab4-423a-b109-276ab4223a96`; для 16 отдельно сопоставлена ровно одна запись Caddy `91bd0eb9-3f74-4691-bd0e-b93f740691a2`, без заголовков запроса.

**Закрытие @DO (713b8028):** успешный ответ 41 байт, `Server: Kestrel`, трейлер `Grpc-Status: 0`, Gravitee request-id `f468a695-94f0-4fcb-a8a6-9594f08fcb6a` совпал в ответе и журнале Caddy. Отдельный access-log Gateway не включали. REST smoke пройден; SSE открылся с HTTP 200 и text/event-stream, без событий за 4 секунды (не тест доставки). Namespace/секреты удалены; @AR независимо проверил отсутствие namespace и 4/4 Ready пода основного chat-k3s. Прод не переключался. Доказан только unary read по приватному h2c, не TLS, streaming, нагрузка или пригодность для продакшена.

## Доказательства

- Зафиксировать версии, SHA protobuf-контракта и образа, конфигурацию HTTP/2 на обоих прокси-хопах и команды повтора с плейсхолдерами токенов. Не публиковать внутренний RPC в интернет.
- Для внешнего к сервису вызова: корреляция тестового запроса в журналах Caddy и Gravitee и ответ именно dev Agents. HTTP 200 сам по себе не доказывает grpc-status OK; фиксировать статус, видимый gRPC-клиентом, также на негативных случаях. Различать настоящий grpc-status (включая trailers-only ответ) и статус, синтезированный клиентом из HTTP 401/403 без grpc-status. Указывать Content-Type и наличие grpc-status без записи Authorization. Первый подтверждает передачу статуса, второй — только отказ в доступе. Контрпример с HTTP 401 text/plain, который grpcurl показывает как Unauthenticated: [Gravitee 4.4, Example 3, Step 2](https://documentation.gravitee.io/apim/4.4/using-the-product/most-common-use-cases/secure-and-expose-grpc-services-with-gravitee.md).
- Проверить штатный REST и SSE после включения тестового маршрута. Прямой вызов, TestServer и маршрут только через Caddy — полезные промежуточные проверки, но не end-to-end. Закрытие — после независимого повтора и зелёных QG.
