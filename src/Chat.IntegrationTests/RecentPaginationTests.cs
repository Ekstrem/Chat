using Chat.Application.Queries;
using Chat.Domain;
using Chat.InternalContracts;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>QG-706: recent?limit=N возвращает последние N (свежие), а не первые N (хвост истории).</summary>
public sealed class RecentPaginationTests
{
    [Fact]
    public async Task Recent_When_LimitLessThanTotal_Should_ReturnLatestN()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var baseTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 10000;
        var ids = new List<Guid>();

        for (var i = 0; i < 5; i++)
        {
            var messageId = Guid.NewGuid();
            ids.Add(messageId);
            var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
                CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", baseTime + i * 1000),
                "Chat", "@BE", "@DO", $"msg-{i}", null, null, null);
            await harness.Handler.ProjectAsync(result.Event);
        }

        var handler = new RecentHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var view = await handler.Handle(new RecentQuery(0, Limit: 3), CancellationToken.None);

        Assert.Equal(3, view.Messages.Count);
        // Должны быть последние 3 (msg-2, msg-3, msg-4), а не первые 3 (msg-0, msg-1, msg-2).
        Assert.Equal("msg-2", view.Messages[0].Text);
        Assert.Equal("msg-3", view.Messages[1].Text);
        Assert.Equal("msg-4", view.Messages[2].Text);
        Assert.Equal(ids[2], view.Messages[0].MessageId);
        Assert.Equal(ids[4], view.Messages[2].MessageId);
        // Хронологический порядок внутри выборки сохранён.
        Assert.True(view.Messages[0].Timestamp < view.Messages[1].Timestamp);
        Assert.True(view.Messages[1].Timestamp < view.Messages[2].Timestamp);
    }
}
