using Chat.Application.Commands;
using Chat.Application.Queries;
using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.InternalContracts;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>eventstorming/06-scenarios.md S4: сводка не теряет сообщения и не уходит назад.</summary>
public sealed class ScenarioS4Tests
{
    [Fact]
    public async Task S4_RecentWithInsertionsAndClockRollback_Should_NotLoseMessages()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var first = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 2000),
            "Chat", "@BE", "@LM", "first", null, null, null);
        var second = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 3000),
            "Chat", "@BE", "@LM", "second", null, null, null);
        await harness.Handler.ProjectAsync(first.Event);
        await harness.Handler.ProjectAsync(second.Event);
        var recent = new RecentHandler(new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));

        var initial = await recent.Handle(new RecentQuery(1500, 100), CancellationToken.None);
        Assert.Equal(2, initial.Messages.Count);
        var afterCursor = await recent.Handle(new RecentQuery(2500, 100), CancellationToken.None);
        Assert.Equal("second", Assert.Single(afterCursor.Messages).Text);

        var third = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 4000),
            "Chat", "@BE", "@LM", "third", null, null, null);
        await harness.Handler.ProjectAsync(third.Event);
        var withInsert = await recent.Handle(new RecentQuery(2500, 100), CancellationToken.None);
        Assert.Equal(new[] { "second", "third" }, withInsert.Messages.Select(row => row.Text).ToArray());

        var (rollbackCommand, rollbackWarning) = CommandVersion.Resolve(
            3000, Guid.NewGuid(), "ReadMessage", "@LM", 1000);
        var rollback = Chat.Domain.Implementation.Aggregate.CreateInstance(
                (IChatAnemicModel)second.BusinessOperationData.Model)
            .ReadMessage(rollbackCommand, "@LM");
        Assert.NotNull(rollbackWarning);
        Assert.Equal(DomainOperationResultEnum.Success, rollback.Result);
        Assert.Equal(3001, rollback.Event.Command.Version);
        await harness.Handler.ProjectAsync(rollback.Event);

        var afterRollback = await recent.Handle(new RecentQuery(2500, 100), CancellationToken.None);
        Assert.Equal(new[] { "second", "third" }, afterRollback.Messages.Select(row => row.Text).ToArray());
        var persisted = await harness.ReadDb.Messages.AsNoTracking().SingleAsync(row => row.Id == second.Event.Id);
        Assert.Equal(3001, persisted.Version);
        Assert.Equal(3001, Assert.Single(persisted.ReadReceipts).Moment);
    }
}
