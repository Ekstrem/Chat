using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Board.Api.Indexing;

namespace Board.Api.Queries;

/// <summary>Observes the trusted repository's local fetch evidence; never contacts an origin or writes files.</summary>
public sealed class BoardExternalSyncReader
{
    private const int MaxEvidenceBytes = 16 * 1024;
    private static readonly Regex ShaPattern = new("\\A[0-9a-fA-F]{40}\\z", RegexOptions.CultureInvariant);
    private readonly IGitSnapshotReader _git;
    private readonly TimeProvider _clock;

    public BoardExternalSyncReader(IGitSnapshotReader git, TimeProvider clock)
    {
        _git = git;
        _clock = clock;
    }

    public async Task<BoardExternalSyncDto> ReadAsync(BoardProjectOptions project, string snapshotSha,
        CancellationToken cancellationToken)
    {
        var observed = _clock.GetUtcNow();
        BoardExternalSyncDto Result(BoardExternalSuccessDto? success, BoardExternalAttemptDto? attempt,
            string state, string reason) => new(project.Branch, success, attempt, observed,
                state, reason, success is null ? null : Math.Max(0, (observed - success.AtUtc).TotalSeconds));

        var path = Path.Combine(project.RepositoryPath, ".last-fetch-status.json");
        var legacyPath = Path.Combine(project.RepositoryPath, ".last-fetch-ok");
        try
        {
            if (project.ExternalSyncSourceMode == "legacy-marker-only")
            {
                var legacy = await ReadEvidenceAsync(legacyPath, cancellationToken);
                if (legacy is null) return Result(null, null, "unknown", "EVIDENCE_MISSING");
                var success = ParseLegacy(legacy, observed);
                return Result(success, null, "unknown", "LEGACY_SUCCESS_ONLY");
            }
            if (project.ExternalSyncSourceMode != "fetch-status-v1")
                return Result(null, null, "unknown", "SOURCE_MODE_INVALID");
            var status = await ReadEvidenceAsync(path, cancellationToken);
            if (status is null) return Result(null, null, "unknown", "EVIDENCE_MISSING");
            var (lastSuccess, lastAttempt, attemptRef, attemptSha) = ParseStatus(status, observed);
            if (lastAttempt.Result == "error")
                return Result(lastSuccess, lastAttempt.Public, "stale", "FETCH_FAILED");
            if (lastSuccess is null || lastAttempt.AtUtc != lastSuccess.AtUtc
                || attemptRef != lastSuccess.Ref || attemptSha != lastSuccess.Sha)
                throw new InvalidDataException("Uncorrelated success evidence.");
            if (!string.Equals(lastSuccess.Ref, project.Branch, StringComparison.Ordinal))
                return Result(lastSuccess, lastAttempt.Public, "stale", "REF_MISMATCH");
            if (!string.Equals(lastSuccess.Sha, snapshotSha, StringComparison.OrdinalIgnoreCase))
                return Result(lastSuccess, lastAttempt.Public, "stale", "SNAPSHOT_MISMATCH");
            string localSha;
            try
            {
                localSha = await _git.ReadHeadAsync(project.RepositoryPath, project.Branch, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Result(lastSuccess, lastAttempt.Public, "unknown", "LOCAL_REF_UNREADABLE");
            }
            return string.Equals(localSha, lastSuccess.Sha, StringComparison.OrdinalIgnoreCase)
                ? Result(lastSuccess, lastAttempt.Public, "matched", "REF_AND_SNAPSHOT_MATCH")
                : Result(lastSuccess, lastAttempt.Public, "stale", "LOCAL_REF_MISMATCH");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (FileNotFoundException) { return Result(null, null, "unknown", "EVIDENCE_MISSING"); }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or FormatException or InvalidOperationException)
        {
            return Result(null, null, "unknown", "EVIDENCE_INVALID");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Result(null, null, "unknown", "EVIDENCE_UNREADABLE");
        }
    }

    private static async Task<byte[]?> ReadEvidenceAsync(string path, CancellationToken ct)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException)
        {
            // A dangling symlink is invalid evidence, not an absent new status file.
            if (new FileInfo(path).LinkTarget is not null) throw new InvalidDataException("Evidence symlink.");
            return null;
        }
        catch (DirectoryNotFoundException) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Evidence is not a regular file.");
        var info = new FileInfo(path);
        if (info.Length > MaxEvidenceBytes) throw new InvalidDataException("Oversized evidence.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var bytes = new byte[MaxEvidenceBytes + 1];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(count), ct);
            if (read == 0) break;
            count += read;
        }
        if (count > MaxEvidenceBytes) throw new InvalidDataException("Oversized evidence.");
        return bytes[..count];
    }

    private static (BoardExternalSuccessDto? Success, ParsedAttempt Attempt, string Ref, string? Sha)
        ParseStatus(byte[] bytes, DateTimeOffset observed)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        ExactObject(root, "schema", "lastSuccess", "lastAttempt");
        if (root.GetProperty("schema").GetString() != "fetch-status-v1") throw new InvalidDataException();
        BoardExternalSuccessDto? success = null;
        var successJson = root.GetProperty("lastSuccess");
        if (successJson.ValueKind != JsonValueKind.Null)
        {
            ExactObject(successJson, "ref", "sha", "atUtc");
            success = new BoardExternalSuccessDto(ReadRef(successJson.GetProperty("ref")),
                ReadSha(successJson.GetProperty("sha")), ReadDate(successJson.GetProperty("atUtc"), observed));
        }
        var attemptJson = root.GetProperty("lastAttempt");
        ExactObject(attemptJson, "atUtc", "result", "errorCode", "ref", "sha?");
        var date = ReadDate(attemptJson.GetProperty("atUtc"), observed);
        var result = attemptJson.GetProperty("result").GetString();
        if (result is not ("ok" or "error")) throw new InvalidDataException();
        var errorJson = attemptJson.GetProperty("errorCode");
        var error = errorJson.ValueKind == JsonValueKind.Null ? null : errorJson.GetString();
        if (result == "ok" ? error is not null : error is not ("fetch_failed" or "ref_missing" or "marker_write_failed"))
            throw new InvalidDataException();
        var reference = ReadRef(attemptJson.GetProperty("ref"));
        var sha = attemptJson.TryGetProperty("sha", out var shaJson) ? ReadSha(shaJson) : null;
        if (result == "ok" && sha is null) throw new InvalidDataException();
        if (success is not null && date < success.AtUtc) throw new InvalidDataException();
        return (success, new ParsedAttempt(date, result, new(date, result, error)), reference, sha);
    }

    private static BoardExternalSuccessDto ParseLegacy(byte[] bytes, DateTimeOffset observed)
    {
        var text = new System.Text.UTF8Encoding(false, true).GetString(bytes).TrimEnd('\r', '\n');
        var match = Regex.Match(text, @"\A(\S+) ref=([a-zA-Z0-9_./-]+) sha=([0-9a-fA-F]{40}) fetch_rc=0\z",
            RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidDataException();
        return new BoardExternalSuccessDto(match.Groups[2].Value, match.Groups[3].Value.ToLowerInvariant(),
            ReadDate(match.Groups[1].Value, observed));
    }

    private static void ExactObject(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        var allowed = fields.Select(field => field.TrimEnd('?')).ToHashSet(StringComparer.Ordinal);
        var required = fields.Where(field => !field.EndsWith("?", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!allowed.Contains(property.Name) || !names.Add(property.Name)) throw new InvalidDataException();
        if (!required.IsSubsetOf(names)) throw new InvalidDataException();
    }

    private static string ReadRef(JsonElement element)
    {
        var value = element.GetString();
        if (value is null || value.Length is < 1 or > 200
            || !Regex.IsMatch(value, @"\A[a-zA-Z0-9_./-]+\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException();
        return value;
    }

    private static string ReadSha(JsonElement element)
    {
        var value = element.GetString();
        if (value is null || !ShaPattern.IsMatch(value)) throw new InvalidDataException();
        return value.ToLowerInvariant();
    }

    private static DateTimeOffset ReadDate(JsonElement element, DateTimeOffset observed)
        => ReadDate(element.GetString() ?? throw new InvalidDataException(), observed);

    private static DateTimeOffset ReadDate(string value, DateTimeOffset observed)
    {
        if (!DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            || date.Offset != TimeSpan.Zero || date > observed)
            throw new InvalidDataException();
        return date;
    }

    private sealed record ParsedAttempt(DateTimeOffset AtUtc, string Result, BoardExternalAttemptDto Public);
}
