using System.Text;
using Board.Api;
using Board.Api.Indexing;
using Board.Api.Queries;
using Board.Api.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Polly;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("BoardDb")
    ?? throw new InvalidOperationException("ConnectionStrings:BoardDb обязателен для отдельного Read Store Board");
var jwtKey = builder.Configuration["Jwt:SigningKey"]
    ?? throw new InvalidOperationException("Jwt:SigningKey обязателен; Board не поддерживает bypass");
if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException("Jwt:SigningKey должен содержать не менее 32 байт");

foreach (var project in builder.Configuration.GetSection("Board:Projects").GetChildren())
{
    if (!project.GetValue<bool>("ExternalSyncEnabled")) continue;
    if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
        throw new InvalidOperationException("Board externalSync is available only in Development or Testing.");
    if (project["ExternalSyncSourceMode"] is not ("fetch-status-v1" or "legacy-marker-only"))
        throw new InvalidOperationException("Board externalSync requires an explicit supported source mode.");
}
builder.Services.Configure<BoardOptions>(builder.Configuration.GetSection("Board"));
builder.Services.AddDbContext<BoardDbContext>(options => options.UseNpgsql(connectionString,
    npgsql => npgsql.MigrationsAssembly("Board.Api").EnableRetryOnFailure()));
// Транзакционные действия выполняются целиком через CreateExecutionStrategy().
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IGitSnapshotReader, GitSnapshotReader>();
builder.Services.AddSingleton<BoardCardParser>();
builder.Services.AddHttpClient<BoardVerdictVerifier>()
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
    .AddResilienceHandler("verdict-result-only", pipeline => pipeline.AddTimeout(TimeSpan.FromSeconds(5)));
builder.Services.AddScoped<BoardPublisher>();
builder.Services.AddScoped<BoardReadService>();
builder.Services.AddSingleton<BoardExternalSyncReader>();
builder.Services.AddSingleton<BoardCursorCodec>();
if (builder.Configuration.GetValue("Board:EnablePoller", true))
    builder.Services.AddHostedService<BoardPoller>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = "chat",
        ValidateAudience = true,
        ValidAudience = "chat",
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30)
    };
});
builder.Services.AddAuthorization();
builder.Services.AddControllers();
builder.Services.AddHealthChecks();

var app = builder.Build();
using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<BoardDbContext>().Database.Migrate();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHealthChecks("/hc");
app.Run();

public partial class Program { }
