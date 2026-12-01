# QG-210 не распознаёт `IAggregateProviderWithCompletion`

Дата: 2026-12-01. Пакет: `DigiTFactory.Libraries.Analyzers.Application 0.2.0`.

## Факт

`CommandHandlerProviderAnalyzer` проверяет только `parameter.Type.Name == "IAggregateProvider"`.
Поэтому handler с `IAggregateProviderWithCompletion<IChat, IChatAggregate>` получает ошибку QG-210,
хотя этот интерфейс наследует `IAggregateProvider<,>` и одновременно обязателен по QG-110.

## Почему это gap библиотеки

Одновременно выполнить QG-110 и QG-210 канонической сигнатурой нельзя. Подавление QG-210 или
фиктивный неиспользуемый параметр скрывали бы дефект и не применяются.

## Временная совместимая форма

Конструктор принимает базовый `IAggregateProvider<,>`. Перед вызовом
`GetAggregateWithCompletionAsync` handler проверяет, что реализация также поддерживает
`IAggregateProviderWithCompletion<,>`; DI регистрирует один `AggregateProvider` под обоими
интерфейсами. Это не альтернативная инфраструктура и не отключение гейта.

## Исправление в DTF

Analyzer должен принимать `IAggregateProviderWithCompletion` или проверять совместимость через
`AllInterfaces`/base type, а не точное имя. После публикации исправления убрать приведение и
вернуть прямую инъекцию `IAggregateProviderWithCompletion`.
