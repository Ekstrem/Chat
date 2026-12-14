using Chat.Agents.Domain.Abstraction;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Chat.Storage.Agents;

/// <summary>Строка занятой активной sessionId. Не MV: это command-side reservation.</summary>
public sealed class AgentSessionReservationRow
{
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public long RegisteredAt { get; set; }
}
