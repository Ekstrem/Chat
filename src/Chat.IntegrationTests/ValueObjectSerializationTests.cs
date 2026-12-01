using System.Reflection;
using Chat.Domain.Abstraction;
using Chat.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// П.4 domain-tests.md: сериализация VO round-trip через IValueObjectSerializer.
/// Каждый VO должен пережить Serialize → Deserialize без потери данных.
/// </summary>
public sealed class ValueObjectSerializationTests
{
    private static readonly IValueObjectSerializer Serializer =
        Chat.DomainServices.ChatValueObjectRegistry.CreateSerializer();

    [Fact]
    public void VO_MessageRoot_When_RoundTrip_Should_PreserveAllFields()
    {
        var original = MessageRoot.CreateInstance("Chat", "@BE", 1703000000000);
        var dict = new Dictionary<string, DigiTFactory.Libraries.SeedWorks.TacticalPatterns.IValueObject>
        {
            ["Root"] = original
        };
        var restored = Serializer.Deserialize(Serializer.Serialize(dict));
        var root = Assert.IsType<MessageRoot>(restored["Root"]);
        Assert.Equal("Chat", root.Product);
        Assert.Equal("@BE", root.Role);
        Assert.Equal(1703000000000, root.Timestamp);
    }

    [Fact]
    public void VO_MessageText_When_RoundTrip_Should_PreserveValue()
    {
        var dict = new Dictionary<string, DigiTFactory.Libraries.SeedWorks.TacticalPatterns.IValueObject>
        {
            ["Text"] = MessageText.CreateInstance("привет")
        };
        var restored = Serializer.Deserialize(Serializer.Serialize(dict));
        Assert.Equal("привет", ((IMessageText)restored["Text"]).Value);
    }
}