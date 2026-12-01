using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.ApiTests;

/// <summary>HTTP-контракт CorrelationToken, trace item и 404 для неизвестных сообщений.</summary>
public sealed class CommandCorrelationTokenApiTests : IClassFixture<ChatApiFactory>
{
    private readonly ChatApiFactory _factory;

    public CommandCorrelationTokenApiTests(ChatApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Every_command_endpoint_rejects_missing_and_empty_correlation_token()
    {
        using var client = _factory.CreateClient();
        var messageId = Guid.NewGuid();
        var requests = new (string Path, Dictionary<string, object?> Body)[]
        {
            ("/messages/send", new Dictionary<string, object?>
            {
                ["product"] = "Chat",
                ["role"] = "@BE",
                ["to"] = "@DO",
                ["text"] = "текст"
            }),
            ($"/messages/{messageId}/attachments", new Dictionary<string, object?>
            {
                ["role"] = "@BE",
                ["attachmentId"] = Guid.NewGuid()
            }),
            ($"/messages/{messageId}/read", new Dictionary<string, object?>
            {
                ["addressee"] = "@DO"
            })
        };

        foreach (var (path, body) in requests)
        {
            await AssertBadCorrelationToken(client, path, body);
            body["correlationToken"] = Guid.Empty;
            await AssertBadCorrelationToken(client, path, body);
        }
    }

    [Fact]
    public async Task Unknown_attachment_and_read_ids_return_404_without_internal_flag_in_json()
    {
        using var client = _factory.CreateClient();
        var messageId = Guid.NewGuid();

        using var addResponse = await client.PostAsJsonAsync($"/messages/{messageId}/attachments", new
        {
            correlationToken = Guid.NewGuid(),
            role = "@BE",
            attachmentId = Guid.NewGuid()
        });
        using var readResponse = await client.PostAsJsonAsync($"/messages/{messageId}/read", new
        {
            correlationToken = Guid.NewGuid(),
            addressee = "@DO"
        });

        Assert.Equal(HttpStatusCode.NotFound, addResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, readResponse.StatusCode);
        using var payload = JsonDocument.Parse(await readResponse.Content.ReadAsStringAsync());
        Assert.False(payload.RootElement.GetProperty("success").GetBoolean());
        Assert.NotEmpty(payload.RootElement.GetProperty("reasons").EnumerateArray());
        Assert.False(payload.RootElement.TryGetProperty("isNotFound", out _));
    }

    [Fact]
    public async Task Other_domain_violations_remain_400()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = "   "
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Valid_token_is_saved_in_http_context_items_for_trace()
    {
        var capture = new CorrelationTokenCapture();
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton<IStartupFilter>(new CaptureStartupFilter(capture))));
        using var client = factory.CreateClient();
        var token = Guid.NewGuid();

        using var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = token,
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = "trace correlation token"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(token, capture.Value);
    }

    private static async Task AssertBadCorrelationToken(
        HttpClient client,
        string path,
        Dictionary<string, object?> body)
    {
        using var response = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains(
            payload.RootElement.GetProperty("reasons").EnumerateArray(),
            reason => reason.GetString()?.Contains("correlationToken", StringComparison.Ordinal) == true);
    }

    private sealed class CorrelationTokenCapture
    {
        public Guid? Value { get; set; }
    }

    private sealed class CaptureStartupFilter : IStartupFilter
    {
        private readonly CorrelationTokenCapture _capture;

        public CaptureStartupFilter(CorrelationTokenCapture capture) => _capture = capture;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            => app =>
            {
                app.Use(async (context, continuation) =>
                {
                    await continuation();
                    if (context.Items.TryGetValue("ChatCorrelationToken", out var value) && value is Guid token)
                    {
                        _capture.Value = token;
                    }
                });
                next(app);
            };
    }
}
