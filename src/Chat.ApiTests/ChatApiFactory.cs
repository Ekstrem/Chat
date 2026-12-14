using System.Collections.Concurrent;
using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.DomainServices;
using Chat.InternalContracts;
using Chat.Storage;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Chat.ApiTests;

/// <summary>
/// РЎС‚РµРЅРґ СѓСЂРѕРІРЅСЏ 3: РїСЂРёР»РѕР¶РµРЅРёРµ С†РµР»РёРєРѕРј С‡РµСЂРµР· HTTP, РЅРѕ Read Store Рё СЃРѕСЃС‚РѕСЏРЅРёРµ Р°РіСЂРµРіР°С‚Р° вЂ”
/// РІ РїР°РјСЏС‚Рё (Р±РµР· Postgres).
/// </summary>
public sealed class ChatApiFactory : WebApplicationFactory<Program>
{
    private static readonly InMemoryDatabaseRoot InMemoryRoot = new();
    private readonly ListLoggerProvider _logProvider = new();
    private readonly string? _signingKey;
    private readonly bool _bypassAuth;
    private readonly string? _authMode;
    private readonly string _databaseName = $"chat-api-tests-{Guid.NewGuid():N}";

    public ChatApiFactory() : this(null, true) { }

    internal ChatApiFactory(string? signingKey = null, bool bypassAuth = true, string? authMode = null)
    {
        _signingKey = signingKey;
        _bypassAuth = bypassAuth;
        _authMode = authMode;
    }

    internal bool FailEventStore { get; set; }

    internal IReadOnlyList<string> ErrorLogs => _logProvider.ErrorLogs;

    /// <summary>Явный content root: не зависит от OutDir и расположения Chat.sln.</summary>
    public static string ResolveApiContentRoot()
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(ChatApiFactory).Assembly.Location)!);
        for (var level = 0; level < 8 && directory is not null; level++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "Chat.Api");
            if (File.Exists(Path.Combine(candidate, "Chat.Api.csproj")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException(
            $"Chat.Api/Chat.Api.csproj не найден при подъёме от {typeof(ChatApiFactory).Assembly.Location}");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(ResolveApiContentRoot());
        builder.UseEnvironment("Testing");
        builder.UseSetting("BypassAuth", _bypassAuth ? "true" : "false");
        if (_authMode is not null) builder.UseSetting("AuthMode", _authMode);
        if (_signingKey is not null)
        {
            builder.UseSetting("Jwt:SigningKey", _signingKey);
        }
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.SetMinimumLevel(LogLevel.Error);
            logging.AddProvider(_logProvider);
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ReadDbContext>();
            services.RemoveAll<DbContextOptions<ReadDbContext>>();
            services.AddDbContext<ReadDbContext>(options => options.UseInMemoryDatabase(_databaseName, InMemoryRoot));

            services.RemoveAll<IReadModelStore<IChat, MessageReadModel>>();
            services.RemoveAll<IReadModelStore<IChat, InboxRowReadModel>>();
            services.RemoveAll<IReadModelStore<IChat, LastReadReadModel>>();
            services.RemoveAll<IReadRepository<IChat, MessageReadModel>>();
            services.RemoveAll<IReadRepository<IChat, InboxRowReadModel>>();
            services.RemoveAll<IReadRepository<IChat, LastReadReadModel>>();
            services.RemoveAll<IQueryableReadRepository<IChat, MessageReadModel>>();
            services.RemoveAll<IQueryableReadRepository<IChat, InboxRowReadModel>>();
            services.RemoveAll<IQueryableReadRepository<IChat, LastReadReadModel>>();
            services.RemoveAll<IAnemicModelRepository<IChat, IChatAnemicModel>>();
            services.RemoveAll<IEventStoreRepository<IChat, IChatAnemicModel>>();
            services.AddScoped<IEventStoreRepository<IChat, IChatAnemicModel>>(_ =>
                new NullEventStoreRepository(this));

            services.AddScoped<IReadModelStore<IChat, MessageReadModel>>(provider =>
                new PostgresReadModelStore<IChat, MessageReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadModelStore<IChat, InboxRowReadModel>>(provider =>
                new PostgresReadModelStore<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadModelStore<IChat, LastReadReadModel>>(provider =>
                new PostgresReadModelStore<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));

            services.AddScoped<IReadRepository<IChat, MessageReadModel>>(provider =>
                new PostgresReadRepository<IChat, MessageReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadRepository<IChat, InboxRowReadModel>>(provider =>
                new PostgresReadRepository<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IReadRepository<IChat, LastReadReadModel>>(provider =>
                new PostgresReadRepository<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));

            services.AddScoped<IQueryableReadRepository<IChat, MessageReadModel>>(provider =>
                new PostgresReadRepository<IChat, MessageReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IQueryableReadRepository<IChat, InboxRowReadModel>>(provider =>
                new PostgresReadRepository<IChat, InboxRowReadModel>(provider.GetRequiredService<ReadDbContext>()));
            services.AddScoped<IQueryableReadRepository<IChat, LastReadReadModel>>(provider =>
                new PostgresReadRepository<IChat, LastReadReadModel>(provider.GetRequiredService<ReadDbContext>()));

            services.AddScoped<IAnemicModelRepository<IChat, IChatAnemicModel>, NullAnemicModelRepository>();

            // Типизированная сериализация VO (QG-311).
            services.AddSingleton(ChatValueObjectRegistry.Build());
            services.AddSingleton(ChatValueObjectRegistry.CreateSerializer());
        });
    }
}
