using System.Net.Http.Json;
using Xunit;

namespace Agents.IntegrationTests;

/// <summary>R1/R5 ADR-005: Agents отдаёт registry-события через /notifications/stream.</summary>
public sealed class RegistryStreamTests
{
    [Fact]
    public async Task NotificationsStream_When_AgentRegistered_ShouldEmitRegistryEvent()
    {
        await using var factory = await AgentsApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/notifications/stream?product=Chat");
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        var role = $"@SS{Guid.NewGuid():N}";
        var sessionId = $"session-{Guid.NewGuid():N}";

        using var registration = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role, sessionId
        });
        registration.EnsureSuccessStatusCode();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var eventType = string.Empty;
        var data = string.Empty;
        while (!timeout.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line is null) break;
            if (line.StartsWith("event:", StringComparison.Ordinal)) eventType = line[6..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal)) data = line[5..].Trim();
            else if (line.Length == 0 && eventType.Length > 0) break;
        }

        Assert.Equal("chat.agent-registered.v1", eventType);
        Assert.Contains(role, data, StringComparison.Ordinal);
        Assert.Contains(sessionId, data, StringComparison.Ordinal);
    }
}
