using Chat.Application.Commands;
using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>Идемпотентность command handlers, включая гонку на уникальном CorrelationToken.</summary>
public sealed class CommandHandlerIdempotencyTests
{
    [Fact]
    public async Task Send_retry_returns_original_id_without_loading_another_aggregate()
    {
        var original = ExistingMessage(Guid.NewGuid(), Guid.NewGuid());
        var repository = new RepositoryStub();
        repository.TokenReads.Enqueue(original);
        var provider = new ProviderStub();
        var handler = new SendMessageHandler(provider, repository);

        var result = await handler.Handle(SendCommand(original.CorrelationToken), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(original.Id, result.MessageId);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task AddAttachment_retry_does_not_apply_command_again()
    {
        var original = ExistingMessage(Guid.NewGuid(), Guid.NewGuid());
        var repository = new RepositoryStub();
        repository.TokenReads.Enqueue(original);
        var provider = new ProviderStub();
        var handler = new AddAttachmentHandler(provider, repository);

        var result = await handler.Handle(
            new AddAttachmentCommand(original.CorrelationToken, original.Id, Guid.NewGuid(), "@BE"),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(original.Id, result.MessageId);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task ReadMessage_retry_does_not_apply_command_again()
    {
        var original = ExistingMessage(Guid.NewGuid(), Guid.NewGuid());
        var repository = new RepositoryStub();
        repository.TokenReads.Enqueue(original);
        var provider = new ProviderStub();
        var handler = new ReadMessageHandler(provider, repository);

        var result = await handler.Handle(
            new ReadMessageCommand(original.CorrelationToken, original.Id, "@DO"),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(original.Id, result.MessageId);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Send_completion_race_reloads_original_id()
    {
        var token = Guid.NewGuid();
        var original = ExistingMessage(Guid.NewGuid(), token);
        var repository = new RepositoryStub();
        repository.TokenReads.Enqueue(null);
        repository.TokenReads.Enqueue(original);
        var provider = new ProviderStub
        {
            Completion = Task.FromException(new InvalidOperationException("duplicate correlation token"))
        };
        var handler = new SendMessageHandler(provider, repository);

        var result = await handler.Handle(SendCommand(token), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(original.Id, result.MessageId);
        Assert.Equal(2, repository.TokenReadCount);
    }

    [Fact]
    public async Task Send_completion_error_without_persisted_token_is_not_masked()
    {
        var expected = new InvalidOperationException("event store unavailable");
        var repository = new RepositoryStub();
        repository.TokenReads.Enqueue(null);
        repository.TokenReads.Enqueue(null);
        var provider = new ProviderStub { Completion = Task.FromException(expected) };
        var handler = new SendMessageHandler(provider, repository);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.Handle(SendCommand(Guid.NewGuid()), CancellationToken.None));

        Assert.Same(expected, actual);
    }

    [Fact]
    public async Task AddAttachment_unknown_id_returns_not_found_before_provider()
    {
        var repository = new RepositoryStub();
        repository.TokenReads.Enqueue(null);
        var provider = new ProviderStub();
        var handler = new AddAttachmentHandler(provider, repository);

        var result = await handler.Handle(
            new AddAttachmentCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "@BE"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.NotEmpty(result.Reasons);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task ReadMessage_unknown_id_returns_not_found_before_provider()
    {
        var repository = new RepositoryStub();
        repository.TokenReads.Enqueue(null);
        var provider = new ProviderStub();
        var handler = new ReadMessageHandler(provider, repository);

        var result = await handler.Handle(
            new ReadMessageCommand(Guid.NewGuid(), Guid.NewGuid(), "@DO"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.NotEmpty(result.Reasons);
        Assert.Equal(0, provider.Calls);
    }

    private static SendMessageCommand SendCommand(Guid token)
        => new(token, "Chat", "@BE", "@DO", "текст");

    private static IChatAnemicModel ExistingMessage(Guid id, Guid token)
    {
        var result = Aggregate.CreateInstance(DefaultAnemicModel.Create(id)).SendMessage(
            CommandToAggregate.Commit(token, "SendMessage", "@BE", 1000),
            "Chat",
            "@BE",
            "@DO",
            "исходное сообщение",
            null,
            null,
            null);
        return (IChatAnemicModel)result.BusinessOperationData.Model;
    }

    private sealed class RepositoryStub : IAnemicModelRepository<IChat, IChatAnemicModel>
    {
        private readonly List<IChatAnemicModel> _models = new();

        public Queue<IChatAnemicModel?> TokenReads { get; } = new();

        public int TokenReadCount { get; private set; }

        public Task<List<IChatAnemicModel>> GetById(Guid id, CancellationToken cancellationToken)
            => Task.FromResult(_models.Where(model => model.Id == id).ToList());

        public Task<IChatAnemicModel> GetByIdAndVersion(Guid id, long version, CancellationToken cancellationToken)
            => Task.FromResult(_models.LastOrDefault(model => model.Id == id && model.Version == version)!);

        public Task<IChatAnemicModel> GetByCorrelationToken(Guid correlationToken, CancellationToken cancellationToken)
        {
            TokenReadCount++;
            var model = TokenReads.Count > 0
                ? TokenReads.Dequeue()
                : _models.LastOrDefault(item => item.CorrelationToken == correlationToken);
            return Task.FromResult(model!);
        }
    }

    private sealed class ProviderStub : IAggregateProviderWithCompletion<IChat, IChatAggregate>
    {
        public Task Completion { get; init; } = Task.CompletedTask;

        public int Calls { get; private set; }

        public IChatAggregate GetAggregate(Guid id) => CreateAggregate(id);

        public IChatAggregate GetAggregate(Guid id, long version) => CreateAggregate(id);

        public Task<IChatAggregate> GetAggregateAsync(Guid id, CancellationToken cancellationToken)
            => Task.FromResult(CreateAggregate(id));

        public Task<IChatAggregate> GetAggregateAsync(Guid id, long version, CancellationToken cancellationToken)
            => Task.FromResult(CreateAggregate(id));

        public Task<(IChatAggregate Aggregate, Task Completion)> GetAggregateWithCompletionAsync(
            Guid id,
            CancellationToken cancellationToken)
            => Task.FromResult((CreateAggregate(id), Completion));

        public Task<(IChatAggregate Aggregate, Task Completion)> GetAggregateWithCompletionAsync(
            Guid id,
            long version,
            CancellationToken cancellationToken)
            => Task.FromResult((CreateAggregate(id), Completion));

        private IChatAggregate CreateAggregate(Guid id)
        {
            Calls++;
            return Aggregate.CreateInstance(DefaultAnemicModel.Create(id));
        }
    }
}
