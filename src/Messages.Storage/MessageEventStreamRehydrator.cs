using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Serialization;

namespace Messages.Storage;

/// <summary>Доменный replay-порт Full Event Sourcing для агрегата Message.</summary>
public sealed class MessageEventStreamRehydrator : IEventStreamRehydrator<IChat, IChatAnemicModel>
{
    private readonly IValueObjectSerializer _serializer;

    public MessageEventStreamRehydrator(IValueObjectSerializer serializer) => _serializer = serializer;

    public IReadOnlyList<IChatAnemicModel> Rehydrate(IReadOnlyList<DomainEventEntry> events)
        => events.Count == 0
            ? Array.Empty<IChatAnemicModel>()
            : new[] { MessageEventSerializer.Rehydrate(events, _serializer) };
}