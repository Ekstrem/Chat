using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace Chat.ApiTests;

/// <summary>trace_rule: токен команды == X-Correlation-Id == structured error log.</summary>
public sealed class TraceRuleApiTests
{
    [Fact]
    public async Task Command_When_DurableStoreFails_Should_Return500WithMatchingCorrelationTokenAndLog()
    {
        using var factory = new ChatApiFactory { FailEventStore = true };
        using var client = factory.CreateClient();
        var correlationToken = Guid.NewGuid();

        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken,
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = "trace rule fault injection"
        });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("X-Correlation-Id", out var values));
        Assert.Equal(correlationToken.ToString(), Assert.Single(values!));
        Assert.Contains(factory.ErrorLogs, line => line.Contains(correlationToken.ToString(), StringComparison.Ordinal));
    }
}
