using System.Reflection;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>
/// П.4 domain-tests.md: архитектура — Domain не ссылается на инфраструктурные сборки.
/// </summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void Domain_When_ReferencedAssembliesChecked_Should_NotReferenceInfrastructure()
    {
        var domainAssembly = typeof(Messages.Domain.IMessages).Assembly;
        var references = domainAssembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .ToHashSet();

        // Запрещены: инфраструктурные пакеты, фреймворки ASP.NET, БД.
        var forbidden = new[] { "Npgsql", "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore",
            "MediatR", "Autofac", "DigiTFactory.Libraries.CommandRepository",
            "DigiTFactory.Libraries.EventBus", "DigiTFactory.Libraries.ReadRepository" };

        foreach (var name in forbidden)
        {
            Assert.DoesNotContain(name, references);
        }
    }

    [Fact]
    public void Domain_When_ReferencedAssembliesChecked_Should_OnlyReferenceSeedWorks()
    {
        var domainAssembly = typeof(Messages.Domain.IMessages).Assembly;
        var dtfRefs = domainAssembly.GetReferencedAssemblies()
            .Where(a => a.Name!.StartsWith("DigiTFactory", StringComparison.Ordinal))
            .Select(a => a.Name)
            .ToList();

        Assert.Single(dtfRefs);
        Assert.Equal("DigiTFactory.Libraries.SeedWorks", dtfRefs[0]);
    }
}