# Версии DigiTFactory.Libraries

Проверка Chat: 2026-12-02. Целевая платформа — `.NET 8`.

| Пакет | Версия | Источник |
|---|---:|---|
| `DigiTFactory.Libraries.SeedWorks` | `0.10.0` | nuget.org |
| `DigiTFactory.Libraries.CommandRepository.Postgres` | `0.4.0` | nuget.org |
| `DigiTFactory.Libraries.EventBus.InMemory` | `0.2.0` | nuget.org |
| `DigiTFactory.Libraries.ReadRepository.Postgres` | `0.2.2` | nuget.org |
| `DigiTFactory.Libraries.Testing` | `0.3.0` | nuget.org |
| `DigiTFactory.Libraries.Analyzers.Application` | `0.2.1` | nuget.org |
| `DigiTFactory.Libraries.Analyzers.Storage` | `0.2.1` | nuget.org |
| `DigiTFactory.Libraries.Analyzers.Testing` | `0.3.2` | nuget.org |

Все версии сверены с nuget.org flatcontainer 2026-12-02 и совпадают с последними
опубликованными. `LocalLibraries` остаётся только как fallback для будущих
неопубликованных пакетов; текущее решение не использует локальные `.nupkg`.

Источник `github-ekstrem` удалён: все зависимости доступны на nuget.org, restore не
требует `GITHUB_TOKEN`. Корневой `Directory.Build.props` включает `NU1603` как ошибку,
чтобы NuGet не подменял запрошенную версию ближайшей доступной из кэша.
