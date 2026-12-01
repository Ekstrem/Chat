using Chat.Domain;
using Chat.InternalContracts;
using Chat.Storage;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>QG-305/707: частичный сбой атомарно откатывается, повтор восстанавливает все MV.</summary>
public sealed class ProjectionFailureRecoveryTests
{
    [Fact]
    public async Task Projection_When_InboxWriteFailsOnce_Should_RollBackAndRepairOnRetry()
    {
        var gate = new FailureGate { FailNext = true };
        await using var harness = await PostgresHarness.CreateAsync(services =>
        {
            services.AddSingleton(gate);
            services.AddScoped<IReadModelStore<IChat, InboxRowReadModel>>(provider =>
                new FailOnceInboxStore(
                    new PostgresReadModelStore<IChat, InboxRowReadModel>(
                        provider.GetRequiredService<ReadDbContext>()),
                    provider.GetRequiredService<FailureGate>()));
        });
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "восстановление после сбоя", null, null, null);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Handler.ProjectAsync(result.Event));
        Assert.Equal(0, await harness.ReadDb.Messages.CountAsync(row => row.Id == messageId));
        Assert.Equal(0, await harness.ReadDb.Inbox.CountAsync(row => row.MessageId == messageId));

        await harness.Handler.ProjectAsync(result.Event);

        Assert.Equal(1, await harness.ReadDb.Messages.CountAsync(row => row.Id == messageId));
        Assert.Equal(1, await harness.ReadDb.Inbox.CountAsync(row => row.MessageId == messageId));
    }

    private sealed class FailureGate
    {
        public bool FailNext { get; set; }
    }

    private sealed class FailOnceInboxStore : IReadModelStore<IChat, InboxRowReadModel>
    {
        private readonly IReadModelStore<IChat, InboxRowReadModel> _inner;
        private readonly FailureGate _gate;

        public FailOnceInboxStore(
            IReadModelStore<IChat, InboxRowReadModel> inner,
            FailureGate gate)
        {
            _inner = inner;
            _gate = gate;
        }

        public Task UpsertAsync(InboxRowReadModel model, CancellationToken cancellationToken = default)
        {
            if (_gate.FailNext)
            {
                _gate.FailNext = false;
                throw new InvalidOperationException("Fault injection: inbox write failed.");
            }

            return _inner.UpsertAsync(model, cancellationToken);
        }

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
            => _inner.DeleteAsync(id, cancellationToken);
    }
}
