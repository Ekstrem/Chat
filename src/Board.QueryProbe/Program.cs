using Board.QueryProbe;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;

var url = Environment.GetEnvironmentVariable("BOARD_URL");
var product = Environment.GetEnvironmentVariable("BOARD_PRODUCT");
var role = Environment.GetEnvironmentVariable("BOARD_ROLE");
var token = Environment.GetEnvironmentVariable("BOARD_TOKEN");
if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUri)
    || baseUri.Scheme is not ("http" or "https")
    || baseUri.Query.Length > 0 || baseUri.Fragment.Length > 0)
{
    Console.Error.WriteLine("BOARD_URL must be an absolute HTTP(S) URL.");
    return 2;
}
var services = new ServiceCollection();
services.AddHttpClient("board", client =>
{
    // Сохраняем путь приватного reverse proxy и без завершающего слэша в BOARD_URL.
    client.BaseAddress = new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(15);
}).AddResilienceHandler("board", pipeline => pipeline.AddRetry(
    new HttpRetryStrategyOptions { MaxRetryAttempts = 2 }));
using var provider = services.BuildServiceProvider();
using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("board");
return await BoardQueryProbeRunner.RunAsync(client, product ?? string.Empty,
    role ?? string.Empty, token ?? string.Empty, Console.Out, Console.Error,
    CancellationToken.None);
