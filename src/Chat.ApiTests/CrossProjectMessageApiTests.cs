using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Chat.ApiTests;

/// <summary>
/// Level 3: кросс-проектная видимость — роли разных проектов (Chat, XDiary)
/// видят сообщения друг друга, а product-фильтр ограничивает видимость своим проектом.
/// </summary>
public sealed class CrossProjectMessageApiTests : IClassFixture<ChatApiFactory>
{
    private static readonly TimeSpan ProjectionTimeout = TimeSpan.FromSeconds(10);

    private readonly ChatApiFactory _factory;

    public CrossProjectMessageApiTests(ChatApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Messages_From_Different_Products_Are_Visible_Without_Filter()
    {
        using var client = _factory.CreateClient();

        await SendAsync(client, "Chat", "@BE", "@DO", "сообщение из Chat");
        await SendAsync(client, "XDiary", "@AR", "@DO", "сообщение из XDiary");

        var searchResult = await WaitAsync(async () =>
        {
            using var payload = JsonDocument.Parse(
                await client.GetStringAsync("/messages/search?limit=200"));
            return payload.RootElement.EnumerateArray()
                .Where(item => item.GetProperty("to").EnumerateArray()
                    .Any(addr => addr.GetString() == "@DO"))
                .Select(item => item.GetProperty("text").GetString())
                .ToList();
        });

        Assert.Contains("сообщение из Chat", searchResult);
        Assert.Contains("сообщение из XDiary", searchResult);
    }

    [Fact]
    public async Task Product_Filter_Hides_Messages_From_Other_Products()
    {
        using var client = _factory.CreateClient();

        await SendAsync(client, "Chat", "@BE", "@DO", "chat-msg");
        await SendAsync(client, "XDiary", "@AR", "@DO", "xdiary-msg");

        var chatOnly = await WaitForAnyAsync(async () =>
        {
            using var payload = JsonDocument.Parse(
                await client.GetStringAsync("/messages/search?product=Chat&limit=200"));
            return payload.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("text").GetString())
                .ToList();
        });

        Assert.Contains("chat-msg", chatOnly);
        Assert.DoesNotContain("xdiary-msg", chatOnly);
    }

    [Fact]
    public async Task Inbox_Returns_Product_Field_And_Filters_By_Product()
    {
        using var client = _factory.CreateClient();
        var role = $"@r{Guid.NewGuid():N}";

        await SendAsync(client, "Chat", "@BE", role, "из Chat");
        await SendAsync(client, "XDiary", "@AR", role, "из XDiary");

        // Без фильтра — оба сообщения, курсор авто-сдвинут.
        var all = await WaitForAnyAsync(async () =>
        {
            using var payload = JsonDocument.Parse(
                await client.GetStringAsync($"/messages/inbox?role={Uri.EscapeDataString(role)}"));
            var messages = payload.RootElement.GetProperty("messages").EnumerateArray().ToList();
            if (messages.Count < 2) return null;
            return messages.Select(item => new
            {
                Text = item.GetProperty("text").GetString(),
                Product = item.TryGetProperty("product", out var p) ? p.GetString() : null
            }).ToList();
        });

        Assert.Equal(2, all!.Count);
        Assert.Contains(all, item => item.Product == "Chat");
        Assert.Contains(all, item => item.Product == "XDiary");

        // Курсоры независимы: global-чтение не съедает product-инбоксы.
        var after = await client.GetStringAsync(
            $"/messages/inbox?role={Uri.EscapeDataString(role)}&product=Chat");
        using var afterDoc = JsonDocument.Parse(after);
        var afterMessages = afterDoc.RootElement.GetProperty("messages").EnumerateArray().ToList();
        var chat = Assert.Single(afterMessages);
        Assert.Equal("Chat", chat.GetProperty("product").GetString());

        var secondChat = JsonDocument.Parse(await client.GetStringAsync(
            $"/messages/inbox?role={Uri.EscapeDataString(role)}&product=Chat"));
        Assert.Empty(secondChat.RootElement.GetProperty("messages").EnumerateArray());

        var xdiary = JsonDocument.Parse(await client.GetStringAsync(
            $"/messages/inbox?role={Uri.EscapeDataString(role)}&product=XDiary"));
        Assert.Equal("XDiary", Assert.Single(xdiary.RootElement.GetProperty("messages").EnumerateArray())
            .GetProperty("product").GetString());
    }

    [Fact]
    public async Task Recent_Returns_Product_Field_And_Filters_By_Product()
    {
        using var client = _factory.CreateClient();

        await SendAsync(client, "Chat", "@BE", "@DO", "chat-recent");
        await SendAsync(client, "XDiary", "@AR", "@PO", "xdiary-recent");

        var all = await WaitForAnyAsync(async () =>
        {
            using var payload = JsonDocument.Parse(
                await client.GetStringAsync("/messages/recent?since=0&limit=200"));
            return payload.RootElement.GetProperty("messages").EnumerateArray()
                .Select(item => new
                {
                    Text = item.GetProperty("text").GetString(),
                    Product = item.TryGetProperty("product", out var productElement)
                        ? productElement.GetString() : null
                })
                .ToList();
        });

        Assert.Contains(all, item => item.Product == "Chat");
        Assert.Contains(all, item => item.Product == "XDiary");

        var filteredResponse = await client.GetStringAsync(
            "/messages/recent?since=0&limit=200&product=XDiary");
        using var filteredDoc = JsonDocument.Parse(filteredResponse);
        var texts = filteredDoc.RootElement.GetProperty("messages").EnumerateArray()
            .Select(item => item.GetProperty("text").GetString())
            .ToList();

        Assert.DoesNotContain("chat-recent", texts);
        Assert.Contains("xdiary-recent", texts);
    }

    [Fact]
    public async Task Inbox_Filtered_By_Product_Returns_Property_In_Response()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/messages/inbox?role=%40DO&product=Chat");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("@DO", payload.RootElement.GetProperty("role").GetString());
        Assert.Equal("Chat", payload.RootElement.GetProperty("product").GetString());
    }

    private static async Task SendAsync(
        HttpClient client, string product, string role, string to, string text)
    {
        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product,
            role,
            to,
            text
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Ждём пока в ответе появится хотя бы один элемент.</summary>
    private static async Task<T> WaitForAnyAsync<T>(Func<Task<T?>> read) where T : class, System.Collections.IEnumerable
    {
        return await WaitAsync(async () =>
        {
            var result = await read();
            if (result is not null) foreach (var _ in result) return result;
            return default;
        });
    }

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> read)
    {
        var deadline = DateTime.UtcNow + ProjectionTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var value = await read();
            if (value is not null && !(value is bool b && !b)) return value;

            await Task.Delay(50);
        }

        throw new TimeoutException("Проекция не появилась в Read Store за отведённое время.");
    }
}