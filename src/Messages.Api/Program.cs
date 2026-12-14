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
using Messages.Api.Access;
using Messages.Api.Notifications;
using Messages.Application;
using Messages.Application.Commands;
using Messages.Domain;
using Messages.Domain.Abstraction;
using Messages.DomainServices;
using Messages.InternalContracts;
using Messages.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
builder.Host.ConfigureContainer<ContainerBuilder>(container =>
    container.RegisterModule<RegisterDependencies>());

var commandDb = builder.Configuration.GetConnectionString("CommandDb")
                ?? throw new InvalidOperationException("ConnectionStrings:CommandDb не задан");
var readDb = builder.Configuration.GetConnectionString("ReadDb")
             ?? throw new InvalidOperationException("ConnectionStrings:ReadDb не задан");
var eventStoreSchema = builder.Configuration["EventStore:SchemaName"] ?? "Commands";
var readStoreSchema = builder.Configuration["ReadStore:SchemaName"] ?? "ReadModel";

var voRegistry = ChatValueObjectRegistry.Build();
builder.Services.AddSingleton(voRegistry);
builder.Services.AddSingleton(ChatValueObjectRegistry.CreateSerializer());

var commandDataSource = new Npgsql.NpgsqlDataSourceBuilder(commandDb).EnableDynamicJson().Build();
var readDataSource = new Npgsql.NpgsqlDataSourceBuilder(readDb).EnableDynamicJson().Build();

builder.Services.AddScoped<IEventStreamRehydrator<IMessages, IMessagesAnemicModel>, MessageEventStreamRehydrator>();
builder.Services.AddEventStorePostgres<IMessages, IMessagesAnemicModel>(commandDb, options =>
{
    options.Strategy = EventStoreStrategy.FullEventSourcing;
    options.SchemaName = eventStoreSchema;
});
builder.Services.AddEventBusInMemory();
builder.Services.AddReadStorePostgres<IMessages, MessageReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IMessages, InboxRowReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);
builder.Services.AddReadStorePostgres<IMessages, LastReadReadModel, ReadDbContext>(readDb, options => options.SchemaName = readStoreSchema);

builder.Services.RemoveAll<EventStoreDbContext>();
builder.Services.RemoveAll<DbContextOptions<EventStoreDbContext>>();
builder.Services.AddDbContext<EventStoreDbContext>(options =>
    options.UseNpgsql(commandDataSource, npgsql => npgsql
        .MigrationsAssembly("Messages.Storage")
        .EnableRetryOnFailure()));

builder.Services.RemoveAll<ReadDbContext>();
builder.Services.RemoveAll<DbContextOptions<ReadDbContext>>();
builder.Services.AddDbContext<ReadDbContext>(options =>
    options.UseNpgsql(readDataSource, npgsql => npgsql
        .MigrationsAssembly("Messages.Storage")
        .EnableRetryOnFailure()));

builder.Services.AddSingleton<MessageEventStoreHandler>();
builder.Services.AddSingleton<MessageEventHandler>();
builder.Services.AddScoped<MessageProjectionWriter>();
builder.Services.AddSingleton<IntegrationEventHub>();
builder.Services.AddScoped<IntegrationEventLog>();
builder.Services.AddHostedService<IntegrationEventSyncService>();
builder.Services.AddScoped<IEventProjector, MessageEventProjector>();
builder.Services.AddEventStoreRebuild<IMessages>();

var accessBaseUrl = builder.Configuration["Services:AccessControl"] ?? "http://127.0.0.1:8092/";
builder.Services.AddHttpClient<IAccessVerdictClient, HttpAccessVerdictClient>(http =>
{
    http.BaseAddress = new Uri(accessBaseUrl);
    http.Timeout = TimeSpan.FromSeconds(10);
});

builder.Services.AddMediatR(configuration =>
    configuration.RegisterServicesFromAssemblyContaining<SendMessageCommand>());

builder.Services.AddServiceMetrics("chat-messages");
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();
builder.Services.AddChatAuthentication(builder.Environment, builder.Configuration);
var verifierEnabled = builder.Environment.IsDevelopment() &&
    builder.Configuration["Jwt:VerifierSigningKey"] is { Length: >= 32 } verifierKey &&
    builder.Configuration["Jwt:VerifierAudience"] is { Length: > 0 } verifierAudience &&
    verifierAudience == "chat-verdict-dev" && verifierAudience != builder.Configuration["Jwt:Audience"] &&
    verifierKey != builder.Configuration["Jwt:SigningKey"] &&
    verifierKey != builder.Configuration["DevVerdict:SigningKey"] &&
    builder.Configuration["Jwt:VerifierIssuer"] == "chat-verdict-dev" &&
    builder.Configuration.GetValue<bool>("DevVerdict:Enabled");
if (verifierEnabled)
{
    builder.Services.AddAuthentication().AddJwtBearer("verdict-verifier", options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:VerifierIssuer"],
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:VerifierAudience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:VerifierSigningKey"]!)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });
}
builder.Services.AddTransient<ChatAuthenticationMiddleware>();

var app = builder.Build();

if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<EventStoreDbContext>().Database.Migrate();
    scope.ServiceProvider.GetRequiredService<ReadDbContext>().Database.Migrate();
}

app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (verifierEnabled)
    {
        var verifier = await context.AuthenticateAsync("verdict-verifier");
        if (verifier.Succeeded && verifier.Principal is not null)
        {
            var exactRoute = context.Request.Path.Equals("/messages/board-verdict/verify", StringComparison.Ordinal) &&
                             HttpMethods.IsPost(context.Request.Method);
            if (!exactRoute || verifier.Principal.FindFirst("kind")?.Value != "service" ||
                verifier.Principal.FindFirst("product")?.Value != "Chat" ||
                !verifier.Principal.HasClaim("scope", "verdict-result-only"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            context.User = verifier.Principal;
            context.Items["DevVerifierJwtValidated"] = true;
        }
    }
    if (context.User.Identity?.IsAuthenticated == true &&
        context.User.HasClaim("scope", "verdict-result-only") &&
        !context.Items.ContainsKey("DevVerifierJwtValidated"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next(context);
});
app.UseMiddleware<ChatAuthenticationMiddleware>();

var eventBus = app.Services.GetRequiredService<IEventBus>();
eventBus.Subscribe<IMessages>(app.Services.GetRequiredService<MessageEventStoreHandler>());
eventBus.Subscribe<IMessages>(app.Services.GetRequiredService<MessageEventHandler>());

app.MapControllers();
app.MapNotificationStream();
app.MapGet("/hc", () => Results.Ok("ok"));
app.MapServiceMetrics();

app.Run();

public partial class Program { }
