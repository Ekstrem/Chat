using System.Text.Json;
using System.Text.Json.Serialization;
using Agents.Domain.Abstraction;
using Agents.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Agents.Storage;

/// <summary>Стабильные дискриминаторы Value Object-ов BC Agents.</summary>
public static class AgentsValueObjectRegistry
{
    public static IValueObjectTypeRegistry Build()
    {
        var registry = new ValueObjectTypeRegistry();
        registry.Register<AgentRoot>("AgentRoot");
        registry.Register<SessionBinding>("SessionBinding");
        registry.Register<AgentState>("AgentState");
        return registry;
    }

    public static IValueObjectSerializer CreateSerializer() => new AgentsValueObjectSerializer();
}
