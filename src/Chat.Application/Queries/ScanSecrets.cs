using System.Text.RegularExpressions;
using Chat.Domain;
using Chat.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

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

    private static readonly Regex SshPrivateKey = new(
        @"-----BEGIN (OPENSSH|RSA|DSA|EC|PGP) PRIVATE KEY-----",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AwsAccessKey = new(
        @"\bAKIA[0-9A-Z]{16}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // JWT: сегменты ≥1 (base64url может быть очень коротким)
    private static readonly Regex JwtToken = new(
        @"\beyJ[A-Za-z0-9_-]{1,}\.[A-Za-z0-9_-]{1,}\.[A-Za-z0-9_-]{1,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Ключевые слова: = или : с непустым значением.
    // Значение: кавычки или до первого пробела, за которым идёт ' and '/' then '/';'/конец строки.
    // Это предотвращает over-mask контекста ("password=Short1 then deploy finished").
    private static readonly Regex KeywordSecret = new(
        @"(?<![A-Za-z])(token|password|passwd|secret|api_key|apikey|api\.key)""?\s*[=:]\s*(?:""[^""]*""|[^;\s]+(?:\s+(?!\s*(?:and|then)\b)[^;\s]+)*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex BearerToken = new(
        @"\bBearer\s+[A-Za-z0-9_\-\.]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ConnectionString = new(
        @"(postgres|mongodb\+srv)://[^\s]+:[^\s]+@|Password\s*[=:]\s*[^\s;]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly IQueryableReadRepository<IChat, MessageReadModel> _messages;

    public ScanSecretsHandler(IQueryableReadRepository<IChat, MessageReadModel> messages) => _messages = messages;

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

            CheckPattern(text, GitHubToken, "format.ghp", "high", "ротировать GitHub-токен", row, findings);
            CheckPattern(text, SshPrivateKey, "format.ssh_key", "high", "ротировать приватный ключ", row, findings);
            CheckPattern(text, AwsAccessKey, "format.aws", "high", "ротировать AWS access key", row, findings);
            CheckPattern(text, JwtToken, "format.jwt", "high", "ротировать JWT-токен", row, findings);
            CheckPattern(text, KeywordSecret, "keyword.secret", "medium", "проверить и ротировать секрет", row, findings);
            CheckPattern(text, BearerToken, "keyword.bearer", "medium", "проверить и ротировать Bearer-токен", row, findings);
            CheckPattern(text, ConnectionString, "format.connection_string", "medium", "ротировать учётные данные подключения", row, findings);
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

    private static void CheckPattern(
        string text, Regex pattern, string patternId, string severity, string action,
        MessageReadModel row, List<SecretFinding> findings)
    {
        // Собираем все совпадения заранее — для маскирования ВСЕХ значений в каждом excerpt.
        var matches = pattern.Matches(text).Where(m => m.Success).ToList();
        if (matches.Count == 0) return;

        foreach (var match in matches)
        {
            var matchStart = match.Index;
            var matchEnd = match.Index + match.Length;
            var matchText = match.Value;

            var valueStart = matchStart;

            if (patternId.StartsWith("keyword", StringComparison.Ordinal) ||
                patternId.StartsWith("format.connection_string", StringComparison.Ordinal))
            {
                var separatorIndex = matchText.IndexOfAny(new[] { '=', ':' });
                if (separatorIndex >= 0)
                {
                    valueStart = matchStart + separatorIndex + 1;
                    while (valueStart < matchEnd && char.IsWhiteSpace(text[valueStart])) valueStart++;
                }
            }

            // Контекст: 20 символов до match, 20 после matchEnd
            var contextStart = Math.Max(0, matchStart - 20);
            var contextEnd = Math.Min(text.Length, matchEnd + 20);

            // Маскируем ВСЕ значения всех совпадений данного паттерна в окне excerpt.
            // Идём с конца (reverse), чтобы позиции не сдвигались после замены.
            var excerpt = text.Substring(contextStart, contextEnd - contextStart);
            for (var mi = matches.Count - 1; mi >= 0; mi--)
            {
                var m = matches[mi];
                var mStart = m.Index;
                var mEnd = m.Index + m.Length;

                var vStart = mStart;
                if (patternId.StartsWith("keyword", StringComparison.Ordinal) ||
                    patternId.StartsWith("format.connection_string", StringComparison.Ordinal))
                {
                    var sepIdx = m.Value.IndexOfAny(new[] { '=', ':' });
                    if (sepIdx >= 0)
                    {
                        vStart = mStart + sepIdx + 1;
                        while (vStart < mEnd && char.IsWhiteSpace(text[vStart])) vStart++;
                    }
                }

                var relVStart = Math.Max(0, vStart - contextStart);
                var relVEnd = Math.Min(excerpt.Length, mEnd - contextStart);
                if (relVStart < relVEnd && relVStart < excerpt.Length)
                {
                    var before = excerpt.Substring(0, relVStart);
                    var after = relVEnd < excerpt.Length ? excerpt.Substring(relVEnd) : string.Empty;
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
    public List<string> To { get; set; } = new();
    public string PatternId { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public string Excerpt { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
}
