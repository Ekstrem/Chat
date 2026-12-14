using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Messages.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Messages.IntegrationTests;

/// <summary>BE-006 U2/U3: strict UTF-8 на границе и byte-в-byte в PostgreSQL.</summary>
public sealed class Utf8ContractTests
{
    [Fact]
    public async Task Send_When_InvalidUtf8Bytes_Should_Return400()
    {
        await using var factory = await MessagesApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var json = "{\"correlationToken\":\"" + Guid.NewGuid()
                   + "\",\"product\":\"Chat\",\"role\":\"@BE\",\"to\":\"@DO\",\"text\":\"bad\u00FFbyte\"}";
        var bytes = Encoding.UTF8.GetBytes(json);
        var marker = Encoding.UTF8.GetBytes("\u00FF");
        var index = Array.IndexOf(bytes, marker[0]);
        bytes[index] = 0xFF;
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var response = await client.PostAsync("/messages/send", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("Привет, мир")]
    [InlineData("😀 emoji и кириллица")]
    public async Task Send_When_ValidUtf8_Should_RoundTripByteForByte(string text)
    {
        await using var factory = await MessagesApiFactory.CreateAsync();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "@DO", text
        });
        response.EnsureSuccessStatusCode();

        var recent = await WaitForRecentAsync(client, text);
        Assert.Equal(text, recent);
    }

    [Fact]
    public async Task Database_Should_Be_Utf8Encoded()
    {
        await using var factory = await MessagesApiFactory.CreateAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT pg_encoding_to_char(encoding) FROM pg_database WHERE datname = current_database()";
        var encoding = (string?)await command.ExecuteScalarAsync();
        Assert.Equal("UTF8", encoding);
    }

    private static async Task<string> WaitForRecentAsync(HttpClient client, string expected)
    {
        for (var attempt = 0; attempt < 100; attempt += 1)
        {
            var recent = await client.GetFromJsonAsync<RecentView>("/messages/recent?limit=20");
            var match = recent?.Messages.FirstOrDefault(message => message.Text == expected);
            if (match is not null) return match.Text;
            await TestPolling.DelayAsync(100);
        }
        throw new TimeoutException("текст не найден в recent");
    }

    private sealed record RecentView(List<RecentMessage> Messages);
    private sealed record RecentMessage(string Text);
}
