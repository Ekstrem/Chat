using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.Domain.Implementation;
using Chat.DomainServices;
using DigiTFactory.Libraries.EventBus.InMemory;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>WithWarnings — успешная операция: событие публикуется и durable-completion завершается.</summary>
public sealed class BusAdapterWarningTests
{
    [Fact]
    public async Task BusAdapter_When_ResultHasWarnings_Should_PublishEvent()
    {
        var first = Aggregate.CreateInstance(Chat.Domain.Implementation.DefaultAnemicModel.Create(Guid.NewGuid()))
            .SendMessage(
                CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
                "Chat", "@BE", "@DO", "текст", null, null, null);
        var warning = Aggregate.CreateInstance((IChatAnemicModel)first.BusinessOperationData.Model)
            .AddAttachment(CommandToAggregate.Commit(Guid.NewGuid(), "AddAttachment", "@BE", 1000), Guid.NewGuid());
        var bus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        var subscriber = new CaptureSubscriber();
        bus.Subscribe<IChat>(subscriber);
        var adapter = new BusAdapter(bus, NullLogger<BusAdapter>.Instance);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        adapter.UseCompletion(completion);

        adapter.OnNext(warning);
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(subscriber.Event);
        Assert.Equal(warning.Event.Id, subscriber.Event!.Id);
        Assert.Equal(warning.Event.Command.Version, subscriber.Event.Command.Version);
        Assert.Equal(warning.Event.CorrelationToken, subscriber.Event.CorrelationToken);
    }

    private sealed class CaptureSubscriber : IAsyncDomainEventHandler<IChat>
    {
        public IDomainEvent<IChat>? Event { get; private set; }

        public Task HandleAsync(IDomainEvent<IChat> domainEvent)
        {
            Event = domainEvent;
            return Task.CompletedTask;
        }
    }
}
