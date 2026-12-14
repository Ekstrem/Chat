namespace Messages.Application;

/// <summary>Вердикт AccessControl по HTTP; deny-by-default при ошибке.</summary>
public sealed record AccessVerdict(bool Allowed, string Reason = "", string? EscalationRole = null);
