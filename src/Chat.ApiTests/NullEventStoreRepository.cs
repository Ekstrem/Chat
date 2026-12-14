using System.Collections.Concurrent;
using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.DomainServices;
using Chat.InternalContracts;
using Chat.Storage;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Chat.ApiTests;

/// <summary>Event Store-заглушка тестов: события не сохраняются (Postgres в тестах нет).</summary>
internal sealed class NullEventStoreRepository : IEventStoreRepository<IChat, IChatAnemicModel>
{
    private readonly ChatApiFactory _factory;

    public NullEventStoreRepository(ChatApiFactory factory) => _factory = factory;
    public Task<List<IChatAnemicModel>> GetById(Guid id, CancellationToken cancellationToken)
        => Task.FromResult(new List<IChatAnemicModel>());

    public Task<IChatAnemicModel> GetByIdAndVersion(Guid id, long version, CancellationToken cancellationToken)
        => Task.FromResult<IChatAnemicModel>(null!);

    public Task<IChatAnemicModel> GetByCorrelationToken(Guid correlationToken, CancellationToken cancellationToken)
        => Task.FromResult<IChatAnemicModel>(null!);

    public Task SaveEventAsync(DomainEventEntry entry, CancellationToken cancellationToken = default)
        => _factory.FailEventStore
            ? Task.FromException(new InvalidOperationException("Fault injection: Event Store unavailable."))
            : Task.CompletedTask;

    public Task SaveSnapshotAsync(Guid id, long version, string aggregateJson, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<int> GetEventCountAsync(Guid id, CancellationToken cancellationToken = default)
        => Task.FromResult(0);
}
