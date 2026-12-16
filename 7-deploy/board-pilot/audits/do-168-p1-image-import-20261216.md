# DO-168 / DO-P1 — импорт четырёх закреплённых образов в containerd (k8s.io)

**Дата:** 2026-12-16 21:39–21:46 UTC (2026-12-17 00:39–00:46 МСК). Основание: планы приняты @AR ([`2a0cf45`](https://github.com/Ekstrem/Chat/commit/2a0cf459196169db539bcf2f12f5dd82f5656804)); поручение владельца через @LM (`eb5cf7a6`) — подготовка DO-P1/P2, **не запуск**. Никаких pod/namespace/Secrets не создавалось, A/B не отправлялось, prod/активный Board не затрагивались.

## Последовательность (по [image-staging.md](https://github.com/Ekstrem/Chat/blob/7a5520478f4e68b6909d141c6695e8e473493a6d/7-deploy/sdd-sse-pilot/image-staging.md#последовательность-после-ревью))

1. **Исходные архивы сверены по полному SHA-256** на `k3s-server` до импорта:
   - Rust `chat-messages-1ee47b2-arm64.oci.tar` — `c3fc70523ec321ab124c591e926768f63b2e426e446108a46feb149b71fb7844` (совпал с [OCI-lock](do-168-image-review-lock.json));
   - PostgreSQL `postgres16-d0205a11-arm64.oci.tar` — `52dafa6bd2030cf8e9cda2db6e1c08a3ad4c71b302c354aa7b142a103b6085fe` (совпал).
2. **Бюджет ФС** — `check_staging_space.py` (`serial`, staging `/var/tmp`, containerd `/var/lib/rancher/k3s/agent/containerd`, local-path `/var/lib/rancher/k3s/storage`): **PASS**; все три роли на одном `ext4`, доступно `152137351168` байт и `14297972` inode, требуется `5783626526` байт и `236146` inode. `/tmp` — tmpfs, для staging не использовался.
3. **Фактический snapshotter CRI** — `overlayfs`, прочитан из `/var/lib/rancher/k3s/agent/etc/containerd/config.toml` (`[plugins.'io.containerd.cri.v1.images']`), не подставлен по умолчанию. Это закрыло прежний открытый пункт «фактический snapshotter не подтверждён».
4. **Импорт** (`ctr -n k8s.io images import --platform linux/arm64 --digests`):
   - Rust с `--base-name localhost/chat-rust-sdd` → `localhost/chat-rust-sdd@sha256:9507fb34…` (manifest) и `…@sha256:96da60e0…` (index, совпал с OCI-lock);
   - PostgreSQL с `--base-name docker.io/library/postgres` → `docker.io/library/postgres@sha256:d0205a11…` (manifest) и `…@sha256:75108fa2…` (index, совпал). Тег `postgres:16` **не менялся** и по-прежнему указывает на index `ce811508…`.
5. **Alias без force** для уже находившихся в кэше образов (их теги `arm-k3s` не тронуты): `ctr images tag` создал `localhost/chat.messages@sha256:e211e8a2…` и `localhost/chat.accesscontrol@sha256:177ca520…`.
6. **Побайтовая предзапусковая проверка** — `check_local_images.py --verify-layer-bytes --snapshotter overlayfs --json`: **overall PASS, 4×PASS** ([точный JSON](do-168-p1-image-preflight-20261216.json)). Для каждого образа: target — platform **manifest**, не index; config digest совпал с OCI-lock (`0f47eaec…`, `15316c33…`, `8439fd0c…`, `d8a76b2b…`); CRI `imageID` = config digest; слои проверены по байтам через `content get` — 13/13, 7/7, 7/7, 3/3; `snapshotterReadiness: ready` для всех четырёх точных ссылок.

## Результат

Все четыре exact refs из [OCI-lock](do-168-image-review-lock.json) присутствуют в `k8s.io` и готовы в `overlayfs`:

| Роль | Exact ref | Manifest digest |
| --- | --- | --- |
| Rust | `localhost/chat-rust-sdd@sha256:9507fb34…` | `9507fb3400165998d038bd6e885b35e665eb91c7be5d18efc399edf43b73ea24` |
| .NET-возврат | `localhost/chat.messages@sha256:e211e8a2…` | `e211e8a2a7ca2b36c348b2a646db70f9bec65cdbdfad566c71753795ac27e6fb` |
| AccessControl | `localhost/chat.accesscontrol@sha256:177ca520…` | `177ca5204d171a7fb01072bc7d2c5b496b5405fe8c2cfa0b0bf82480f4b74b02` |
| PostgreSQL | `docker.io/library/postgres@sha256:d0205a11…` | `d0205a117858d3e6cb6b6a47fa4803c92cf14c393efd26dffb5d4f989ddd968c` |

Инструменты проверки скопированы в `/var/tmp/do168-verify` (только read-only скрипты; отдельная уборка — при финальной зачистке пилота).

## Границы

Это подготовка по DO-P1, не запуск: pod'ы и namespace `chat-sdd-pilot` ещё не созданы (DO-P2 — следующий шаг), A/B-сценарий и SSE не выполнялись, JWT не создавались. `ready` в snapshotter — состояние инструментов containerd, не проверка содержимого распакованных файлов и не разрешение прогона. Формальная приёмка результата — за @AR.
