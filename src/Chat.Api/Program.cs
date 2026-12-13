using Autofac;
using Autofac.Extensions.DependencyInjection;
using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.Api.Observability;
using Chat.Api.Notifications;
using Chat.Api.Security;
using Chat.Application.Commands;
using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.DomainServices;
using Chat.DomainServices.Agents;
using Chat.DomainServices.Access;
using Chat.InternalContracts;
using Chat.Storage;
using Chat.Storage.Agents;
using Chat.Storage.Access;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using DigiTFactory.Libraries.CommandRepository.Postgres.Configuration;
using DigiTFactory.Libraries.CommandRepository.Postgres.Extensions;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.EventBus.InMemory.Extensions;
using DigiTFactory.Libraries.ReadRepository.Postgres.Extensions;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using AgentReadModel = Chat.InternalContracts.Agents.AgentReadModel;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
builder.Host.ConfigureContainer<ContainerBuilder>(container =>
{
    container.RegisterModule<RegisterDependencies>();
    container.RegisterModule<RegisterAgentsDependencies>();
    container.RegisterModule<RegisterAccessDependencies>();
});

var deploymentProfile = builder.Configuration["DeploymentProfile"];
if (deploymentProfile is "Cqrs" or "Ceqrs")
{
    throw new NotSupportedException(
        $"Профиль {deploymentProfile} — scaffold: распределённые Command/Event/Query deployments " +
        "и Mongo/Kafka/Scylla в Chat не реализованы. Поддерживаются Single и BudgetCqrs.");
}

var commandDb = builder.Configuration.GetConnectionString("CommandDb")
                ?? throw new InvalidOperationException("ConnectionStrings:CommandDb не задан");
var readDb = builder.Configuration.GetConnectionString("ReadDb")
             ?? throw new InvalidOperationException("ConnectionStrings:ReadDb не задан");

var eventStoreSchema = builder.Configuration["EventStore:SchemaName"] ?? "Commands";
var readStoreSchema = builder.Configuration["ReadStore:SchemaName"] ?? "ReadModel";

// Типизированная сериализация VO (QG-311): единый порт для Event Store, replay и тестов.
var voRegistry = ChatValueObjectRegistry.Build();
builder.Services.AddSingleton(voRegistry);
builder.Services.AddSingleton(ChatValueObjectRegistry.CreateSerializer());
builder.Services.AddSingleton<AgentsValueObjectSerializer>();
builder.Services.AddSingleton<AccessValueObjectSerializer>();

// Npgsql: EnableDynamicJson — обработка CLR-типов (List<T>, Dictionary<K,V>) как jsonb
// без ручного HasConversion. Нужно для обоих контекстов: EventStore (чтение событий)
// и ReadStore (запись/чтение проекций).
var commandDataSource = new Npgsql.NpgsqlDataSourceBuilder(commandDb)
    .EnableDynamicJson()
    .Build();
var readDataSource = new Npgsql.NpgsqlDataSourceBuilder(readDb)
    .EnableDynamicJson()
    .Build();

// Библиотечные extension-методы регистрируют репозитории и контексты.
builder.Services.AddScoped<IEventStreamRehydrator<IChat, IChatAnemicModel>, MessageEventStreamRehydrator>();
builder.Services.AddScoped<IEventStreamRehydrator<IAgents, IAgentAnemicModel>, AgentEventStreamRehydrator>();
builder.Services.AddScoped<IEventStreamRehydrator<IAccessControl, IAgentAccessAnemicModel>, AccessEventStreamRehydrator>();
builder.Services.AddEventStorePostgres<IChat, IChatAnemicModel>(commandDb, options =>
{
    options.Strategy = EventStoreStrategy.FullEventSourcing;
    options.SchemaName = eventStoreSchema;
});

builder.Services.AddEventBusInMemory();

builder.Services.AddEventStorePostgres<IAccessControl, IAgentAccessAnemicModel>(commandDb, options =>
{
    options.Strategy = EventStoreStrategy.FullEventSourcing;
    options.SchemaName = eventStoreSchema;
});

builder.Services.AddEventStorePostgres<IAgents, IAgentAnemicModel>(commandDb, options =>
{
    options.Strategy = EventStoreStrategy.FullEventSourcing;
    options.SchemaName = eventStoreSchema;
});

builder.Services.AddReadStorePostgres<IChat, MessageReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IChat, InboxRowReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IChat, LastReadReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IAgents, AgentReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IAccessControl, AgentAccessReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IAccessControl, DelegationAuditReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);

// Add*StorePostgres создают контексты из строки подключения. Переопределяем ПОСЛЕ них,
// чтобы и Event Store, и Read Store использовали data source с EnableDynamicJson.
builder.Services.RemoveAll<EventStoreDbContext>();
builder.Services.RemoveAll<DbContextOptions<EventStoreDbContext>>();
builder.Services.AddDbContext<EventStoreDbContext>(options =>
    options.UseNpgsql(commandDataSource, npgsql => npgsql
        .MigrationsAssembly("Chat.Storage")
        .EnableRetryOnFailure())
    .ConfigureWarnings(warnings => warnings.Ignore(
        Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning)));

builder.Services.RemoveAll<ReadDbContext>();
builder.Services.RemoveAll<DbContextOptions<ReadDbContext>>();
builder.Services.AddDbContext<ReadDbContext>(options =>
    options.UseNpgsql(readDataSource, npgsql => npgsql
        .MigrationsAssembly("Chat.Storage")
        .EnableRetryOnFailure())
    .ConfigureWarnings(warnings => warnings.Ignore(
        Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning)));
builder.Services.AddScoped<IAgentSessionRegistry, AgentSessionRegistry>();

// Durable-запись и проекции — независимые подписчики шины.
builder.Services.AddSingleton<MessageEventStoreHandler>();
builder.Services.AddSingleton<AgentEventStoreHandler>();
builder.Services.AddSingleton<AgentEventHandler>();
builder.Services.AddScoped<AgentProjectionWriter>();
builder.Services.AddSingleton<AccessEventStoreHandler>();
builder.Services.AddSingleton<AccessEventHandler>();
builder.Services.AddScoped<AccessProjectionWriter>();
builder.Services.AddSingleton<IntegrationEventHub>();
builder.Services.AddScoped<IntegrationEventLog>();
builder.Services.AddHostedService<IntegrationEventSyncService>();
builder.Services.AddSingleton<MessageEventHandler>();
builder.Services.AddScoped<MessageProjectionWriter>();

// Rebuild (QG-307): полное перестроение Read Store из Event Store.
builder.Services.AddScoped<IEventProjector, MessageEventProjector>();
builder.Services.AddEventStoreRebuild<IChat>();

builder.Services.AddMediatR(configuration =>
    configuration.RegisterServicesFromAssemblyContaining<SendMessageCommand>());

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();
builder.Services.AddChatMetrics(typeof(Program).Assembly);
builder.Services.AddChatAuthentication(builder.Environment, builder.Configuration);
builder.Services.AddTransient<ChatAuthenticationMiddleware>();

var app = builder.Build();

// Схема Command DB и Read Store создаётся миграциями сборки Chat.Storage.
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<EventStoreDbContext>().Database.Migrate();
    scope.ServiceProvider.GetRequiredService<ReadDbContext>().Database.Migrate();
}

app.UseAuthentication();
app.UseMiddleware<ChatAuthenticationMiddleware>();

var eventBus = app.Services.GetRequiredService<IEventBus>();
eventBus.Subscribe<IChat>(app.Services.GetRequiredService<MessageEventStoreHandler>());
eventBus.Subscribe<IChat>(app.Services.GetRequiredService<MessageEventHandler>());
eventBus.Subscribe<IAgents>(app.Services.GetRequiredService<AgentEventStoreHandler>());
eventBus.Subscribe<IAgents>(app.Services.GetRequiredService<AgentEventHandler>());
eventBus.Subscribe<IAccessControl>(app.Services.GetRequiredService<AccessEventStoreHandler>());
eventBus.Subscribe<IAccessControl>(app.Services.GetRequiredService<AccessEventHandler>());

// 5xx → X-Correlation-Id (trace_rule, 03-command-api шапка).
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception exception)
    {
        var commandToken = context.Items["ChatCorrelationToken"] is Guid token && token != Guid.Empty
            ? token.ToString()
            : null;
        var correlationId = commandToken
                            ?? context.Request.Headers["X-Correlation-Id"].FirstOrDefault()
                            ?? Guid.NewGuid().ToString("N");
        app.Logger.LogError(
            exception,
            "Необработанная ошибка запроса {Method} {Path}; CorrelationToken={CorrelationToken}",
            context.Request.Method,
            context.Request.Path,
            correlationId);

        if (!context.Response.HasStarted)
        {
            context.Response.Clear();
            context.Response.StatusCode = 500;
            context.Response.Headers["X-Correlation-Id"] = correlationId;
        }
        // Не re-throw: Kestrel иначе перезаписывает response вместе с trace-заголовком.
    }
});
app.UseSwaggerUI(configuration => configuration.SwaggerEndpoint("/swagger/v1/swagger.json", "Chat API v1"));
app.MapControllers();
app.MapHealthChecks("/hc");
app.MapChatMetrics();
app.MapNotificationStream();
app.Run();

/// <summary>Точка входа, доступная тестам уровня 3.</summary>
public partial class Program { }