using DigiTFactory.Libraries.SeedWorks.Definition;

namespace AccessControl.Domain;

/// <summary>Описание ограниченного контекста «Управление доступом».</summary>
public sealed class AccessControlBoundedContextDescription : IBoundedContextDescription
{
    public string ContextName => "AccessControl";

    public int MicroserviceVersion => 1;
}
