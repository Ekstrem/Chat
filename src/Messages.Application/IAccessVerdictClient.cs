namespace Messages.Application;

public interface IAccessVerdictClient
{
    Task<AccessVerdict> CanReadAsync(string product, string role, string target, CancellationToken cancellationToken);
    Task<AccessVerdict> CanWriteAsync(string product, string role, string target, CancellationToken cancellationToken);
}
