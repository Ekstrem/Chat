using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Board.Api.Queries;

/// <summary>Подписанный непрозрачный курсор привязан к поколению, продукту и субъекту.</summary>
public sealed class BoardCursorCodec
{
    private readonly byte[] _key;

    public BoardCursorCodec(IConfiguration configuration)
        => _key = Encoding.UTF8.GetBytes(configuration["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("JWT signing key required"));

    public string Encode(long generation, string product, string subject, string filter, string cardId)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new CursorPayload(
            generation, product, subject, filter, cardId));
        var signature = HMACSHA256.HashData(_key, payload);
        return WebEncoders.Base64UrlEncode(payload) + "." + WebEncoders.Base64UrlEncode(signature);
    }

    public CursorPayload Decode(string cursor)
    {
        var parts = cursor.Split('.');
        if (parts.Length != 2 || parts[0].Length > 4096 || parts[1].Length > 100)
            throw new ArgumentException("Некорректный cursor", nameof(cursor));
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(parts[0]);
            var mac = WebEncoders.Base64UrlDecode(parts[1]);
            if (!CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(_key, bytes)))
                throw new ArgumentException("Некорректный cursor", nameof(cursor));
            var decoded = JsonSerializer.Deserialize<CursorPayload>(bytes);
            return decoded is not null && !string.IsNullOrWhiteSpace(decoded.CardId)
                ? decoded
                : throw new ArgumentException("Некорректный cursor", nameof(cursor));
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Некорректный cursor", nameof(cursor), exception);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("Некорректный cursor", nameof(cursor), exception);
        }
    }
}
