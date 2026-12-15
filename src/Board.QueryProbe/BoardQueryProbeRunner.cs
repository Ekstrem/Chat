using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Board.QueryProbe;

/// <summary>Read-only role-scoped Board probe. Exit 0 means complete local lists and, when reported, matched external evidence.</summary>
public static class BoardQueryProbeRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<int> RunAsync(HttpClient client, string product, string expectedRole,
        string token, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        if (!ValidAgentToken(token, product, expectedRole))
        {
            await errors.WriteLineAsync("Missing/invalid agent JWT or product/role mismatch; no request sent.");
            return 2;
        }
        if (client.BaseAddress is not { IsAbsoluteUri: true } baseAddress
            || baseAddress.Scheme is not ("http" or "https"))
        {
            await errors.WriteLineAsync("An absolute HTTP(S) Board URL is required.");
            return 2;
        }
        try
        {
            var actions = await ReadListAsync(client, product, "my-actions", token, null, cancellationToken);
            var cards = await ReadListAsync(client, product, "cards", token, actions.Snapshot, cancellationToken);
            // Buffer output until both queues have succeeded, so failures cannot masquerade as empty work.
            await PrintAsync(output, "my-actions", actions, cancellationToken);
            await PrintAsync(output, "cards", cards, cancellationToken);
            if (cards.Snapshot.ExternalSync is { State: not "matched" } externalSync)
            {
                await errors.WriteLineAsync($"External fetch not proven ({externalSync.State}/{externalSync.ReasonCode}); verify Git and use Chat fallback.");
                return 2;
            }
            return 0;
        }
        catch (ProbeException exception)
        {
            await errors.WriteLineAsync(exception.Message);
            return 2;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await errors.WriteLineAsync("Board request timed out; retry required.");
            return 2;
        }
        catch (HttpRequestException)
        {
            await errors.WriteLineAsync("Board network failure; retry required.");
            return 2;
        }
        catch (JsonException)
        {
            await errors.WriteLineAsync("Invalid Board response; retry required.");
            return 2;
        }
    }

    private static async Task<BoardResult> ReadListAsync(HttpClient client, string product,
        string queue, string token, Snapshot? previous, CancellationToken cancellationToken)
    {
        var items = new List<Card>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        var cursor = (string?)null;
        var snapshot = previous;
        int? total = null;
        while (true)
        {
            var path = $"api/boards/{Uri.EscapeDataString(product)}/{queue}?limit=100";
            if (cursor is not null) path += "&cursor=" + Uri.EscapeDataString(cursor);
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Conflict)
                throw new ProbeException("Board snapshot changed (409); retry the whole probe.");
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new ProbeException("Board authorization failed (401/403); work state unknown.");
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                throw new ProbeException("Board snapshot unavailable (503); work state unknown.");
            if (!response.IsSuccessStatusCode)
                throw new ProbeException($"Board HTTP {(int)response.StatusCode}; work state unknown.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var page = await JsonSerializer.DeserializeAsync<Page>(stream, JsonOptions, cancellationToken)
                ?? throw new ProbeException("Invalid Board response; retry required.");
            if (page.Snapshot is not { Generation: > 0 } current || string.IsNullOrWhiteSpace(current.CommitSha)
                || page.Items is null || page.Total < 0)
                throw new ProbeException("Incomplete Board response; retry required.");
            if (!string.Equals(current.Freshness, "fresh", StringComparison.Ordinal))
                throw new ProbeException($"STALE Board snapshot in {queue}; work state unknown (retry after sync).");
            if (snapshot is not null && !SameGeneration(snapshot, current))
                throw new ProbeException("Board generation changed or external fetch evidence changed between pages/queues; retry the whole probe.");
            snapshot = current;
            if (total is not null && total.Value != page.Total)
                throw new ProbeException("Board result count changed; retry the whole probe.");
            total = page.Total;
            if (page.Items.Count > 100)
                throw new ProbeException("Board page exceeded limit 100; retry required.");
            foreach (var item in page.Items)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.CardId)
                    || string.IsNullOrWhiteSpace(item.Status) || string.IsNullOrWhiteSpace(item.SourcePath)
                    || !seen.Add(item.CardId))
                    throw new ProbeException("Incomplete or duplicate Board card; retry required.");
                items.Add(item);
            }
            if (string.IsNullOrEmpty(page.NextCursor))
            {
                if (items.Count != total.Value)
                    throw new ProbeException("Incomplete Board pagination; retry required.");
                return new BoardResult(snapshot, items);
            }
            if (page.Items.Count == 0 || !cursors.Add(page.NextCursor))
                throw new ProbeException("Board pagination did not advance; retry required.");
            cursor = page.NextCursor;
        }
    }

    private static bool SameGeneration(Snapshot first, Snapshot second) =>
        first.Generation == second.Generation
        && string.Equals(first.CommitSha, second.CommitSha, StringComparison.Ordinal)
        && string.Equals(first.RulesVersion, second.RulesVersion, StringComparison.Ordinal)
        && first.PublishedAt == second.PublishedAt
        // observedAtUtc/ageSeconds naturally advance; the evidence and its verdict must not.
        && first.ExternalSync?.ConfiguredRef == second.ExternalSync?.ConfiguredRef
        && first.ExternalSync?.State == second.ExternalSync?.State
        && first.ExternalSync?.ReasonCode == second.ExternalSync?.ReasonCode
        && first.ExternalSync?.LastSuccess == second.ExternalSync?.LastSuccess
        && first.ExternalSync?.LastAttempt == second.ExternalSync?.LastAttempt;

    private static async Task PrintAsync(TextWriter output, string queue, BoardResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await output.WriteLineAsync($"{queue}: freshness={result.Snapshot.Freshness} generation={result.Snapshot.Generation} commitSha={result.Snapshot.CommitSha} count={result.Items.Count}");
        if (result.Snapshot.ExternalSync is { } sync)
        {
            await output.WriteLineAsync($"  externalSync state={sync.State} reasonCode={sync.ReasonCode} configuredRef={sync.ConfiguredRef} "
                + $"lastSuccessSha={sync.LastSuccess?.Sha ?? "-"} lastSuccessAt={sync.LastSuccess?.AtUtc.ToString("O") ?? "-"} "
                + $"lastAttempt={sync.LastAttempt?.Result ?? "-"} errorCode={sync.LastAttempt?.ErrorCode ?? "-"} "
                + $"observedAtUtc={sync.ObservedAtUtc:O} ageSeconds={sync.AgeSeconds?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");
            if (sync.State == "matched")
                await output.WriteLineAsync("  External SHA matched at lastSuccess; current origin freshness is not independently proven.");
            else
                await output.WriteLineAsync("  WARNING: external origin freshness is not proven; cards remain visible for Git/Chat verification.");
        }
        else
            await output.WriteLineAsync("  externalSync=not-provided (legacy Board; external origin freshness unverified)");
        if (queue == "cards")
        {
            var free = result.Items.Where(card => card.Status == "ToDo" && card.NextRole is null).ToArray();
            if (free.Length > 0)
            {
                await output.WriteLineAsync("available-to-claim (not assigned; ToDo):");
                foreach (var card in free)
                    await PrintCardAsync(output, card, result.Snapshot.CommitSha, true);
            }
            var others = result.Items.Where(card => card.Status != "ToDo" || card.NextRole is not null).ToArray();
            if (others.Length > 0)
            {
                await output.WriteLineAsync("overview-other (not your personal queue):");
                foreach (var card in others)
                    await PrintCardAsync(output, card, result.Snapshot.CommitSha, false);
            }
        }
        else
            foreach (var card in result.Items)
                await PrintCardAsync(output, card, result.Snapshot.CommitSha, false);
    }

    private static async Task PrintCardAsync(TextWriter output, Card card, string commitSha, bool freeToClaim)
    {
        await output.WriteLineAsync($"  cardId={card.CardId} status={card.Status} sourcePath={card.SourcePath} nextRole={card.NextRole ?? "-"} nextAction={card.NextAction ?? "-"}");
        if (freeToClaim)
            await output.WriteLineAsync($"    priority=not-indexed; open source {card.SourcePath} at commitSha={commitSha} before claiming");
        if (!string.IsNullOrWhiteSpace(card.Diagnostic))
            await output.WriteLineAsync($"    diagnostic={card.Diagnostic}");
        if (!string.IsNullOrWhiteSpace(card.UnblockCondition))
            await output.WriteLineAsync($"    unblockCondition={card.UnblockCondition}");
    }

    private static bool ValidAgentToken(string token, string product, string expectedRole)
    {
        if (string.IsNullOrWhiteSpace(product) || string.IsNullOrWhiteSpace(expectedRole)
            || string.IsNullOrWhiteSpace(token)) return false;
        var segments = token.Split('.');
        if (segments.Length != 3 || segments.Any(string.IsNullOrWhiteSpace)) return false;
        try
        {
            using var header = JsonDocument.Parse(Decode(segments[0]));
            using var payload = JsonDocument.Parse(Decode(segments[1]));
            if (header.RootElement.ValueKind != JsonValueKind.Object
                || !header.RootElement.TryGetProperty("alg", out var alg)
                || alg.ValueKind != JsonValueKind.String || alg.GetString() is null or "none"
                || payload.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var claims = payload.RootElement;
            return ClaimEquals(claims, "kind", "agent")
                && ClaimEquals(claims, "product", product)
                && ClaimEquals(claims, "role", expectedRole)
                && claims.TryGetProperty("exp", out var expiry)
                && expiry.ValueKind == JsonValueKind.Number
                && expiry.TryGetInt64(out var seconds)
                && seconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        catch (Exception exception) when (exception is FormatException or JsonException or OverflowException)
        {
            return false;
        }
    }

    private static bool ClaimEquals(JsonElement payload, string key, string expected) =>
        payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
        && string.Equals(value.GetString(), expected, StringComparison.Ordinal);

    private static byte[] Decode(string segment)
    {
        var padded = segment.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight((padded.Length + 3) / 4 * 4, '='));
    }

    private sealed class ProbeException(string message) : Exception(message);
    private sealed record BoardResult(Snapshot Snapshot, IReadOnlyList<Card> Items);
    private sealed record Page(Snapshot? Snapshot, List<Card?>? Items, int Total, string? NextCursor);
    private sealed record Snapshot(long Generation, string CommitSha, string RulesVersion,
        DateTimeOffset PublishedAt, DateTimeOffset? LastCheckedAt, string Freshness,
        ExternalSync? ExternalSync = null);
    private sealed record ExternalSync(string ConfiguredRef, SyncSuccess? LastSuccess,
        SyncAttempt? LastAttempt, DateTimeOffset ObservedAtUtc, string State,
        string ReasonCode, double? AgeSeconds);
    private sealed record SyncSuccess(string Ref, string Sha, DateTimeOffset AtUtc);
    private sealed record SyncAttempt(DateTimeOffset AtUtc, string Result, string? ErrorCode);
    private sealed record Card(string CardId, string Status, string SourcePath,
        string? NextRole, string? NextAction, string? Diagnostic, string? UnblockCondition);
}
