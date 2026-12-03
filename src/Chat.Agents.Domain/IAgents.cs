using DigiTFactory.Libraries.SeedWorks.Definition;

namespace Chat.Agents.Domain;

/// <summary>Ограниченный контекст «Агенты».</summary>
public interface IAgents : IBoundedContext { }

/// <summary>Описание ограниченного контекста «Агенты».</summary>
public sealed class AgentsBoundedContextDescription : IBoundedContextDescription
{
    /// <summary>Наименование контекста.</summary>
    public string ContextName => "Agents";

    /// <summary>Версия микросервиса.</summary>
    public int MicroserviceVersion => 1;
}
