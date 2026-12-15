# DO-168: резервный вариант сборки .NET Messages

Это альтернативный OCI-кандидат на ревью, не замена `e211e8a2…` и не разрешение на развёртывание. Для существующего `e211e8a2…` вывод [сверки по PDB](do-168-dotnet-return-source.md) не меняется: в нём подтверждён проверенный срез исходников, но не полный процесс исходной сборки.

- `dotnet publish` выполнен в отдельном чистом detached worktree `ddc4fd96cf363fabf574dfa49287597e6698b17a`, SDK `8.0.419`, Release, `linux-arm64`, framework-dependent, `UseAppHost=false`, `ContinuousIntegrationBuild=true`, `SourceRevisionId=ddc4fd96cf363fabf574dfa49287597e6698b17a`. Исходники не правились, приложение не запускалось.
- Первый offline restore обнаружил отсутствие трёх runtime/host packs `8.0.25`. Получены ровно `Microsoft.NETCore.App.Runtime.linux-arm64`, `Microsoft.AspNetCore.App.Runtime.linux-arm64` и `Microsoft.NETCore.App.Host.linux-arm64` этой версии из `api.nuget.org`; все три прошли `dotnet nuget verify --all` с авторской подписью Microsoft и подписью NuGet.org. Итоговый restore использовал только временный локальный feed и существующий локальный fallback-кэш; новых feeds/credentials в рабочий профиль не добавлял. Publish шёл с `--no-restore`.
- Семь выходных сборок Chat/Messages содержат `+ddc4fd96cf363fabf574dfa49287597e6698b17a`; `runtimeTarget` соответствует `linux-arm64`, runtime не включён в publish. В [машиночитаемой квитанции](do-168-dotnet-rebuild-publish-sha256.json) — 68 файлов с SHA-256 и 65 разрешённых библиотек NuGet с `sha512` из restore graph. Это запись результата сборки, не независимая подпись и не гарантия побитового воспроизведения из любого кэша.
- Локальный архив артефакта `messages-dotnet-ddc4fd9-sdk8.0.419-linux-arm64-publish.zip`, размер `5192303` байт, SHA-256 `d2a5cb3e0f25cc4f0747e9b0a09ff0daed3759c87483ea66e8bced5f9e764d1c`. После упаковки заново проверены CRC и SHA-256 всех выходных файлов. Сам архив не помещён в Git.

## Runtime для возможного нового образа

В config прежнего `e211e8a2…` — ASP.NET Runtime `8.0.34`, entrypoint `dotnet Messages.Api.dll`. Публичный ARM64 base [`mcr.microsoft.com/dotnet/aspnet@sha256:f833823e331b9f10b255241fcbda96e3ce939e2e09e539fc32f2e597c27cc42e`](https://mcr.microsoft.com/v2/dotnet/aspnet/manifests/sha256:f833823e331b9f10b255241fcbda96e3ce939e2e09e539fc32f2e597c27cc42e), config `sha256:a2e90712f6e4c12cfc1eaef2cda3fc131aa4b167a80fce6a4259df91c77d1cbf`: manifest и config сверены по SHA-256, `linux/arm64`, все шесть **несжатых** base `rootfs.diff_ids` совпадают по порядку с base-частью прежнего образа. Сжатые manifest layers сравнивались отдельно и не объявляются идентичными.

## Квитанция OCI-упаковки

Упаковка на ARM64 через существующий Docker Buildx (`--platform linux/arm64 --network none --provenance=false --sbom=false --output type=oci,dest=...`), без запуска бинарников и без `--load`/push. [Dockerfile](do-168-dotnet-fallback.Dockerfile) содержит только закреплённую базу, копирование `publish/` из проверенного архива, метки и прежний entrypoint. Локальный .NET 8 SDK остался инструментом компиляции; его контейнерный `PublishContainer` с digest-only базой отклонил упаковку (`MSB4044`, требуется BaseImageTag). Обхода через плавающий тег не было.

| Идентификатор | Значение |
| --- | --- |
| OCI manifest, `linux/arm64` | `sha256:2bf8158ad73f652b7a9787ad733c7ab04e51db92c958cd15c15275a5d244fab4` |
| OCI config | `sha256:946381012dddd1b44556ee07983d53443f98fb902c3fc8f7a36f2aba0484cf3a` |
| OCI layout index | `sha256:86618bd823baf8e10eca02a23bc0ec63985fb05912e7c8205882a094518329e5` |
| `messages-dotnet-ddc4fd9-arm64-fallback.oci.tar` | `c0db9679a63b13f5dd287907de7f356b47a0b7fc6101f5612cda25d6d9a5e289` (SHA-256 tar, `95008256` байт) |

Сверены manifest/config, все восемь сжатых blobs и их `rootfs.diff_ids`. Первые шесть `diff_ids` равны прежней базе; все 68 файлов в слое `/app` побайтово совпали с квитанцией `dotnet publish`; OCI-метка Git SHA подтверждена. Копия OCI в локальном кэше DO-168 совпала по SHA-256. В k3s containerd новый образ не импортировался и существующие теги/образы не менялись.

Открытый выбор на ревью: прежний manifest `e211e8a2…` со свидетельством по исходникам либо резервный `2bf8158a…` с зафиксированной повторной сборкой. Если выбран резервный, нужен новый pin, проверка runtime/API и согласование эксперимента на этой паре версий. Стенд, рабочие нагрузки и Board не менялись. Совместимость и SSE replay запуском не проверены.
