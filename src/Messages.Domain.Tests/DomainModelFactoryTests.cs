using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Events;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>
/// П.4 domain-tests.md: фабрика доменной модели.
/// Aggregate.CreateInstance(AnemicModel) должен создавать агрегат с корректными полями.
/// </summary>
public sealed class DomainModelFactoryTests
{
    [Fact]
    public void Aggregate_When_CreatedFromAnemicModel_Should_ExposeAllIdentityFields()
    {
        var id = Guid.NewGuid();
        var model = new AnemicModel
        {
            Id = id,
            Version = 1234567890,
            CommandName = "SendMessage",
            SubjectName = "@BE",
            CorrelationToken = Guid.NewGuid(),
            Root = MessageRoot.CreateInstance("Chat", "@BE", 1234567890),
        };

        var aggregate = Aggregate.CreateInstance(model);

        Assert.Equal(id, aggregate.Id);
        Assert.Equal(1234567890, aggregate.Version);
        Assert.Equal("SendMessage", aggregate.CommandName);
        Assert.Equal("@BE", aggregate.SubjectName);
    }

    [Fact]
    public void DefaultAnemicModel_When_Created_Should_HaveEmptyValues()
    {
        var id = Guid.NewGuid();
        var model = DefaultAnemicModel.Create(id);

        Assert.Equal(id, model.Id);
        Assert.Equal(0L, model.Version);
        Assert.Equal(string.Empty, model.Root.Product);
    }
}