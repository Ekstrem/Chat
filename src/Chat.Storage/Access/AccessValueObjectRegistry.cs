using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Storage.Access;

/// <summary>Стабильные дискриминаторы Value Object-ов BC Access-Control.</summary>
public static class AccessValueObjectRegistry
{
    public static IValueObjectTypeRegistry Build()
    {
        var registry = new ValueObjectTypeRegistry();
        registry.Register<AgentAccessRoot>("AgentAccessRoot");
        registry.Register<WriteAccess>("WriteAccess");
        registry.Register<ReadAccess>("ReadAccess");
        registry.Register<AccessTarget>("AccessTarget");
        registry.Register<Throttle>("Throttle");
        registry.Register<TopicDelegationList>("TopicDelegationList");
        registry.Register<TopicDelegation>("TopicDelegation");
        registry.Register<AccessManagerList>("AccessManagerList");
        registry.Register<AccessManager>("AccessManager");
        return registry;
    }

    public static IValueObjectSerializer CreateSerializer() => new AccessValueObjectSerializer();
}
