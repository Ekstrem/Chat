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
using Npgsql;

namespace Chat.IntegrationTests;

/// <summary>Read Store на чистой временной PostgreSQL БД с реальными миграциями.</summary>
public sealed class PostgresHarness : IAsyncDisposable
{
    private readonly PostgresTestDatabase _database;
    private readonly NpgsqlDataSource _dataSource;
    private readonly ServiceProvider _provider;

    private PostgresHarness(
        PostgresTestDatabase database,
        NpgsqlDataSource dataSource,
        ServiceProvider provider)
    {
        _database = database;
        _dataSource = dataSource;
        _provider = provider;
    }

    public static async Task<PostgresHarness> CreateAsync(
        Action<IServiceCollection>? configureServices = null)
    {
        var database = await PostgresTestDatabase.CreateAsync();
        var dataSource = new NpgsqlDataSourceBuilder(database.ConnectionString)
            .EnableDynamicJson()
            .Build();

        try
        {
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
            services.AddDbContext<ReadDbContext>(options => options
                .UseNpgsql(dataSource, npgsql => npgsql.EnableRetryOnFailure())
                .ConfigureWarnings(warnings => warnings.Ignore(
                    Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning)));

            services.AddScoped<IReadModelStore<IChat, MessageReadModel>>(provider =>
                new PostgresReadModelStore<IChat, MessageReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadRepository<IChat, MessageReadModel>>(provider =>
                new PostgresReadRepository<IChat, MessageReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadModelStore<IChat, InboxRowReadModel>>(provider =>
                new PostgresReadModelStore<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadRepository<IChat, InboxRowReadModel>>(provider =>
                new PostgresReadRepository<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IQueryableReadRepository<IChat, InboxRowReadModel>>(provider =>
                new PostgresReadRepository<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadModelStore<IChat, LastReadReadModel>>(provider =>
                new PostgresReadModelStore<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadRepository<IChat, LastReadReadModel>>(provider =>
                new PostgresReadRepository<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IQueryableReadRepository<IChat, LastReadReadModel>>(provider =>
                new PostgresReadRepository<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));

            services.AddSingleton<MessageEventHandler>();
            services.AddScoped<MessageProjectionWriter>();
            configureServices?.Invoke(services);

            var provider = services.BuildServiceProvider();
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
                await db.Database.MigrateAsync();
            }

            return new PostgresHarness(database, dataSource, provider);
        }
        catch
        {
            await dataSource.DisposeAsync();
            await database.DisposeAsync();
            throw;
        }
    }

    public MessageEventHandler Handler => _provider.GetRequiredService<MessageEventHandler>();

    public ReadDbContext ReadDb => _provider.GetRequiredService<ReadDbContext>();

    public static IChatAggregate EmptyAggregate(Guid id)
        => Chat.Domain.Implementation.Aggregate.CreateInstance(
            Chat.Domain.Implementation.DefaultAnemicModel.Create(id));

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _dataSource.DisposeAsync();
        await _database.DisposeAsync();
    }
}
