using Chat.Agents.Domain;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.Extensions.DependencyInjection;

namespace Chat.Storage.Agents;

/// <summary>Проектор сохранённого события Agent для библиотечного Rebuild.</summary>
public sealed class AgentEventProjector : IEventProjector
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AgentsValueObjectSerializer _serializer;

    public AgentEventProjector(
        IServiceScopeFactory scopeFactory,
        AgentsValueObjectSerializer serializer)
    {
        _scopeFactory = scopeFactory;
        _serializer = serializer;
    }

    public async Task ProjectAsync(DomainEventEntry entry, CancellationToken cancellationToken)
    {
        if (!string.Equals(entry.BoundedContext, "Agents", StringComparison.Ordinal))
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;
        var reader = provider.GetRequiredService<IReadRepository<IAgents, AgentReadModel>>();
        var writer = provider.GetRequiredService<AgentProjectionWriter>();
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

        var row = AgentProjectionWriter.Build(entry.Id, entry.Version, values, existing);
        await writer.UpsertAsync(row, cancellationToken).ConfigureAwait(false);
    }
}
