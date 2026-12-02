using Chat.Application.Queries;
using Chat.Domain;
using Chat.InternalContracts;
using Chat.Storage;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>Регрессии точного timestamp-фильтра Search.</summary>
public sealed class SearchHandlerTests
{
    [Fact]
    public async Task Search_When_TimestampSpecified_ShouldReturnOnlyExactMatch()
    {
        await using var db = new ReadDbContext(new DbContextOptionsBuilder<ReadDbContext>()
            .UseInMemoryDatabase($"search-{Guid.NewGuid():N}")
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options);
        var expectedId = Guid.NewGuid();
        db.Messages.AddRange(
            Message(Guid.NewGuid(), 199, "до"),
            Message(expectedId, 200, "точное совпадение"),
            Message(Guid.NewGuid(), 201, "после"));
        await db.SaveChangesAsync();
        var handler = new SearchHandler(new PostgresReadRepository<IChat, MessageReadModel>(db));

        var result = await handler.Handle(new SearchQuery(Timestamp: 200), CancellationToken.None);

        var message = Assert.Single(result);
        Assert.Equal(expectedId, message.Id);
        Assert.Equal(200, message.Timestamp);
    }

    private static MessageReadModel Message(Guid id, long timestamp, string text)
        => new()
        {
            Id = id,
            Product = "Chat",
            Role = "@BE",
            Timestamp = timestamp,
            Text = text,
            Version = timestamp
        };
}
