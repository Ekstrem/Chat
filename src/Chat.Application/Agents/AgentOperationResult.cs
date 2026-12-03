namespace Chat.Application.Agents;

/// <summary>Результат команды агента: подтверждение либо причины отказа.</summary>
public sealed class AgentOperationResult
{
    private AgentOperationResult(bool success, Guid agentId, IReadOnlyList<string> reasons)
    {
        Success = success;
        AgentId = agentId;
        Reasons = reasons;
    }

    public bool Success { get; }

    /// <summary>Детерминированный идентификатор агента при успехе.</summary>
    public Guid AgentId { get; }

    /// <summary>Причины отказа или предупреждения успешной операции.</summary>
    public IReadOnlyList<string> Reasons { get; }

    public static AgentOperationResult Ok(Guid agentId, IEnumerable<string>? warnings = null)
        => new(true, agentId, warnings?.Where(reason => !string.IsNullOrWhiteSpace(reason)).ToList()
                               ?? (IReadOnlyList<string>)Array.Empty<string>());

    public static AgentOperationResult Fail(IEnumerable<string> reasons)
        => new(false, Guid.Empty, reasons.Where(reason => !string.IsNullOrWhiteSpace(reason)).ToList());

    public static AgentOperationResult Fail(string reason) => Fail(new[] { reason });
}
