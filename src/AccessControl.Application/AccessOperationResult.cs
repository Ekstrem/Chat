namespace AccessControl.Application;

/// <summary>Результат команды AgentAccess: подтверждение либо причины отказа.</summary>
public sealed class AccessOperationResult
{
    private AccessOperationResult(bool success, Guid accessId, IReadOnlyList<string> reasons)
    {
        Success = success;
        AccessId = accessId;
        Reasons = reasons;
    }

    public bool Success { get; }

    /// <summary>Детерминированный идентификатор AgentAccess при успехе.</summary>
    public Guid AccessId { get; }

    public IReadOnlyList<string> Reasons { get; }

    public static AccessOperationResult Ok(Guid accessId, IEnumerable<string>? warnings = null)
        => new(true, accessId, warnings?.Where(reason => !string.IsNullOrWhiteSpace(reason)).ToList()
                                ?? (IReadOnlyList<string>)Array.Empty<string>());

    public static AccessOperationResult Fail(IEnumerable<string> reasons)
        => new(false, Guid.Empty, reasons.Where(reason => !string.IsNullOrWhiteSpace(reason)).ToList());

    public static AccessOperationResult Fail(string reason) => Fail(new[] { reason });
}
