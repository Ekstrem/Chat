using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.InternalContracts;
using Chat.Storage;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Chat.IntegrationTests;

/// <summary>
/// Тестовый стенд на реальном PostgreSQL: ловит класс Npgsql/jsonb-дефектов,
/// невидимых в EF InMemory (кейс D-01 — 6be694a/2f1a99f).
/// </summary>
public sealed class PostgresHarness : IDisposable
{
    private static readonly string ConnectionString =
        "Host=localhost;Database=chat_test_jsonb;Username=postgres;Password=postgres";

    private static readonly Npgsql.NpgsqlDataSource DataSource =
        new Npgsql.NpgsqlDataSourceBuilder(ConnectionString)
            .EnableDynamicJson()
            .Build();

    private readonly ServiceProvider _provider;

    public PostgresHarness()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Warning);
        });

        // Реальный Npgsql, не InMemory.
        services.AddDbContext<ReadDbContext>(options =>
            options.UseNpgsql(DataSource));

        services.AddScoped<IReadModelStore<IChat, MessageReadModel>>(provider =>
            new PostgresReadModelStore<IChat, MessageReadModel>(provider.GetRequiredService<ReadDbContext>()));
        services.AddScoped<IReadRepository<IChat, MessageReadModel>>(provider =>
            new PostgresReadRepository<IChat, MessageReadModel>(provider.GetRequiredService<ReadDbContext>()));
        services.AddScoped<IReadModelStore<IChat, InboxRowReadModel>>(provider =>
            new PostgresReadModelStore<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
        services.AddScoped<IReadRepository<IChat, InboxRowReadModel>>(provider =>
            new PostgresReadRepository<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
        services.AddScoped<IReadModelStore<IChat, LastReadReadModel>>(provider =>
            new PostgresReadModelStore<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));
        services.AddScoped<IReadRepository<IChat, LastReadReadModel>>(provider =>
            new PostgresReadRepository<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));

        services.AddSingleton<MessageEventHandler>();

        _provider = services.BuildServiceProvider();

        EnsureSchema();
    }

    private void EnsureSchema()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
        db.Database.EnsureCreated();
    }

    public MessageEventHandler Handler => _provider.GetRequiredService<MessageEventHandler>();

    public ReadDbContext ReadDb => _provider.GetRequiredService<ReadDbContext>();

    public IServiceProvider Services => _provider;

    public static IChatAggregate EmptyAggregate(Guid id)
        => Chat.Domain.Implementation.Aggregate.CreateInstance(
            Chat.Domain.Implementation.DefaultAnemicModel.Create(id));

    public static IChatAggregate AggregateOf(IChatAnemicModel model)
        => Chat.Domain.Implementation.Aggregate.CreateInstance(model);

    public void Dispose()
    {
        // Очищаем данные между тестами.
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
        db.Messages.RemoveRange(db.Messages);
        db.Inbox.RemoveRange(db.Inbox);
        db.LastRead.RemoveRange(db.LastRead);
        db.SaveChanges();
        _provider.Dispose();
    }
}