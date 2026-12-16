# DO-P2 — сетевые контроли перед передачей стенда

**План, не разрешение на запуск.** Выполняется после ревью обоих авторских планов и явного согласования тестового источника: только в `chat-sdd-pilot`, после запуска зависимостей и Rust, до A/B. Нельзя проверять на prod, активном Board, рабочих inbox, общих сервисах Chat или с их токенами. Манифесты описывают NetworkPolicy; только эти наблюдения из сети pod могут подтвердить проверенные потоки.

## Положительные и парные отрицательные контроли

Сначала подтвердить фактический listener и обычный путь через ClusterIP Service. Для сравнения с отрицательным тестом подтвердить достижимость **того же IP:port назначения** с разрешённого источника непосредственно перед или после пробы. Снимать источник и получателя по UID из свежих снимков, а не угадывать IP. Из пода допустимы только чтение/health или TCP connect; не отправлять A/B. Не выводить строку подключения, содержимое Secret или bearer-токен.

| ID | Источник → цель | Ожидание |
| --- | --- | --- |
| NET-01 | Messages → PostgreSQL TCP/5432 | PostgreSQL принял штатное чтение с ролью `messages_sdd`; отдельно отметить, что адрес совпадает с Ready endpoint пилота. |
| NET-02 | AccessControl → та же PostgreSQL TCP/5432 | Успешное подключение ролью `access_sdd` к `access_sdd`; засвидетельствовать сеть AccessControl, не выполнять запрос вместо неё из сети узла или из PostgreSQL. |
| NET-03 | Messages → AccessControl TCP/8092 | HTTP-ответ с проверенного адреса. Результат [CanWrite](README.md#проверка-готовности-do-p2-машинный-jwt-и-canwrite) фиксируется отдельно: port-forward оператора не является наблюдением трафика из Messages. |
| NET-04 | Messages и AccessControl → DNS `kube-system` UDP/TCP 53 | Запрашивать пилотное Service-имя отдельно по каждому протоколу. Не считать удачный запрос по UDP доказательством TCP. Использовать DNS endpoint фактического узла или согласованный DNS Service, указать испытанный маршрут. Этот тест не проверяет ограничение имён на DNS-сервере. |
| NET-05 | Синтетический pod без сервисной метки → PostgreSQL TCP/5432 | Нет установления TCP при подтверждённом listener из NET-01 или NET-02 на том же IP. Использовать адрес напрямую, чтобы не спутать блокировку DNS и БД. Ошибка пароля или любой PostgreSQL-ответ не являются сетевым deny. |
| NET-06 | Синтетический pod без сервисной метки → AccessControl TCP/8092 | Нет TCP-соединения при положительном контроле NET-03 на том же IP. Любой HTTP-ответ, включая `401/403`, означает достижимость, а не изоляцию. |

Синтетический pod должен быть обычным namespaced pod без `hostNetwork`, Secret, service account token, проброса портов и меток, по которым его поймают Service `messages`, `access` или `postgres`. До его запуска согласовать точный образ (digest), инструмент и удаление конкретного pod. Не менять политики для «удобства диагностики» и не использовать непроверенный образ. Если из разрешённой сети нет средства безопасно выполнить пробу, документировать `NOT VERIFIED` и согласовать способ проверки, а не повторять пробу с узла.

Снимок источника ниже требует отдельный pod без контроллера, на `k3s-server`, с `Never` для pull/restart, обычным service account без автоподстановки токена, без env, проб, hooks и дополнительных контейнеров/томов. Оператор отдельно сверяет явную команду и происхождение образа с согласованным планом; валидатор команду не запускает и не проверяет содержимое образа. Параметры образа и UID берутся из решения и ответа создания, не из сетевых строк.

**Кандидат на ревью, не разрешение на запуск:** использовать уже закреплённый [.NET `e211…` как источник инструментов](https://github.com/Ekstrem/Chat/blob/6089977d8a41545eaaca7c981ec9cdfa637b0b94/7-deploy/board-pilot/audits/do-168-review-inputs-20261215.md#офлайн-кандидат-для-источника-net-0506), не запускать приложение. Для этой ссылки валидатор требует строго `command: ["/usr/bin/sleep"]`, `args: ["120"]`, `activeDeadlineSeconds: 120`, UID/GID `65534`, `runAsNonRoot: true`, read-only rootfs и `drop: [ALL]`. Предлагаемые requests — `20m` и `32Mi`, limits — `100m` и `96Mi`; учитывать их отдельно от трёх Deployment. Если runtime сообщает config ID, подходит только закреплённый config digest `d8a76b2b…`, даже если оператор и снимок одинаково указывают другой. Эти параметры — только требования к снимку: реальный запуск, наличие ресурсов и уборка pod по UID ещё не проверены. Другой образ или профиль пересогласовать, не использовать его для обхода проверки.

### Кандидат NET-04: `dig` с раздельным транспортом

На ARM64-узле найдены `/usr/bin/dig` (BIND 9.18.39) и `/usr/bin/nsenter` (util-linux 2.37.2). Кандидат на согласование — запуск **одного** запроса штатным `dig` из сетевого namespace каждого проверенного pod Rust/AccessControl, с сохранением только его сетевого контекста и без изменения образа, Deployment, DNS или доступа. Вход в namespace и живые запросы **не проверялись**. Нужен отдельно согласованный способ привязать сетевой namespace к ожидаемому namespace UID, pod UID, фактическому container ID и `hostNetwork=false`; при смене pod или непроверенной привязке — STOP. Не использовать произвольный PID, хостовую сеть или привилегированный диагностический pod вместо проверенного источника. До одобрения этот метод остаётся кандидатом; если нельзя подтвердить эквивалентность сетевого источника для CNI, оставить `NOT VERIFIED`.

Из выбранного сетевого контекста — один запрос UDP и один TCP на проверенный DNS-адрес этого pod (`53`), только для полного имени пилотного ClusterIP Service с завершающей точкой и фактическим cluster domain. Отдельно сверить имя и ожидаемый `A`/`AAAA` с Service, не подставлять внешнее имя или произвольный резолвер. Параметры запроса, проверенные на loopback:

```text
dig -r @<согласованный-DNS-IP> -p 53 -q <полное-пилотное-имя> -t A +noall +comments +question +answer +stats +tries=1 +time=2 +notcp +ignore
dig -r @<согласованный-DNS-IP> -p 53 -q <полное-пилотное-имя> -t A +noall +comments +question +answer +stats +tries=1 +time=2 +tcp
```

Для IPv6-адреса пилотного Service заменить `A` на `AAAA` в обеих пробах. `-r` исключает влияние пользовательского `.digrc`; [пара `+notcp +ignore` отключает повтор по TCP при усечённом UDP](https://bind9.readthedocs.io/en/latest/manpages.html#dig-dns-lookup-utility). Считать успешным только `NOERROR` без флага `tc`, с ожидаемым ответом на заданный вопрос, IP DNS-назначения и нужным транспортом. Код `dig=0`, пустой ответ, усечённый UDP или успех TCP после него не подтверждают UDP. Зафиксировать отдельно протокол/time/pod UID/DNS IP/результат; этот опыт не доказывает, что приложение использовало тот же путь или что DNS ограничения действуют для иных имён.

`python -B test_dns_transport_fixture.py --dig /usr/bin/dig` — отдельная офлайн-регрессия. Она запускает только одноразовый loopback-резолвер с синтетическим ответом. Проверены UDP-only, TCP-only, отсутствие fallback при `+ignore` и отдельный контроль, где fallback без `+ignore` действительно происходит. Это не результат NET-04 из сети pod.

После ревью сохранять stdout каждой отдельно успешной команды, не смешивать UDP и TCP в одном файле. Сверить содержание локально:

```text
python3 -B check_dns_reply.py probe.txt --service-name <полное-пилотное-имя> --service-ip <ClusterIP-из-Service> --dns-ip <согласованный-DNS-IP> --protocol UDP
```

Для TCP передать отдельный файл и `--protocol TCP`. Проверка требует ровно один вопрос и ответ нужного семейства, `NOERROR` без `tc` и сообщения о повторе, точный DNS IP/53 и фактический транспорт из строки `SERVER`. Пустой, лишний, усечённый ответ или ответ от другого резолвера — `STOP` независимо от кода завершения `dig`. Сохранять `PASS` отдельно для двух протоколов из каждого проверенного pod. Scope `DO-P2/dig-output-only` проверяет файл, не происхождение файла: namespace UID, pod UID, способ входа в сеть и связь IP с живым Service/DNS фиксирует оператор. Без этого или без живых четырёх проб NET-04 остаётся `NOT VERIFIED`.

#### Сверка четырёх наблюдений одного прогона

Только для согласованных проб собрать `dns-receipt.json`: `runId`, `namespace=chat-sdd-pilot`, `namespaceUid` и `checks` из четырёх записей. В каждой записи `source` (`messages` или `access`), `podUid` подтверждённого источника, `protocol` (`UDP` / `TCP`), `observedAt` в UTC, `exitCode` исходной команды и ровно один `stdout` из сохранённого вывода `dig`. Не добавлять kubeconfig, Secret или сырой Pod spec. Оператор берёт ожидаемые UID, адреса DNS каждого pod и проверенный ClusterIP из независимых квитанций, не из самого файла DNS.

```text
python3 -B check_dns_matrix.py dns-receipt.json --rust-ready rust-ready.json --access-ready access-ready.json --network-rust network-rust.json --run-id <UUID-опыта> --namespace-uid <UID-из-create> --service-name <полное-пилотное-имя> --service-ip <ClusterIP-из-Service> --messages-dns-ip <DNS-IP-Rust> --access-dns-ip <DNS-IP-AccessControl> --max-span-seconds <согласованный-интервал>
```

Сначала получить `network-rust.json` по инструкции ранбука и только потом выполнять четыре запроса. Для указанного имени `--service-ip` должен быть одним из ClusterIP этого Service в независимой квитанции того же прогона и namespace, а не адресом другого Service или pod. Для dual-stack явно выбрать один из зафиксированных ClusterIP и семейство запроса. Утилита повторяет сверку stdout, связывает оба протокола с точным UID каждого готового pod, отклоняет повтор одного и того же stdout, требует нулевой код всех команд и проверяет порядок относительно готовности endpoint, снимка Services и общего интервала наблюдений. `PASS` с `dnsLiveVerified: false` означает только согласованность переданных материалов. Подлинность, свежесть, способ получения сетевого контекста и результат именно NET-04 подтверждает оператор по согласованному плану. Не использовать синтетику из тестов как квитанцию пилота.

## Квитанция и STOP

- Сохранить только ID пробы, время UTC, namespace/UID, источник и получателя, протокол/порт, класс результата (`connected`, `no TCP response`, `auth rejected`, `inconclusive`) и ID парного контроля. Не архивировать raw Pod spec или дампы.
- Если listener не подтверждён, endpoint сменился, DNS не разрешился в TCP-пробе по имени, либо виден только отказ с уровня приложения, не засчитывать сетевой deny. Тайм-аут без парного положительного контроля тоже не доказывает NetworkPolicy.
- NET-05/06 проверяют совокупный результат ingress/egress для выбранного источника, не каждый контроллер по отдельности. Запрос kubelet, `kubectl port-forward` и запросы с `k3s-server` могут проходить иначе; они не заменяют эти измерения. Этот набор не является доказательством поведения всех протоколов или межnamespace-маршрутов.
- Не передавать стенд для A/B при неожиданной достижимости или неподтверждённой требуемой изоляции. Результаты этой матрицы отделить от JWT, durable log и SSE replay.

### Офлайн-сверка парных TCP-квитанций

До TCP-проб сохранить `postgres-ready.json` из [проверки PostgreSQL и тома](README.md#квитанция-готового-postgresql-pod-до-accesscontrol), исходную [квитанцию двух ролей и OID баз](README.md#квитанция-do-p2-разделение-баз-и-ролей) и свежие `rust-ready.json`, `access-ready.json` из [проверки endpoint](README.md#квитанция-do-p2p4-версия-единственного-endpoint-messages) с фактическим `--observed-at` для каждой. Использовать один UUID опыта и UID namespace, полученный при его создании, не брать его из самой TCP-квитанции.

Для NET-01/02 выполнить [read-only SQL](tcp_sql_witness.sql) по согласованному TCP-маршруту к проверенному PostgreSQL pod, из сети соответствующего pod и под его собственной LOGIN-ролью. Пример для согласованного `psql`: `psql -X -qAt -v ON_ERROR_STOP=1 -f tcp_sql_witness.sql` с заранее проверенными параметрами TCP-подключения к пилоту; не передавать DSN с паролем аргументом. SQL отдаёт только сведения о текущей сессии из `pg_catalog`, не читает данные приложения и не требует `sdd_admin` или новых grants. Если клиент из сети pod недоступен или адрес преобразован и не совпадает с проверенным, оставить `NOT VERIFIED`, не подставлять IP вручную и не заменять пробу запуском из узла или PostgreSQL pod.

Для NET-03 после допуска выполнить команду **из проверенного Rust pod**. Вместо `ACCESS_POD_IP` подставить канонический IP pod из `access-ready.json` (`[IPv6]` для IPv6), не имя Service и не адрес port-forward. `-q` первым аргументом отключает пользовательский конфиг curl; прокси и переход по redirect не используются; тело и заголовки не сохраняются. JWT не передаётся.

```text
curl -q --noproxy '*' --globoff --silent --show-error --connect-timeout 2 --max-time 5 --output /dev/null --write-out 'net03|%{local_ip}|%{remote_ip}|%{remote_port}|%{http_code}|%{num_redirects}|%{num_connects}|%{url_effective}\n' 'http://ACCESS_POD_IP:8092/hc'
```

Сохранить код завершения и единственную строку stdout как `httpWitness: {exitCode, summary}` в NET-03. Требуются код завершения `0`, финальный HTTP `200`–`599`, одно соединение без переходов, исходящий IP Rust pod и фактический IP/порт AccessControl. Например, `403` подтверждает достижимость, а не авторизацию или `CanWrite`. Если метаданные curl отсутствуют или не сходятся с адресами, не считать NET-03 положительным контролем для NET-06.

Для NET-05/06 после отдельного согласования кандидата — по одному вызову следующей команды из проверенного синтетического pod, **без TTY**. Подставить `NET-05` и канонический IP PostgreSQL pod с `5432`, либо `NET-06` и канонический IP AccessControl pod с `8092`. Только литерал IP из проверенной квитанции, не DNS-имя; IPv6 здесь без скобок. Редирект Bash открывает TCP и не отправляет полезную нагрузку. Использовать фиксированный предельный интервал `2s`, иначе квитанция не относится к этой команде.

```sh
BASH_ENV= ENV= LC_ALL=C /usr/bin/timeout --kill-after=1s 2s /usr/bin/bash --noprofile --norc -c '
  printf "%s|%s|%s|begin\n" "$1" "$2" "$3"
  if { : >"/dev/tcp/$2/$3"; } 2>/dev/null; then
    printf "connected\n"
    exit 0
  fi
  printf "connect-error\n"
  exit 42
' net-negative PROBE_ID POD_IP PORT
```

Сохранить `tcpWitness: {exitCode, summary, stderrEmpty}`: код завершения команды, stdout и признак пустого stderr (сам stderr не сохранять). Только `124` с единственным маркером `begin` точной пробы/адреса/порта и пустым stderr соответствует `no-tcp-response`. `connected` означает неожиданную достижимость; немедленный отказ, ошибка клиента, сигнал, отсутствие маркера или сбой `exec` — `NOT VERIFIED`, не сетевой deny. Парный положительный контроль обязателен; `124` сам по себе не устанавливает причину тайм-аута или действие NetworkPolicy.

```text
python -B check_network_pairs.py tcp-receipt.json --namespace-uid <UID-из-create-namespace> --postgres-ready postgres-ready.json --messages-ready rust-ready.json --access-ready access-ready.json --database-roles database-roles.json --synthetic-pod synthetic-pod.json --synthetic-uid <UID-из-create-pod> --synthetic-image <согласованный-ref-по-digest> --synthetic-observed-at <UTC-снимка> --max-gap-seconds <согласованный-интервал>
```

Скрипт сверяет готовые квитанции до времени первой TCP-пробы, а снимок `synthetic-pod.json` — до обеих отрицательных проб. Если runtime сообщает config ID вместо manifest digest, указать только независимо сверенный `--synthetic-config-id sha256:…`; не брать его из самого снимка. Сохранять в отчёте только итоговую квитанцию, не raw Pod JSON. Интервал между парными пробами фиксируется заранее по тем же часам оператора, не по часам pod; положительный контроль допустим непосредственно до или после отрицательного. Ни одной сетевой операции скрипт не выполняет.

Для `.NET e211…` нужна именно закреплённая ссылка, не alias того же manifest. Снимок должен содержать `status.startTime`, `state.running.startedAt` и `restartCount: 0`. Снимок снимается не раньше запуска контейнера; обе отрицательные пробы должны **завершиться строго до** `status.startTime + 120s`. Для NET-05/06 в `observedAt` указывать момент завершения, не начала. Оператор предварительно сверяет UTC часов узла и оператора; при неизвестном смещении или неясной границе — `NOT VERIFIED`. Вычисленный `syntheticPodDeadlineAt` не доказывает, что kubelet не остановил pod раньше, или что он удалил объект по истечении времени.

- Один объект JSON: `runId` (канонический UUID опыта), `namespace` (`chat-sdd-pilot`), `namespaceUid` и `checks` (по одной строке для NET-01/02/03/05/06). Снимать ровно один экземпляр каждого источника/получателя, в том числе один синтетический pod на две отрицательные пробы.
- В строке: `id`, `source` (`messages`, `access` или `synthetic`), `sourceUid`, `target` (`postgres` или `access`), `targetUid`, `targetIp` (проверенный IP pod), `port`, `protocol` (`TCP`), `observedAt` (в UTC) и `result`. Для NET-01/02 — `sql-read`, поля `database`, `role` (`messages_sdd` или `access_sdd` соответственно) и объект `sqlWitness` — единственная JSON-квитанция SQL. Сверяются исходный OID базы и наблюдённые сервером IP клиента, IP и порт сервера; одноимённая БД другого OID не годится. Для NET-03 — `http-response`; для NET-05/06 — только `no-tcp-response` и `pairedWith` с ID подходящего положительного контроля. Не вкладывать DSN, токены, raw Pod spec или произвольные ответы.
- Для NET-05/06 также обязателен `sourceIp`: обе строки должны совпадать по `sourceUid`/`sourceIp` с одним проверенным синтетическим pod. Цели PostgreSQL/AccessControl связаны с UID и IP проверенных pod, источники Rust/AccessControl — с UID. Также отклоняются неправильная роль БД, ответ приложения на отрицательную пробу или просроченная пара. `PASS` имеет scope `DO-P2/tcp-pair-consistency-only`; `dns` остаётся `NOT VERIFIED`. Вывод проверяет метки на переданном снимке, но не подлинность снимка, непрерывную неизменность pod, фактическое действие CNI или допуск A/B. NET-04 и живые проверки не заменяются этой сверкой.

### Общая сверка перед передачей Rust в опыт

Для общей квитанции повторно прочитать исходные TCP/DNS-наблюдения и использовать **те же** `rust-ready.json`, `access-ready.json` и `network-rust.json`. Все измерения должны быть не раньше общего снимка NetworkPolicy/Services, а разница между первым и последним — не больше заранее согласованного общего окна. Оно не заменяет меньший допустимый разрыв для пар TCP. Исходные сроки, UUID, UID namespace и адреса resolver вводит оператор, не берёт их из проверяемой квитанции.

```text
python -B check_network_preflight.py --tcp-receipt tcp-receipt.json --dns-receipt dns-receipt.json --postgres-ready postgres-ready.json --rust-ready rust-ready.json --access-ready access-ready.json --database-roles database-roles.json --synthetic-pod synthetic-pod.json --network-rust network-rust.json --run-id <UUID-опыта> --namespace-uid <UID-из-create-namespace> --service-name <проверенное-Service-имя> --service-ip <ClusterIP-из-network-rust> --messages-dns-ip <резолвер-Rust> --access-dns-ip <резолвер-AccessControl> --synthetic-uid <UID-из-create-pod> --synthetic-image <согласованный-ref-по-digest> --synthetic-observed-at <UTC-снимка> --max-gap-seconds <интервал-пары> --max-span-seconds <общее-окно>
```

При необходимости передать тот же независимо сверенный `--synthetic-config-id`. Сохранить только итоговую квитанцию `DO-P2/network-preflight-consistency-only` с временами, UID и парными контролями. `PASS` означает, что исходные записи согласованы, а не что скрипт повторил сетевые запросы; `dnsLiveVerified` и `networkIsolationLiveVerified` всегда `false`. Живые наблюдения и решение о допуске остаются отдельными.
