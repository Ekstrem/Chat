namespace Messages.Application;

/// <summary>Вердикт AccessControl по HTTP; deny-by-default при ошибке.</summary>
public sealed record AccessVerdict(bool Allowed, string Reason = "", string? EscalationRole = null);

public interface IAccessVerdictClient
{
    Task<AccessVerdict> CanReadAsync(string product, string role, string target, CancellationToken cancellationToken);
    Task<AccessVerdict> CanWriteAsync(string product, string role, string target, CancellationToken cancellationToken);
}
