using System.Text.Json.Serialization;

namespace Chat.InternalContracts.Agents;

/// <summary>Ответ Agents.Resolve и элемент Agents.ListByProduct.</summary>
public sealed class AgentView
{
    public string Product { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    /// <summary>Есть ли у существующего агента активная сессия.</summary>
    public bool Registered { get; set; }

    /// <summary>Активная сессия; в общем списке не заполняется.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SessionId { get; set; }

    /// <summary>Метка активной регистрации, Unix ms.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? RegisteredAt { get; set; }
}

/// <summary>Ответ Agents.CurrentSession для адаптера пробуждения.</summary>
public sealed class SessionView
{
    public string Product { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public string SessionId { get; set; } = string.Empty;

    /// <summary>Метка регистрации, Unix ms.</summary>
    public long RegisteredAt { get; set; }
}
