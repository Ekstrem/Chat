using AccessControl.Api.Security;
using AccessControl.Application;
using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.DomainServices;
using AccessControl.InternalContracts;
using AccessControl.Storage;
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
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
builder.Host.ConfigureContainer<ContainerBuilder>(container =>
    container.RegisterModule<RegisterAccessDependencies>());

var commandDb = builder.Configuration.GetConnectionString("CommandDb")
                ?? throw new InvalidOperationException("ConnectionStrings:CommandDb не задан");
var readDb = builder.Configuration.GetConnectionString("ReadDb")
             ?? throw new InvalidOperationException("ConnectionStrings:ReadDb не задан");
var eventStoreSchema = builder.Configuration["EventStore:SchemaName"] ?? "Commands";
var readStoreSchema = builder.Configuration["ReadStore:SchemaName"] ?? "ReadModel";

builder.Services.AddSingleton(AccessValueObjectRegistry.Build());
builder.Services.AddSingleton(AccessValueObjectRegistry.CreateSerializer());
builder.Services.AddSingleton<AccessValueObjectSerializer>();

var commandDataSource = new Npgsql.NpgsqlDataSourceBuilder(commandDb).EnableDynamicJson().Build();
var readDataSource = new Npgsql.NpgsqlDataSourceBuilder(readDb).EnableDynamicJson().Build();

builder.Services.AddScoped<IEventStreamRehydrator<IAccessControl, IAgentAccessAnemicModel>, AccessEventStreamRehydrator>();
builder.Services.AddEventStorePostgres<IAccessControl, IAgentAccessAnemicModel>(commandDb, options =>
{
    options.Strategy = EventStoreStrategy.FullEventSourcing;
    options.SchemaName = eventStoreSchema;
});
builder.Services.AddEventBusInMemory();
builder.Services.AddReadStorePostgres<IAccessControl, AgentAccessReadModel, AccessDbContext>(
    readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IAccessControl, DelegationAuditReadModel, AccessDbContext>(
    readDb, options => options.SchemaName = readStoreSchema);

builder.Services.RemoveAll<EventStoreDbContext>();
builder.Services.RemoveAll<DbContextOptions<EventStoreDbContext>>();
builder.Services.AddDbContext<EventStoreDbContext>(options =>
    options.UseNpgsql(commandDataSource, npgsql => npgsql
        .MigrationsAssembly("AccessControl.Storage")
        .EnableRetryOnFailure()));

builder.Services.RemoveAll<AccessDbContext>();
builder.Services.RemoveAll<DbContextOptions<AccessDbContext>>();
builder.Services.AddDbContext<AccessDbContext>(options =>
    options.UseNpgsql(readDataSource, npgsql => npgsql
        .MigrationsAssembly("AccessControl.Storage")
        .EnableRetryOnFailure()));

builder.Services.AddSingleton<AccessEventStoreHandler>();
builder.Services.AddSingleton<AccessEventHandler>();
builder.Services.AddScoped<AccessProjectionWriter>();
builder.Services.AddScoped<IEventProjector, AccessEventProjector>();
builder.Services.AddEventStoreRebuild<IAccessControl>();

builder.Services.AddMediatR(configuration =>
    configuration.RegisterServicesFromAssemblyContaining<GrantWriteAccessCommand>());

builder.Services.AddServiceMetrics("chat-access");
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();
builder.Services.AddChatAuthentication(builder.Environment, builder.Configuration);
builder.Services.AddTransient<ChatAuthenticationMiddleware>();
if (builder.Configuration.GetValue<bool>("BoardDevAcl:Enabled")
    && !builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
    throw new InvalidOperationException("BoardDevAcl допускается только в изолированном dev AccessControl");

var app = builder.Build();

if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<EventStoreDbContext>().Database.Migrate();
    scope.ServiceProvider.GetRequiredService<AccessDbContext>().Database.Migrate();
}

app.UseAuthentication();
app.UseMiddleware<ChatAuthenticationMiddleware>();
app.UseMiddleware<BoardDevServiceScopeMiddleware>();

var eventBus = app.Services.GetRequiredService<IEventBus>();
eventBus.Subscribe<IAccessControl>(app.Services.GetRequiredService<AccessEventStoreHandler>());
eventBus.Subscribe<IAccessControl>(app.Services.GetRequiredService<AccessEventHandler>());

app.MapControllers();
app.MapGet("/hc", () => Results.Ok("ok"));
app.MapServiceMetrics();

app.Run();

public partial class Program { }
