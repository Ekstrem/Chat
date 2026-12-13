using System.Net.Http.Json;
using System.Text.Json;
using Messages.Application;
using Microsoft.Extensions.Configuration;

namespace Messages.Api.Access;

/// <summary>HTTP-клиент вердиктов AccessControl; ошибка/недоступность = deny (fail-closed).</summary>
public sealed class HttpAccessVerdictClient : IAccessVerdictClient
{
    private readonly HttpClient _http;
    private readonly string? _token;

    public HttpAccessVerdictClient(HttpClient http, IConfiguration configuration)
    {
        _http = http;
        _token = configuration["Services:AccessControlToken"];
    }

    public Task<AccessVerdict> CanReadAsync(string product, string role, string target, CancellationToken cancellationToken)
        => AskAsync("can-read", product, role, target, cancellationToken);

    public Task<AccessVerdict> CanWriteAsync(string product, string role, string target, CancellationToken cancellationToken)
        => AskAsync("can-write", product, role, target, cancellationToken);

    private async Task<AccessVerdict> AskAsync(
        string verdict, string product, string role, string target, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"access/{verdict}?product={Uri.EscapeDataString(product)}"
                      + $"&role={Uri.EscapeDataString(role)}&target={Uri.EscapeDataString(target)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(_token))
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new AccessVerdict(false, $"access-control: HTTP {(int)response.StatusCode}");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            return new AccessVerdict(
                root.TryGetProperty("allowed", out var allowed) && allowed.ValueKind == JsonValueKind.True,
                root.TryGetProperty("reason", out var reason) ? reason.GetString() ?? string.Empty : string.Empty,
                root.TryGetProperty("escalationRole", out var escalation) ? escalation.GetString() : null);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new AccessVerdict(false, $"access-control недоступен: {exception.Message}");
        }
    }
}
