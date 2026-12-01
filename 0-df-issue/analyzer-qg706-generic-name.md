# QG-706 не видит `WebApplicationFactory<T>`

Дата: 2026-12-01. Пакет: `DigiTFactory.Libraries.Analyzers.Testing 0.3.0`.

`ApiSuitePresenceAnalyzer` ищет только `IdentifierNameSyntax` с именем
`WebApplicationFactory`. Наследование `WebApplicationFactory<Program>` представлено
`GenericNameSyntax`, поэтому реальный self-hosted suite не распознаётся.

Совместимая форма без подавления:

```csharp
using WebApplicationFactory = Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>;
public sealed class PostgresApiFactory : WebApplicationFactory, IAsyncDisposable { /* ... */ }
```

В DTF analyzer должен учитывать `GenericNameSyntax` и проверять базовый тип семантически.
Alias не заменяет поведенческие API-тесты и не отключает гейт.
