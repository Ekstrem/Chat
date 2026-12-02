using System.Net;
using System.Net.Http.Json;
using System.Text;
using Xunit;

namespace Chat.ApiTests;

/// <summary>QG-706: transport-негативы без выдуманной авторизации trusted-профиля.</summary>
public sealed class TransportContractApiTests : IClassFixture<ChatApiFactory>
{
    private readonly ChatApiFactory _factory;

    public TransportContractApiTests(ChatApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Send_When_JsonMalformed_Should_Return400()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("{\"product\":", Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/messages/send", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Send_When_MethodNotAllowed_Should_Return405()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/messages/send");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task Inbox_When_RoleMissing_Should_Return400()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/messages/inbox");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    // 07-S4 «крах пилота»: зомби-курсор без product запрещён.
    public async Task Inbox_When_ProductMissing_Should_Return400()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/messages/inbox?role=%40BE");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("product", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Send_When_CorrelationTokenMissing_Should_Return400()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = "missing token"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
