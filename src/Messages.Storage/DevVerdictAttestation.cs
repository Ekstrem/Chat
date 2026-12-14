using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using Messages.Domain;
using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;

namespace Messages.Storage;

/// <summary>Development-only origin evidence stored atomically in the original EventStore row.</summary>
public static class DevVerdictAttestation
{
    private const string Prefix = "|dev-verdict-v1|";
    private static readonly Regex TextPattern = new(@"\ADO-164; сдача=([0-9a-f]{40}); вердикт=(принято|доработка)\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex RolePattern = new(@"\A@[A-Za-z0-9_-]{1,32}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsVerdict(string? text) => text is not null && TextPattern.IsMatch(text);

    // This proof is created ONLY by the JWT-validated API boundary, never from request parameters.
    // The writer recomputes the fingerprint from the actual event VOs before signing the durable row.
    public static string? CreateProof(Guid correlation, string product, string role, string to,
        string text, Guid[]? attachments, Guid? replyTo, Dictionary<string, string>? fields, string key)
    {
        if (correlation == Guid.Empty || product != "Chat" || role != "@AR" || to != "@DO" ||
            !IsVerdict(text) || attachments is { Length: > 0 } ||
            replyTo is not null || fields is { Count: > 0 } || string.IsNullOrEmpty(key)) return null;
        var worker = to;
        var digest = Digest(Encoding.UTF8.GetBytes(string.Join('\n', "Chat", role, worker, text)));
        var proof = Mac(key, string.Join('|', "proof-v1", correlation.ToString("N"), role, worker, digest));
        var marker = $"{role}{Prefix}{worker}|{digest}|{proof}";
        return marker.Length <= 256 ? marker : null;
    }

    public static void Sign(IDomainEvent<IMessages> domainEvent, DomainEventEntry entry,
        IValueObjectSerializer serializer, string key)
    {
        if (domainEvent.Command.CommandName != "SendMessage") return;
        var parts = domainEvent.Command.SubjectName.Split(Prefix, 2, StringSplitOptions.None);
        if (parts.Length != 2 || !RolePattern.IsMatch(parts[0])) return;
        var proofParts = parts[1].Split('|');
        if (proofParts.Length != 3 || !RolePattern.IsMatch(proofParts[0])) return;
        var role = parts[0];
        var worker = proofParts[0];
        entry.SubjectName = role; // Never persist the transient pre-auth proof.
        if (string.IsNullOrEmpty(key)) return;
        var vo = serializer.Deserialize(entry.ChangedValueObjectsJson);
        if (!vo.TryGetValue("Root", out var rootValue) || rootValue is not IMessageRoot root ||
            !vo.TryGetValue("Text", out var textValue) || textValue is not IMessageText text ||
            !vo.TryGetValue("To", out var toValue) || toValue is not IAddressee addressee ||
            root.Product != "Chat" || root.Role != role || entry.CorrelationToken == Guid.Empty ||
            entry.Id == Guid.Empty || entry.CommandName != "SendMessage" ||
            entry.Result is not ("Success" or "WithWarnings") ||
            addressee.Items.Count != 1 || addressee.Items[0].Product != "Chat" ||
            addressee.Items[0].Role != worker || !IsVerdict(text.Value) ||
            (vo.TryGetValue("Attachments", out var att) && att is not IAttachmentList { Items.Count: 0 }) ||
            (vo.TryGetValue("Reply", out var reply) && reply is not MessageReply { To: null }) ||
            (vo.TryGetValue("ExtendedFields", out var ext) && ext is not IExtendedFields { Items.Count: 0 })) return;
        var digest = Digest(Encoding.UTF8.GetBytes(string.Join('\n', "Chat", role, worker, text.Value)));
        if (!SafeEquals(digest, proofParts[1]) ||
            !SafeEquals(Mac(key, string.Join('|', "proof-v1", entry.CorrelationToken.ToString("N"), role, worker, digest)), proofParts[2])) return;
        var mac = Mac(key, Signable(entry, role, worker));
        entry.SubjectName = $"{role}{Prefix}{worker}|{mac}";
    }

    public static bool Verify(DomainEventEntry entry, IValueObjectSerializer serializer, string key,
        string product, string cardId, string sha, string verdict, string reviewer, string worker)
    {
        if (string.IsNullOrEmpty(key) || product != "Chat" || cardId != "DO-164" ||
            !Regex.IsMatch(sha, "\\A[0-9a-f]{40}\\z", RegexOptions.CultureInvariant) ||
            verdict is not ("принято" or "доработка") || entry.Result is not ("Success" or "WithWarnings") ||
            reviewer != "@AR" || worker != "@DO" || reviewer == worker ||
            entry.CommandName != "SendMessage" || entry.Id == Guid.Empty ||
            entry.CorrelationToken == Guid.Empty || entry.BoundedContext != "IMessages") return false;
        var expected = $"{reviewer}{Prefix}{worker}|";
        if (!entry.SubjectName.StartsWith(expected, StringComparison.Ordinal)) return false;
        var signature = entry.SubjectName[expected.Length..];
        if (signature.Length != 64) return false;
        try
        {
            if (!SafeEquals(signature, Mac(key, Signable(entry, reviewer, worker)))) return false;
            var vo = serializer.Deserialize(entry.ChangedValueObjectsJson);
            return vo.TryGetValue("Root", out var rootValue) && rootValue is IMessageRoot root &&
                   root.Product == "Chat" && root.Role == reviewer &&
                   vo.TryGetValue("Text", out var textValue) && textValue is IMessageText text &&
                   text.Value == $"DO-164; сдача={sha}; вердикт={verdict}" &&
                   vo.TryGetValue("To", out var toValue) && toValue is IAddressee recipients &&
                   recipients.Items.Count == 1 && recipients.Items[0].Product == "Chat" &&
                   recipients.Items[0].Role == worker &&
                   (!vo.TryGetValue("Attachments", out var attachments) || attachments is IAttachmentList { Items.Count: 0 }) &&
                   (!vo.TryGetValue("Reply", out var reply) || reply is MessageReply { To: null }) &&
                   (!vo.TryGetValue("ExtendedFields", out var ext) || ext is IExtendedFields { Items.Count: 0 });
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Signable(DomainEventEntry entry, string role, string worker)
        => string.Join('\n', "dev-verdict-v1", "agent", "Chat", role, worker,
            entry.Id.ToString("N"), entry.CorrelationToken.ToString("N"), entry.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            entry.BoundedContext, entry.CommandName, entry.Result ?? string.Empty, CanonicalJson(entry.ChangedValueObjectsJson));

    // PostgreSQL jsonb normalizes property order on write; canonicalize both sides identically.
    private static string CanonicalJson(string? json)
    {
        using var source = JsonDocument.Parse(json ?? "null");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) WriteCanonical(writer, source.RootElement);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                writer.WritePropertyName(property.Name);
                WriteCanonical(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) WriteCanonical(writer, item);
            writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }

    private static string Mac(string key, string value)
        => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static bool SafeEquals(string left, string right)
    {
        if (left.Length != right.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
    }
}
