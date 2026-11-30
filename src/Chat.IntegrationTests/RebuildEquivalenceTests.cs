using Chat.Domain;
using Chat.Storage;
using DigiTFactory.Libraries.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// QG-307 + QG-707: полное перестроение Read Store даёт тот же результат,
/// что инкрементальная проекция (Rebuild == incremental).
/// </summary>
public sealed class RebuildEquivalenceTests
{
    [Fact]
    public async Task Rebuild_When_SameEventsFedTwice_Should_ProduceIdenticalReadModel()
    {
        using var harness = new ProjectionHarness();

        var events = CrossProductProjectionHarness.SendMessageEvents(harness);
        foreach (var domainEvent in events)
        {
            await harness.Handler.ProjectAsync(domainEvent);
        }

        var incremental = await SnapshotAsync(harness);

        harness.ReadDb.Messages.RemoveRange(harness.ReadDb.Messages);
        harness.ReadDb.Inbox.RemoveRange(harness.ReadDb.Inbox);
        harness.ReadDb.LastRead.RemoveRange(harness.ReadDb.LastRead);
        await harness.ReadDb.SaveChangesAsync();

        foreach (var domainEvent in events)
        {
            await harness.Handler.ProjectAsync(domainEvent);
        }

        var rebuilt = await SnapshotAsync(harness);

        await ProjectionCoverage.VerifyRebuildEquivalence(
            () => System.Threading.Tasks.Task.FromResult(incremental),
            () => System.Threading.Tasks.Task.FromResult(rebuilt),
            (inc, reb) => inc.MessageCount == reb.MessageCount
                          && inc.InboxCount == reb.InboxCount
                          && inc.LastReadCount == reb.LastReadCount);
    }

    [Fact]
    public async Task Idempotency_When_SameEventProjectedTwice_Should_NotChangeReadModel()
    {
        using var harness = new ProjectionHarness();

        var events = CrossProductProjectionHarness.SendMessageEvents(harness);
        var first = events[0];

        await harness.Handler.ProjectAsync(first);
        var afterFirst = await SnapshotAsync(harness);

        await harness.Handler.ProjectAsync(first);
        var afterSecond = await SnapshotAsync(harness);

        await ProjectionCoverage.VerifyIdempotency(
            () => System.Threading.Tasks.Task.FromResult(afterFirst),
            () => System.Threading.Tasks.Task.FromResult(afterSecond),
            (a, b) => a.MessageCount == b.MessageCount
                      && a.InboxCount == b.InboxCount);
    }

    private static async Task<ReadStoreSnapshot> SnapshotAsync(ProjectionHarness harness)
        => new()
        {
            MessageCount = await harness.ReadDb.Messages.CountAsync(),
            InboxCount = await harness.ReadDb.Inbox.CountAsync(),
            LastReadCount = await harness.ReadDb.LastRead.CountAsync(),
        };

    private sealed class ReadStoreSnapshot
    {
        public int MessageCount { get; set; }
        public int InboxCount { get; set; }
        public int LastReadCount { get; set; }
    }
}

internal static class CrossProductProjectionHarness
{
    public static List<DigiTFactory.Libraries.SeedWorks.Events.IDomainEvent<IChat>> SendMessageEvents(
        ProjectionHarness harness)
    {
        var send = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "сообщение из Chat",
            null, null, null);

        var send2 = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@AR"),
            "XDiary", "@AR", "@DO",
            "сообщение из XDiary",
            null, null, null);

        return new List<DigiTFactory.Libraries.SeedWorks.Events.IDomainEvent<IChat>>
        {
            send.Event,
            send2.Event,
        };
    }
}