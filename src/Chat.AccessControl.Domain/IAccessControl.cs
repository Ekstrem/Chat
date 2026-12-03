using DigiTFactory.Libraries.SeedWorks.Definition;

namespace Chat.AccessControl.Domain;

/// <summary>Ограниченный контекст «Управление доступом».</summary>
public interface IAccessControl : IBoundedContext { }

/// <summary>Описание ограниченного контекста «Управление доступом».</summary>
public sealed class AccessControlBoundedContextDescription : IBoundedContextDescription
{
    public string ContextName => "AccessControl";

    public int MicroserviceVersion => 1;
}
