using System.Text.RegularExpressions;
using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

/// <summary>Запрос ScanSecrets: пост-скан ленты на утёкшие секреты.</summary>
public sealed record ScanSecretsQuery(
    string? Product = null,
    long? Since = null,
    string? Role = null,
    int Limit = 1000) : IRequest<SecretScanReport>;

/// <summary>Обработчик ScanSecrets: читает ReadModel, не двигает курсор, маскирует значения.</summary>
public sealed class ScanSecretsHandler : IQueryHandler, IRequestHandler<ScanSecretsQuery, SecretScanReport>
{
    private static readonly Regex GitHubToken = new(
        @"\bghp_[A-Za-z0-9]{36,}\b|\bgithub_pat_[A-Za-z0-9_]{22,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // SSH: заголовок + тело до закрывающего маркера (или до конца текста).
    // Это закрывает LEAK тела ключа: раньше матчился только заголовок.
    private static readonly Regex SshPrivateKey = new(
        @"-----BEGIN (OPENSSH|RSA|DSA|EC|PGP) PRIVATE KEY-----[\s\S]*?(?:-----END (?:OPENSSH|RSA|DSA|EC|PGP) PRIVATE KEY-----|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Base64-блок ≥64 символов (тело PEM без заголовка).
    // Блоки короче 64 намеренно пропускаются: короткий base64 неотличим от обычного текста.
    // Явные границы: + / = внутри блока валидны, \b их разрывал.
    // Чисто-hex (sha256/md5) исключается кодом, чтобы не отбрасывать base64 с hex-префиксом.
    private static readonly Regex Base64Block = new(
        @"(?<![A-Za-z0-9+/=])[A-Za-z0-9+/]{64,}={0,2}(?![A-Za-z0-9+/=])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AwsAccessKey = new(
        @"\bAKIA[0-9A-Z]{16}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex JwtToken = new(
        @"\beyJ[A-Za-z0-9_-]{1,}\.[A-Za-z0-9_-]{1,}\.[A-Za-z0-9_-]{1,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeywordSecret = new(
        @"(?<![A-Za-z])(token|password|passwd|secret|api_key|apikey|api\.key)""?\s*[=:]\s*(?:""[^""]*""|[^;\s]+(?:\s+(?!\s*(?:and|then)\b)[^;\s]+)*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex BearerToken = new(
        @"\bBearer\s+[A-Za-z0-9_\-\.]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ConnectionString: только URI-ветка (postgres://..., mongodb+srv://...).
    // Password= убран — остаётся только в KeywordSecret, чтобы не было двойного матча.
    private static readonly Regex ConnectionString = new(
        @"(postgres|mongodb\+srv)://[^\s]+:[^\s]+@",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly IQueryableReadRepository<IMessages, MessageReadModel> _messages;

    public ScanSecretsHandler(IQueryableReadRepository<IMessages, MessageReadModel> messages) => _messages = messages;

    public Task<SecretScanReport> Handle(ScanSecretsQuery request, CancellationToken cancellationToken)
    {
        var query = _messages.GetQueryable();

        if (!string.IsNullOrWhiteSpace(request.Product))
            query = query.Where(row => row.Product == request.Product);

        if (request.Since.HasValue)
            query = query.Where(row => row.Timestamp > request.Since.Value);

        if (!string.IsNullOrWhiteSpace(request.Role))
            query = query.Where(row => row.Role == request.Role);

        var limit = request.Limit <= 0 ? 1000 : request.Limit;
        var rows = query.OrderBy(row => row.Timestamp).Take(limit + 1).ToList();
        var incomplete = rows.Count > limit;
        if (incomplete) rows = rows.Take(limit).ToList();

        var findings = new List<SecretFinding>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Text)) continue;
            var text = row.Text;

            // Собираем ВСЕ позиции значений ВСЕХ паттернов в общий список.
            // Это закрывает кросс-паттерновые утечки: password=... and ghp_...
            var allValueRanges = CollectAllValueRanges(text);

            CheckPattern(text, GitHubToken, "format.ghp", "high", "ротировать GitHub-токен", row, findings, allValueRanges);
            CheckPattern(text, SshPrivateKey, "format.ssh_key", "high", "ротировать приватный ключ", row, findings, allValueRanges);
            CheckPattern(text, AwsAccessKey, "format.aws", "high", "ротировать AWS access key", row, findings, allValueRanges);
            CheckPattern(text, JwtToken, "format.jwt", "high", "ротировать JWT-токен", row, findings, allValueRanges);
            CheckPattern(text, KeywordSecret, "keyword.secret", "medium", "проверить и ротировать секрет", row, findings, allValueRanges);
            CheckPattern(text, BearerToken, "keyword.bearer", "medium", "проверить и ротировать Bearer-токен", row, findings, allValueRanges);
            CheckPattern(text, ConnectionString, "format.connection_string", "medium", "ротировать учётные данные подключения", row, findings, allValueRanges);
            CheckPattern(text, Base64Block, "format.base64", "high", "проверить: возможно тело приватного ключа", row, findings, allValueRanges);
        }

        return Task.FromResult(new SecretScanReport
        {
            ScannedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ScannedCount = rows.Count,
            Range = new ScanRange
            {
                Since = request.Since,
                Product = request.Product,
                Role = request.Role
            },
            Findings = findings,
            Incomplete = incomplete
        });
    }

    /// <summary>Собрать (start, end) всех значений всех паттернов.</summary>
    private static List<(int Start, int End)> CollectAllValueRanges(string text)
    {
        var ranges = new List<(int Start, int End)>();

        void AddMatches(Regex pattern, bool isKeyword, bool excludeHex = false)
        {
            foreach (Match m in pattern.Matches(text))
            {
                if (!m.Success || (excludeHex && IsHexOnly(m.Value))) continue;
                var start = m.Index;
                var end = m.Index + m.Length;
                if (isKeyword)
                {
                    var sepIdx = m.Value.IndexOfAny(new[] { '=', ':' });
                    if (sepIdx >= 0)
                    {
                        start = m.Index + sepIdx + 1;
                        while (start < end && char.IsWhiteSpace(text[start])) start++;
                    }
                }
                ranges.Add((start, end));
            }
        }

        AddMatches(GitHubToken, false);
        AddMatches(SshPrivateKey, false);
        AddMatches(AwsAccessKey, false);
        AddMatches(JwtToken, false);
        AddMatches(KeywordSecret, true);
        AddMatches(BearerToken, false);
        AddMatches(ConnectionString, false);
        AddMatches(Base64Block, false, excludeHex: true);

        return ranges;
    }

    private static bool IsHexOnly(string value)
        => value.TrimEnd('=').All(Uri.IsHexDigit);

    private static void CheckPattern(
        string text, Regex pattern, string patternId, string severity, string action,
        MessageReadModel row, List<SecretFinding> findings,
        List<(int Start, int End)> allValueRanges)
    {
        var matches = pattern.Matches(text)
            .Where(m => m.Success && (patternId != "format.base64" || !IsHexOnly(m.Value)))
            .ToList();
        if (matches.Count == 0) return;

        foreach (var match in matches)
        {
            var matchStart = match.Index;
            var matchEnd = match.Index + match.Length;

            // Контекст: 20 символов до match, 20 после matchEnd
            var contextStart = Math.Max(0, matchStart - 20);
            var contextEnd = Math.Min(text.Length, matchEnd + 20);

            // Маскируем ВСЕ значения ВСЕХ паттернов, пересекающиеся с окном excerpt.
            // Идём с конца (reverse), чтобы позиции не сдвигались после замены.
            var excerpt = text.Substring(contextStart, contextEnd - contextStart);

            var overlapping = allValueRanges
                .Where(r => r.Start < contextEnd && r.End > contextStart)
                .OrderByDescending(r => r.Start)
                .ToList();

            foreach (var (vStart, vEnd) in overlapping)
            {
                var relStart = Math.Max(0, vStart - contextStart);
                var relEnd = Math.Min(excerpt.Length, vEnd - contextStart);
                if (relStart < relEnd && relStart < excerpt.Length)
                {
                    var before = excerpt.Substring(0, relStart);
                    var after = relEnd < excerpt.Length ? excerpt.Substring(relEnd) : string.Empty;
                    excerpt = before + "••••" + after;
                }
            }

            findings.Add(new SecretFinding
            {
                MessageId = row.Id,
                Timestamp = row.Timestamp,
                Product = row.Product,
                From = row.Role,
                To = row.To,
                PatternId = patternId,
                Severity = severity,
                Excerpt = excerpt,
                Action = action
            });
        }
    }
}

/// <summary>Отчёт пост-скана секретов.</summary>
public sealed class SecretScanReport
{
    public long ScannedAt { get; set; }
    public int ScannedCount { get; set; }
    public ScanRange Range { get; set; } = new();
    public List<SecretFinding> Findings { get; set; } = new();
    public bool Incomplete { get; set; }
}

public sealed class ScanRange
{
    public long? Since { get; set; }
    public string? Product { get; set; }
    public string? Role { get; set; }
}

public sealed class SecretFinding
{
    public Guid MessageId { get; set; }
    public long Timestamp { get; set; }
    public string Product { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public List<AddresseeView> To { get; set; } = new();
    public string PatternId { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public string Excerpt { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
}
