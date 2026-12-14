using Agents.Api.Notifications;
using Agents.Api.Grpc.V1;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Agents.Application;
using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.DomainServices;
using Agents.InternalContracts;
using Agents.Storage;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Chat.Shared.Security;
using Chat.Shared.Observability;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using DigiTFactory.Libraries.CommandRepository.Postgres.Configuration;
using DigiTFactory.Libraries.CommandRepository.Postgres.Extensions;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.EventBus.InMemory.Extensions;
using DigiTFactory.Libraries.ReadRepository.Postgres.Extensions;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);
// Изолированный h2c listener существует только в dev-пилоте; production профиль не меняется.
var grpcPilot = builder.Environment.IsDevelopment()
                && builder.Configuration.GetValue<bool>("GrpcPilot:Enabled");
if (grpcPilot &&
    (!string.Equals(builder.Configuration["AuthMode"], "required", StringComparison.OrdinalIgnoreCase)
     || string.IsNullOrWhiteSpace(builder.Configuration["Jwt:SigningKey"])))
{
    throw new InvalidOperationException("Dev gRPC pilot требует AuthMode=required и Jwt:SigningKey");
}
if (grpcPilot)
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(builder.Configuration.GetValue("GrpcPilot:RestPort", 8091),
            listener => listener.Protocols = HttpProtocols.Http1);
        options.ListenLocalhost(builder.Configuration.GetValue("GrpcPilot:Port", 18091),
            listener => listener.Protocols = HttpProtocols.Http2);
    });
}
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
builder.Host.ConfigureContainer<ContainerBuilder>(container =>
    container.RegisterModule<RegisterAgentsDependencies>());

var commandDb = builder.Configuration.GetConnectionString("CommandDb")
                ?? throw new InvalidOperationException("ConnectionStrings:CommandDb не задан");
var readDb = builder.Configuration.GetConnectionString("ReadDb")
             ?? throw new InvalidOperationException("ConnectionStrings:ReadDb не задан");
var eventStoreSchema = builder.Configuration["EventStore:SchemaName"] ?? "Commands";
var readStoreSchema = builder.Configuration["ReadStore:SchemaName"] ?? "ReadModel";

builder.Services.AddSingleton(AgentsValueObjectRegistry.Build());
var serializer = AgentsValueObjectRegistry.CreateSerializer();
builder.Services.AddSingleton(serializer);
builder.Services.AddSingleton<AgentsValueObjectSerializer>();

var commandDataSource = new Npgsql.NpgsqlDataSourceBuilder(commandDb).EnableDynamicJson().Build();
// Когда CommandDb и ReadDb совпадают (в том числе изолированные PG-тесты),
// общий data source не порождает лишние внутренние EF service providers.
var readDataSource = string.Equals(commandDb, readDb, StringComparison.Ordinal)
    ? commandDataSource
    : new Npgsql.NpgsqlDataSourceBuilder(readDb).EnableDynamicJson().Build();

builder.Services.AddScoped<IEventStreamRehydrator<IAgents, IAgentAnemicModel>, AgentEventStreamRehydrator>();
builder.Services.AddEventStorePostgres<IAgents, IAgentAnemicModel>(commandDb, options =>
{
    options.Strategy = EventStoreStrategy.FullEventSourcing;
    options.SchemaName = eventStoreSchema;
});
builder.Services.AddEventBusInMemory();
builder.Services.AddReadStorePostgres<IAgents, AgentReadModel, AgentsDbContext>(
    readDb, options => options.SchemaName = readStoreSchema);

builder.Services.RemoveAll<EventStoreDbContext>();
builder.Services.RemoveAll<DbContextOptions<EventStoreDbContext>>();
builder.Services.AddDbContext<EventStoreDbContext>(options =>
    options.UseNpgsql(commandDataSource, npgsql => npgsql
        .MigrationsAssembly("Agents.Storage")
        .EnableRetryOnFailure()));

builder.Services.RemoveAll<AgentsDbContext>();
builder.Services.RemoveAll<DbContextOptions<AgentsDbContext>>();
builder.Services.AddDbContext<AgentsDbContext>(options =>
    options.UseNpgsql(readDataSource, npgsql => npgsql
        .MigrationsAssembly("Agents.Storage")
        .EnableRetryOnFailure()));

builder.Services.AddScoped<IAgentSessionRegistry, AgentSessionRegistry>();
builder.Services.AddSingleton<AgentEventStoreHandler>();
builder.Services.AddSingleton<AgentEventHandler>();
builder.Services.AddScoped<AgentProjectionWriter>();
builder.Services.AddSingleton<RegistryEventHub>();
builder.Services.AddScoped<RegistryEventLog>();
builder.Services.AddScoped<IEventProjector, AgentEventProjector>();
builder.Services.AddEventStoreRebuild<IAgents>();

builder.Services.AddMediatR(configuration =>
    configuration.RegisterServicesFromAssemblyContaining<RegisterSessionCommand>());

builder.Services.AddServiceMetrics("chat-agents");
if (grpcPilot) builder.Services.AddGrpc();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();
builder.Services.AddChatAuthentication(builder.Environment, builder.Configuration);
builder.Services.AddTransient<ChatAuthenticationMiddleware>();

var app = builder.Build();

if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<EventStoreDbContext>().Database.Migrate();
    scope.ServiceProvider.GetRequiredService<AgentsDbContext>().Database.Migrate();
}

app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<ChatAuthenticationMiddleware>();

var eventBus = app.Services.GetRequiredService<IEventBus>();
eventBus.Subscribe<IAgents>(app.Services.GetRequiredService<AgentEventStoreHandler>());
eventBus.Subscribe<IAgents>(app.Services.GetRequiredService<AgentEventHandler>());

app.MapControllers();
if (grpcPilot)
    app.MapGrpcService<AgentsQueryGrpcService>()
        .WithMetadata(new EndpointAuthenticationHandledMetadata());
app.MapRegistryStream();
app.MapGet("/hc", () => Results.Ok("ok"));
app.MapServiceMetrics();

app.Run();

public partial class Program { }
