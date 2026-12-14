using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Chat.ApiTests;

/// <summary>
/// Level 3: микросервис не обрезает текст сообщения — что отправлено, то и возвращается
/// через каждый эндпоинт чтения (recent, inbox, search).
/// </summary>
public sealed class MessageTextIntegrityApiTests : IClassFixture<ChatApiFactory>
{
    private static readonly TimeSpan ProjectionTimeout = TimeSpan.FromSeconds(10);

    private readonly ChatApiFactory _factory;

    public MessageTextIntegrityApiTests(ChatApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData(199)]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(399)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(5000)]
    public async Task Send_LongText_When_ReadBackThroughSearch_ReturnsExactText(int length)
    {
        using var client = _factory.CreateClient();
        var text = BuildText(length);
        var messageId = await SendAsync(client, text);

        var stored = await ReadStoredTextAsync(client, messageId);

        Assert.Equal(text, stored);
    }

    [Fact]
    public async Task Send_LongText_When_ReadBackThroughRecent_ReturnsExactText()
    {
        using var client = _factory.CreateClient();
        var text = BuildText(1500);
        var messageId = await SendAsync(client, text);

        var stored = await WaitAsync(async () =>
        {
            using var payload = JsonDocument.Parse(await client.GetStringAsync("/messages/recent?since=0&limit=200"));
            return payload.RootElement.GetProperty("messages").EnumerateArray()
                .Where(item => item.GetProperty("messageId").GetGuid() == messageId)
                .Select(item => item.GetProperty("text").GetString())
                .FirstOrDefault();
        });

        Assert.Equal(text, stored);
    }

    [Fact]
    public async Task Send_LongText_When_ReadThroughInbox_ReturnsExactText()
    {
        using var client = _factory.CreateClient();
        var role = $"@r{Guid.NewGuid():N}";
        var text = BuildText(1500);
        var messageId = await SendAsync(client, text, to: role);

        var stored = await WaitAsync(async () =>
        {
            using var payload = JsonDocument.Parse(await client.GetStringAsync($"/messages/inbox?role={Uri.EscapeDataString(role)}&product=Chat"));
            return payload.RootElement.GetProperty("messages").EnumerateArray()
                .Where(item => item.GetProperty("messageId").GetGuid() == messageId)
                .Select(item => item.GetProperty("text").GetString())
                .FirstOrDefault();
        });

        Assert.Equal(text, stored);
    }

    [Fact]
    public async Task Send_TextWithEdgeWhitespace_When_ReadBack_ReturnsWhitespaceUnchanged()
    {
        using var client = _factory.CreateClient();
        var text = "  \t начало и конец с пробелами и табом \t  ";
        var messageId = await SendAsync(client, text);

        Assert.Equal(text, await ReadStoredTextAsync(client, messageId));
    }

    [Fact]
    public async Task Send_UnicodeText_When_ReadBack_ReturnsExactText()
    {
        using var client = _factory.CreateClient();
        var text = string.Concat(Enumerable.Repeat("ёжик 🚀 λäß œuf 你好 — «кавычки» ", 40));
        var messageId = await SendAsync(client, text);

        Assert.Equal(text, await ReadStoredTextAsync(client, messageId));
    }

    [Fact]
    public async Task Send_TextAtSizeLimit_When_ReadBack_ReturnsExactText()
    {
        using var client = _factory.CreateClient();
        var suffix = new string('a', 16 * 1024);
        var prefix = new string('б', 8192);
        var text = prefix + suffix;
        Assert.Equal(32 * 1024, Encoding.UTF8.GetByteCount(text));
        var messageId = await SendAsync(client, text);

        Assert.Equal(text, await ReadStoredTextAsync(client, messageId));
    }

    [Fact]
    public async Task Send_TextOverSizeLimit_When_Sent_Returns400()
    {
        using var client = _factory.CreateClient();
        var text = new string('a', 32 * 1024 + 1);

        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static string BuildText(int length)
    {
        var marker = $"#{Guid.NewGuid():N}#";
        var body = new StringBuilder(marker);
        while (body.Length < length)
        {
            body.Append("Строка длинного сообщения, которую микросервис обязан вернуть без обрезки. ");
        }

        return body.ToString(0, length);
    }

    private static async Task<Guid> SendAsync(HttpClient client, string text, string to = "@DO")
    {
        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to,
            text
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(payload.RootElement.GetProperty("success").GetBoolean());
        return payload.RootElement.GetProperty("messageId").GetGuid();
    }

    private static async Task<string> ReadStoredTextAsync(HttpClient client, Guid messageId)
        => await WaitAsync(async () =>
        {
            using var payload = JsonDocument.Parse(await client.GetStringAsync("/messages/search?limit=200"));
            return payload.RootElement.EnumerateArray()
                .Where(item => item.GetProperty("id").GetGuid() == messageId)
                .Select(item => item.GetProperty("text").GetString())
                .FirstOrDefault();
        });

    /// <summary>Проекция асинхронная: ждём появления строки в Read Store.</summary>
    private static async Task<string> WaitAsync(Func<Task<string?>> read)
    {
        var deadline = DateTime.UtcNow + ProjectionTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var value = await read();
            if (value is not null)
            {
                return value;
            }

            await TestPolling.DelayAsync(50);
        }

        throw new TimeoutException("Сообщение не появилось в Read Store за отведённое время.");
    }
}
