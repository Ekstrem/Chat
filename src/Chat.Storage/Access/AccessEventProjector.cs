using Chat.AccessControl.Domain;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.Extensions.DependencyInjection;

namespace Chat.Storage.Access;

/// <summary>Проектор сохранённого события AgentAccess для библиотечного Rebuild.</summary>
public sealed class AccessEventProjector : IEventProjector
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AccessValueObjectSerializer _serializer;

    public AccessEventProjector(
        IServiceScopeFactory scopeFactory,
        AccessValueObjectSerializer serializer)
    {
        _scopeFactory = scopeFactory;
        _serializer = serializer;
    }

    public async Task ProjectAsync(DomainEventEntry entry, CancellationToken cancellationToken)
    {
        if (!string.Equals(entry.BoundedContext, "AccessControl", StringComparison.Ordinal))
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;
        var reader = provider.GetRequiredService<IReadRepository<IAccessControl, AgentAccessReadModel>>();
        var writer = provider.GetRequiredService<AccessProjectionWriter>();
        var existing = await reader.GetByIdAsync(entry.Id, cancellationToken).ConfigureAwait(false);
        if (existing is not null && existing.Version >= entry.Version)
        {
            return;
        }

        var values = string.IsNullOrWhiteSpace(entry.ChangedValueObjectsJson)
            ? new Dictionary<string, IValueObject>()
            : _serializer.Deserialize(entry.ChangedValueObjectsJson);
        if (existing is null && values.Count == 0)
        {
            return;
        }

        var row = AccessProjectionWriter.Build(entry.Id, entry.Version, values, existing);
        var audit = AccessProjectionWriter.BuildAudit(
            entry.CommandName,
            entry.SubjectName,
            entry.Version,
            row,
            existing);
        await writer.UpsertAsync(row, audit, cancellationToken).ConfigureAwait(false);
    }
}
