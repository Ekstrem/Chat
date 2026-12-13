using System.Reflection;
using DigiTFactory.Libraries.Testing;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>
/// QG-702: каждый бизнес-метод агрегата и каждый инвариант обязаны иметь тест.
/// Рефлексивная проверка: если метод появился без теста или инвариант без кейса отказа — сборка падает.
/// </summary>
public sealed class AggregateCoverageTests
{
    private static bool IsTestMethod(MethodInfo method)
        => method.GetCustomAttributes(typeof(FactAttribute), true).Length > 0
           || method.GetCustomAttributes(typeof(TheoryAttribute), true).Length > 0;

    [Fact]
    public void Aggregate_WhenBusinessMethodAdded_ShouldHaveTest()
        => AggregateCoverage.Verify<Implementation.Aggregate>(
            Assembly.GetExecutingAssembly(), IsTestMethod);

    [Fact]
    public void Aggregate_WhenInvariantAdded_ShouldHaveFailureTest()
        => AggregateCoverage.VerifyInvariants(
            typeof(Implementation.Aggregate).Assembly,
            Assembly.GetExecutingAssembly(),
            IsTestMethod);
}