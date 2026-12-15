using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace Board.IntegrationTests;

internal sealed class BoardApiFactory : WebApplicationFactory<Program>
{
    private const string SigningKey = "board-fixture-only-signing-key-not-for-production-2026";
    private readonly string _connection;
    private readonly string _repo;
    private readonly string[] _chatPaths;
    private readonly string[] _diaryPaths;
    private readonly long _epoch;
    private readonly string[] _reviewerRoles;
    private readonly HttpMessageHandler? _verifierHandler;
    private readonly string? _verdictCardId;
    private readonly string? _verdictEndpoint;
    private readonly bool _externalSyncEnabled;
    private readonly string? _externalSyncSourceMode;
    private readonly Dictionary<string, string?> _priorEnvironment = new(StringComparer.Ordinal);

    public BoardApiFactory(string connection, string repo, string[] chatPaths,
        string[]? diaryPaths = null, long epoch = 1, string[]? reviewerRoles = null,
        string? verdictCardId = null, HttpMessageHandler? verifierHandler = null,
        string? verdictEndpoint = null, bool externalSyncEnabled = false,
        string? externalSyncSourceMode = "fetch-status-v1")
    {
        _connection = connection;
        _repo = repo;
        _chatPaths = chatPaths;
        _diaryPaths = diaryPaths ?? Array.Empty<string>();
        _epoch = epoch;
        _reviewerRoles = reviewerRoles ?? Array.Empty<string>();
        _verdictCardId = verdictCardId;
        _verifierHandler = verifierHandler;
        _verdictEndpoint = verdictEndpoint ?? "https://verifier.example.test/messages/board-verdict/verify";
        _externalSyncEnabled = externalSyncEnabled;
        _externalSyncSourceMode = externalSyncSourceMode;
        var early = new Dictionary<string, string?>
        {
            ["ConnectionStrings__BoardDb"] = connection,
            ["Jwt__SigningKey"] = SigningKey,
            ["Board__EnablePoller"] = "false",
            ["Board__Projects__Chat__RepositoryPath"] = repo,
            ["Board__Projects__Chat__Branch"] = "main",
            ["Board__Projects__Chat__ExternalSyncEnabled"] = externalSyncEnabled.ToString(),
            ["Board__Projects__Chat__ExternalSyncSourceMode"] = externalSyncSourceMode,
            ["Board__Projects__Chat__RulesEpoch"] = epoch.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Board__Projects__Chat__KnownRoles__0"] = "@BE",
            ["Board__Projects__Chat__KnownRoles__1"] = "@AR",
            ["Board__Projects__Chat__KnownRoles__2"] = "@LM",
            ["Board__Projects__Chat__KnownRoles__3"] = "@FE",
            ["Board__Projects__Chat__CoordinatorRole"] = "@LM",
            ["Board__Projects__XDiary__RepositoryPath"] = repo,
            ["Board__Projects__XDiary__Branch"] = "main",
            ["Board__Projects__XDiary__RulesEpoch"] = "1",
            ["Board__Projects__XDiary__KnownRoles__0"] = "@FE",
            ["Board__Projects__XDiary__KnownRoles__1"] = "@LM",
            ["Board__Projects__XDiary__CoordinatorRole"] = "@LM"
        };
        for (var index = 0; index < 10; index++)
        {
            early[$"Board__Projects__Chat__CardPaths__{index}"] = index < chatPaths.Length
                ? chatPaths[index] : null;
            early[$"Board__Projects__XDiary__CardPaths__{index}"] = index < _diaryPaths.Length
                ? _diaryPaths[index] : null;
            early[$"Board__Projects__Chat__ReviewerRoles__{index}"] = index < _reviewerRoles.Length
                ? _reviewerRoles[index] : null;
        }
        if (verdictCardId is not null)
        {
            early["Board__Projects__Chat__KnownRoles__4"] = "@DO";
            early["Board__Projects__Chat__VerdictVerification__Endpoint"] = _verdictEndpoint;
            early["Board__Projects__Chat__VerdictVerification__ServiceToken"] = ServiceVerdictToken();
            early[$"Board__Projects__Chat__VerdictVerification__Cards__{verdictCardId}__ReviewerRole"] = "@AR";
            early[$"Board__Projects__Chat__VerdictVerification__Cards__{verdictCardId}__ExecutorRole"] = "@DO";
        }
        foreach (var (key, value) in early)
        {
            _priorEnvironment.Add(key, Environment.GetEnvironmentVariable(key));
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    protected override void Dispose(bool disposing)
    {
        try { base.Dispose(disposing); }
        finally
        {
            if (disposing)
                foreach (var (key, previous) in _priorEnvironment)
                    Environment.SetEnvironmentVariable(key, previous);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:BoardDb"] = _connection,
                ["Jwt:SigningKey"] = SigningKey,
                ["Board:EnablePoller"] = "false",
                ["Board:PollSeconds"] = "3600",
                ["Board:Projects:Chat:RepositoryPath"] = _repo,
                ["Board:Projects:Chat:Branch"] = "main",
                ["Board:Projects:Chat:ExternalSyncEnabled"] = _externalSyncEnabled.ToString(),
                ["Board:Projects:Chat:ExternalSyncSourceMode"] = _externalSyncSourceMode,
                ["Board:Projects:Chat:RulesEpoch"] = _epoch.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Board:Projects:Chat:KnownRoles:0"] = "@BE",
                ["Board:Projects:Chat:KnownRoles:1"] = "@AR",
                ["Board:Projects:Chat:KnownRoles:2"] = "@LM",
                ["Board:Projects:Chat:KnownRoles:3"] = "@FE",
                ["Board:Projects:Chat:CoordinatorRole"] = "@LM",
                ["Board:Projects:XDiary:RepositoryPath"] = _repo,
                ["Board:Projects:XDiary:Branch"] = "main",
                ["Board:Projects:XDiary:RulesEpoch"] = "1",
                ["Board:Projects:XDiary:KnownRoles:0"] = "@FE",
                ["Board:Projects:XDiary:KnownRoles:1"] = "@LM",
                ["Board:Projects:XDiary:CoordinatorRole"] = "@LM"
            };
            for (var index = 0; index < _chatPaths.Length; index++)
                settings[$"Board:Projects:Chat:CardPaths:{index}"] = _chatPaths[index];
            for (var index = 0; index < _diaryPaths.Length; index++)
                settings[$"Board:Projects:XDiary:CardPaths:{index}"] = _diaryPaths[index];
            for (var index = 0; index < _reviewerRoles.Length; index++)
                settings[$"Board:Projects:Chat:ReviewerRoles:{index}"] = _reviewerRoles[index];
            if (_verdictCardId is not null)
            {
                settings["Board:Projects:Chat:KnownRoles:4"] = "@DO";
                settings["Board:Projects:Chat:VerdictVerification:Endpoint"] = _verdictEndpoint;
                settings["Board:Projects:Chat:VerdictVerification:ServiceToken"] = ServiceVerdictToken();
                settings[$"Board:Projects:Chat:VerdictVerification:Cards:{_verdictCardId}:ReviewerRole"] = "@AR";
                settings[$"Board:Projects:Chat:VerdictVerification:Cards:{_verdictCardId}:ExecutorRole"] = "@DO";
            }
            configuration.AddInMemoryCollection(settings);
        });
        if (_verifierHandler is not null)
            builder.ConfigureServices(services => services.AddHttpClient<Board.Api.Indexing.BoardVerdictVerifier>()
                .ConfigurePrimaryHttpMessageHandler(() => _verifierHandler));
    }

    public static string ServiceVerdictToken()
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
        var jwt = new JwtSecurityToken("chat", "chat", new[]
        {
            new Claim("product", "Chat"), new Claim("kind", "service"),
            new Claim("scope", "verdict-result-only")
        }, expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    public static string Token(string product, string role, string kind = "agent")
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
        var jwt = new JwtSecurityToken("chat", "chat", new[]
        {
            new Claim("product", product), new Claim("role", role), new Claim("kind", kind)
        }, expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }
}
