using Messages.Domain;
using Messages.Domain.Abstraction;
using Messages.InternalContracts.Observability;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;

namespace Messages.Storage;

/// <summary>Durable-подписчик шины: сохраняет событие в Event Store до запуска проекций.</summary>
public sealed class MessageEventStoreHandler : IAsyncDomainEventHandler<IMessages>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IValueObjectSerializer _serializer;
    private readonly string? _devKey;

    public MessageEventStoreHandler(IServiceScopeFactory scopeFactory, IValueObjectSerializer serializer,
        Microsoft.Extensions.Configuration.IConfiguration configuration, Microsoft.Extensions.Hosting.IHostEnvironment environment)
    {
        _scopeFactory = scopeFactory;
        _serializer = serializer;
        var attestationKey = configuration["DevVerdict:SigningKey"];
        _devKey = environment.IsDevelopment() && string.Equals(configuration["DevVerdict:Enabled"], "true", StringComparison.OrdinalIgnoreCase) &&
                  configuration["AuthMode"] == "required" &&
                  configuration["Jwt:Issuer"] == "chat-msg-dev" && configuration["Jwt:Audience"] == "chat-messages-dev" &&
                  attestationKey is { Length: >= 32 } && attestationKey != configuration["Jwt:SigningKey"] &&
                  attestationKey != configuration["Jwt:VerifierSigningKey"]
            ? attestationKey : null;
    }

    public async Task HandleAsync(IDomainEvent<IMessages> domainEvent)
    {
        using var measurement = DependencyMetrics.StartConsumer(domainEvent.Command.CommandName, "messages.event-store");
        using var scope = _scopeFactory.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<IEventStoreRepository<IMessages, IMessagesAnemicModel>>();
        var entry = DomainEventEntryFactory.Create(domainEvent, _serializer);
        DevVerdictAttestation.Sign(domainEvent, entry, _serializer, _devKey ?? string.Empty);
        await eventStore.SaveEventAsync(entry, CancellationToken.None).ConfigureAwait(false);
        // После durable domain commit переводим факт в integration log; crash между ними
        // восстанавливается SynchronizeFromEventStoreAsync при следующем SSE/replay.
        var integrationLog = scope.ServiceProvider.GetRequiredService<IntegrationEventLog>();
        await integrationLog.AppendDomainEventAsync(domainEvent, CancellationToken.None).ConfigureAwait(false);
        measurement.Success();
    }
}
