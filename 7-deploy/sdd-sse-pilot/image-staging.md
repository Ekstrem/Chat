# DO-168: подготовка локальных image references

Планируется **после** ревью двух авторских планов @AR, **до** запуска подов. Сейчас выполнены только read-only сверки. Все четыре полные ссылки — в `IMAGES` [рендера](render.py); образы не тянуть по меняющимся тегам. Ключевое различие: manifest digest закрепляет артефакт в манифесте Kubernetes, config digest ожидается как `status.id` локального CRI, а SHA-256 tar проверяет перенос архива. Подмена одного другим недопустима.

## Что проверено на `k3s-server`

| Артефакт | Откуда брать | Что подтвердилось |
| --- | --- | --- |
| Rust `9507fb34…` | Исходный `MRD-001-HTTP-1ee47b2-arm64.oci.tar` | SHA-256 архива `c3fc70523ec321ab124c591e926768f63b2e426e446108a46feb149b71fb7844`; в OCI один `linux/arm64` manifest, config `0f47eaec…`, все 3 слоя сверены по размерам и SHA-256. В config метки Rust `1ee47b2…` и DTF `53c806b…` совпали. OCI не импортирован. |
| .NET `e211e8a2…` | `messages-dotnet-e211e8a2-arm64.oci.tar.gz` или локальные blobs `e211…` | Существующая запись `localhost/chat.messages:arm-k3s` указывает прямо на platform manifest, CRI по тегу возвращает config `d8a76b2b…`; точная ссылка по digest пока не резолвится. |
| AccessControl `177ca520…` | `accesscontrol-177ca520-arm64.oci.tar.gz` или локальные blobs `177c…` | Тег `localhost/chat.accesscontrol:arm-k3s` указывает прямо на platform manifest; CRI по тегу возвращает config `8439fd0c…`; точная ссылка пока не резолвится. |
| PostgreSQL `d0205a11…` | `postgres16-d0205a11-arm64.oci.tar` | Собран отдельный OCI-архив из неизменённых blobs дочернего manifest. В кэше `postgres:16` всё ещё указывает на многоархитектурный index `ce811508…`. Config `15316c33…` совпадает с ID по тегу. OCI не импортирован, точная ссылка пока не резолвится. |

Проверены `containerd v2.3.7-k3s1` и доступность флагов `ctr images import` (`--platform`, `--base-name`, `--digests`) по локальному `--help`. Целевой namespace отсутствовал. Это не результат импорта и не подтверждение готовности.

Проверка площадки без создания ресурсов: `k3s-server` — `Ready`, `linux/arm64`, hostname совпадает с `nodeSelector`, нет блокирующих taints и признаков `MemoryPressure`, `DiskPressure`, `PIDPressure`. StorageClass `local-path` — `rancher.io/local-path`, `WaitForFirstConsumer`, `Delete`; на файловой системе provisioner было 142 GiB свободно при заявке пилота 2 GiB. Это не доказательство выделения тома или дисковой квоты. Селектор `kube-system` / `k8s-app=kube-dns` совпадает с Ready DNS endpoint; на узле есть цепочки NetworkPolicy controller. Допустимые и запрещённые потоки самого пилота проверяются отдельно после развёртывания.

Квитанция PostgreSQL: размер `164751360` байт, SHA-256 tar `52dafa6bd2030cf8e9cda2db6e1c08a3ad4c71b302c354aa7b142a103b6085fe`. В `index.json` единственный дескриптор прямо на `sha256:d0205a117858d3e6cb6b6a47fa4803c92cf14c393efd26dffb5d4f989ddd968c`, config `sha256:15316c337be9290eff799ec243b007491d7602901ffc16c0428ad018f8059935`, `linux/arm64`. Manifest, config и все **13 слоёв** повторно сверены по размерам и SHA-256 из готового файла. Архив сохранён на целевом узле в scratch и скопирован в локальный кэш DO-168; SHA-256 копии совпал. Применён только `ctr content get`, без записи в containerd.

Квитанции переносимых архивов .NET и AccessControl: [экспорт из локального CAS](archive_cached_image.py) берёт по digest неизменённые Docker v2 manifest/config/layers и добавляет одноархитектурную OCI-обёртку. Gzip сжимает внешний tar, а не переупаковывает blobs. Каждый архив независимо проверен после копирования: исходный manifest, config, платформа `linux/arm64`, семь слоёв по размеру и SHA-256. Сервисные образы не пересобирались и не импортировались.

| Локальный архив | Размер, байт | SHA-256 внешнего файла |
| --- | ---: | --- |
| `messages-dotnet-e211e8a2-arm64.oci.tar.gz` | 96185802 | `9ff1277e7d204a7ffa6053322ed6b98d5a30e18aa2693062aaf51c2b64047f8a` |
| `accesscontrol-177ca520-arm64.oci.tar.gz` | 96135407 | `077fa231b6c0218cbc77fed40d2522eabf40544d69826d0153e538b0d899ebfa` |

## Последовательность после ревью

1. Перед изменениями повторить read-only сверку цели и кэша. Проверить исходный архив Rust по полному SHA-256. Использовать для импорта отдельное имя `localhost/chat-rust-sdd`. На целевой реализации CLI проверить ожидаемое поведение `ctr images import` с `--platform linux/arm64 --base-name localhost/chat-rust-sdd --digests`: нужен именно `localhost/chat-rust-sdd@sha256:9507…`, не имя index. Архив Rust не содержит полного имени образа в дескрипторе index; `--base-name` передаётся явно. Поведение после импорта пока не проверялось.
2. Для .NET и AccessControl повторно сверить **target manifest** каждого source-тега с закреплённым digest прежде, чем использовать его как источник нового alias. При совпадении добавить новое имя `repository@sha256:…` через `ctr images tag` в `k8s.io`, не использовать `--force` и не трогать исходные записи. Если кэш потерян или общий тег указывает на другой digest, взять переносимый архив с известным SHA-256, распаковать только внешний gzip и передать неизменённый OCI tar на import с отдельной проверкой результирующего `Target.Digest`. Если точная запись уже существует, проверить её, не перезаписывать. Если CRI не видит alias, остановиться и разбирать путь import/CRI; не подменять Kubernetes-ссылки тегами.
3. Для PostgreSQL **нельзя** делать alias из `postgres:16` напрямую: имя с digest дочернего manifest тогда может указывать на index. Взять отдельный проверенный архив из квитанции и повторить проверку tar SHA-256 перед переносом/импортом. Ожидаемые параметры импорта: `--platform linux/arm64 --base-name docker.io/library/postgres --digests`; целевая запись должна указывать на `d0205a11…`. Если нужно воспроизвести архив, взять `manifest`, `config` и `layers` из CAS по digest, не переписывать их; OCI-обёртка `index.json` должна ссылаться прямо на `d0205a11…`. Фильтр `ctr images export --platform linux/arm64` сам по себе не доказывает такую замену index. Не менять `postgres:16`.
4. `python3 -B check_local_images.py` на выбранном узле должен дать 4×PASS. Скрипт проверяет точную запись в image store: её `Target.Digest` и тип должны соответствовать platform manifest, а не index. Затем проверяет `linux/arm64` по config и сверяет CRI image ID с этим config. Один config может быть общим для index и дочернего manifest, поэтому проверка одного CRI ID недостаточна. Записать в квитанцию узел и `reference → Target.Digest → CRI image ID`. Только затем переходить к runtime-проверкам изоляции и авторизации.

STOP: любой дрейф digest, подмена index на manifest или наоборот, неразрешимая точная ссылка либо необходимость изменения общих тегов. При частичном изменении фиксировать добавленные refs отдельно; не делать массовый prune и не удалять общие образы или пользовательские теги.
