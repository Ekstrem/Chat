using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using Board.Api.Queries;
using Board.QueryProbe;
using Xunit;

namespace Board.IntegrationTests;

/// <summary>Настоящий dev smoke: отдельный Kestrel process + git fixture + PostgreSQL.</summary>
public sealed class BoardLiveSmokeTests
{
    [Fact]
    public async Task IsolatedDevService_PollsGit_AndServesAuthenticatedSnapshot()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Живой smoke\n**Статус:** В работе\n**Исполнитель:** @BE\n");
        var sha = await git.CommitAsync();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var binary = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "Board.Api", "bin", "Release", "net8.0", "Board.Api.dll"));
        Assert.True(File.Exists(binary), "Build Board.Api Release before live smoke");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(binary)!,
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        start.ArgumentList.Add(binary);
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add($"http://127.0.0.1:{port}");
        // Тест стартует только со своим манифестом: никакие env других фабрик/продуктов
        // не должны попадать в отдельный Kestrel-процесс и создавать ложные карточки.
        foreach (var key in start.Environment.Keys
                     .Where(key => key.StartsWith("Board__Projects__", StringComparison.OrdinalIgnoreCase))
                     .ToArray())
            start.Environment.Remove(key);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__BoardDb"] = database.ConnectionString;
        start.Environment["Jwt__SigningKey"] = "board-fixture-only-signing-key-not-for-production-2026";
        start.Environment["Board__EnablePoller"] = "true";
        start.Environment["Board__PollSeconds"] = "1";
        start.Environment["Board__MaxAgeSeconds"] = "30";
        start.Environment["Board__Projects__Chat__RepositoryPath"] = git.Root;
        start.Environment["Board__Projects__Chat__Branch"] = "main";
        start.Environment["Board__Projects__Chat__RulesEpoch"] = "1";
        start.Environment["Board__Projects__Chat__KnownRoles__0"] = "@BE";
        start.Environment["Board__Projects__Chat__CardPaths__0"] = "cards/BE-001.md";
        using var process = Process.Start(start) ?? throw new IOException("Could not start Board.Api");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", BoardApiFactory.Token("Chat", "@BE"));
            BoardListDto? visible = null;
            string lastResponse = "none";
            for (var attempt = 0; attempt < 60; attempt++)
            {
                if (process.HasExited) throw new IOException("Board.Api exited before smoke: " + await stderr);
                try
                {
                    using var response = await client.GetAsync("/api/boards/Chat/my-actions");
                    lastResponse = $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
                    if (response.IsSuccessStatusCode)
                    {
                        visible = await response.Content.ReadFromJsonAsync<BoardListDto>();
                        break;
                    }
                }
                catch (HttpRequestException) { /* Kestrel ещё запускается. */ }
                await Task.Delay(200);
            }
            if (visible is null)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw new IOException("Board live smoke did not publish: " + lastResponse + "\n" + await stdout + "\n" + await stderr);
            }
            Assert.Equal(sha, visible.Snapshot.CommitSha);
            Assert.Equal("@BE", Assert.Single(visible.Items).NextRole);
            client.DefaultRequestHeaders.Authorization = null;
            using var denied = await client.GetAsync("/api/boards/Chat/my-actions");
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            using var queryOutput = new StringWriter();
            using var queryErrors = new StringWriter();
            var queryExit = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE",
                BoardApiFactory.Token("Chat", "@BE"), queryOutput, queryErrors, CancellationToken.None);
            Assert.Equal(0, queryExit);
            Assert.Contains("my-actions: freshness=fresh", queryOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("cards: freshness=fresh", queryOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("commitSha=" + sha, queryOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("sourcePath=cards/BE-001.md", queryOutput.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, queryErrors.ToString());
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            _ = await stdout;
            _ = await stderr;
        }
    }
}
