using System.Text.RegularExpressions;

namespace Board.Api.Indexing;

/// <summary>Parses one explicitly selected manifest entry; never discovers cards.</summary>
public sealed class BoardCardParser
{
    private static readonly Regex Heading = new(@"\A# (?<id>[A-Za-z][A-Za-z0-9]*-[0-9]+)\s+[—–-]\s+(?<title>[^\r\n]+)\z", RegexOptions.CultureInvariant);
    private static readonly Regex Role = new(@"\A@[A-Za-z][A-Za-z0-9_-]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex FullSha = new(@"\A[0-9a-fA-F]{40}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ExactGuid = new(@"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Statuses = new(StringComparer.Ordinal)
    {
        "Идея", "На проработке", "ToDo", "В работе", "В паузе", "На проверке", "Закрыта", "Отклонена"
    };

    public BoardSourceCard Parse(string relativePath, string markdown, string? coordinatorRole,
        IReadOnlyCollection<string> knownRoles, IReadOnlyCollection<string> reviewerRoles,
        BoardVerdictCardOptions? verdictPolicy = null)
    {
        GitSnapshotReader.ValidatePath(relativePath);
        ArgumentNullException.ThrowIfNull(markdown);
        var lines = markdown.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var heading = Heading.Match(lines[0].TrimEnd());
        if (!heading.Success) throw new InvalidDataException($"Missing strict card ID/title heading in '{relativePath}'.");
        var id = heading.Groups["id"].Value;
        var title = heading.Groups["title"].Value.Trim();
        if (title.Length == 0) throw new InvalidDataException($"Empty card title in '{relativePath}'.");
        var filename = relativePath[(relativePath.LastIndexOf('/') + 1)..];
        if (!filename.EndsWith(".md", StringComparison.Ordinal)
            || !(filename == id + ".md" || filename.StartsWith(id + "-", StringComparison.Ordinal)))
            throw new InvalidDataException($"Card ID does not match filename in '{relativePath}'.");

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        // Only top-level front matter before the first section can define metadata.
        foreach (var raw in lines.Skip(1))
        {
            if (raw.StartsWith("## ", StringComparison.Ordinal)) break;
            var line = raw.Trim();
            // status_lint.STATUS_LINE допускает список `- **Статус:** ...`;
            // один Markdown-маркер одинаково снимается у всех полей карточки.
            if (line.StartsWith("-", StringComparison.Ordinal))
                line = line[1..].TrimStart();
            if (line.StartsWith("Статус:", StringComparison.Ordinal)
                || (line.StartsWith("**Статус", StringComparison.Ordinal)
                    && !line.StartsWith("**Статус:**", StringComparison.Ordinal)))
                throw new InvalidDataException($"Статус без канонической разметки в '{relativePath}'.");
            if (line.StartsWith("**", StringComparison.Ordinal))
            {
                var end = line.IndexOf("**", 2, StringComparison.Ordinal);
                if (end > 2)
                {
                    var fieldName = line[2..end].TrimEnd(':');
                    var remainder = line[(end + 2)..];
                    if (remainder.StartsWith(":", StringComparison.Ordinal)) remainder = remainder[1..];
                    line = fieldName + ":" + remainder;
                }
            }
            var colon = line.IndexOf(':');
            if (colon < 1) continue;
            var key = line[..colon];
            if (key is not ("Статус" or "Исполнитель" or "Вердикт" or "Прорабатывает" or "Проверяет" or "Пауза" or "Разблокирует" or "Сдача" or "Сдача вердикта" or "messageId")) continue;
            if (!fields.TryAdd(key, line[(colon + 1)..].Trim()))
                throw new InvalidDataException($"Duplicate {key} in '{relativePath}'.");
        }
        if (!fields.TryGetValue("Статус", out var status) || !Statuses.Contains(status))
            throw new InvalidDataException($"Missing or unsupported exact status in '{relativePath}'.");

        string? nextAction = null, nextRole = null, diagnostic = null;
        BoardVerdictLink? link = null;
        string? submissionSha = null;
        var blockReason = fields.GetValueOrDefault("Пауза");
        var unblock = fields.GetValueOrDefault("Разблокирует");
        switch (status)
        {
            case "Идея":
                nextAction = "Решить о проработке";
                nextRole = VerifiedRole(coordinatorRole, knownRoles);
                if (nextRole is null) diagnostic = "Не задана роль координатора.";
                break;
            case "На проработке":
                nextAction = "Подготовить решение";
                nextRole = FieldRole(fields, "Прорабатывает", knownRoles);
                if (nextRole is null) diagnostic = "Не указана явная роль Прорабатывает.";
                break;
            case "ToDo":
                nextAction = "Доступна к взятию";
                break;
            case "В работе":
                nextAction = "Исполнить";
                nextRole = FieldRole(fields, "Исполнитель", knownRoles);
                if (nextRole is null) diagnostic = "Не указан явный Исполнитель.";
                break;
            case "В паузе":
                nextAction = "Разблокировать";
                nextRole = VerifiedRole(unblock, knownRoles);
                if (string.IsNullOrWhiteSpace(blockReason) || string.IsNullOrWhiteSpace(unblock))
                    diagnostic = "Не указаны причина паузы и/или условие разблокирования.";
                else if (nextRole is null) diagnostic = "Нет явной единственной роли разблокирования (возможна внешняя зависимость).";
                break;
            case "На проверке":
                var verdict = fields.GetValueOrDefault("Вердикт");
                if (verdict is null && fields.Keys.Any(key => key is "Сдача вердикта" or "messageId"))
                    diagnostic = "Доказательство без поля Вердикт; адресат не определён.";
                else if (verdict is null)
                {
                    var submission = fields.GetValueOrDefault("Сдача");
                    if (verdictPolicy is not null)
                    {
                        if (submission is null || !FullSha.IsMatch(submission))
                        {
                            diagnostic = "Для проверки пилотной сдачи требуется полный 40-значный SHA git commit.";
                            break;
                        }
                        submissionSha = submission.ToLowerInvariant();
                    }
                    nextAction = "Проверить";
                    var requestedReviewer = FieldRole(fields, "Проверяет", knownRoles);
                    var requestedExecutor = FieldRole(fields, "Исполнитель", knownRoles);
                    nextRole = verdictPolicy is not null
                        ? requestedReviewer == verdictPolicy.ReviewerRole
                          && requestedExecutor == verdictPolicy.ExecutorRole
                          && requestedReviewer != requestedExecutor ? requestedReviewer : null
                        : requestedReviewer is not null && reviewerRoles.Contains(requestedReviewer, StringComparer.Ordinal)
                            ? requestedReviewer : null;
                    if (nextRole is null)
                    {
                        nextAction = null;
                        diagnostic = verdictPolicy is null
                            ? "Не указана роль Проверяет с явным проектным допуском к ревью."
                            : "Нужны явные независимые Проверяет и Исполнитель с допуском только к этой сдаче.";
                    }
                }
                else if (verdict is "доработка" or "принято")
                {
                    diagnostic = "Нет валидного доказательства вердикта по текущей сдаче.";
                    var submission = fields.GetValueOrDefault("Сдача");
                    var verdictSubmission = fields.GetValueOrDefault("Сдача вердикта");
                    var messageId = fields.GetValueOrDefault("messageId");
                    var reviewer = FieldRole(fields, "Проверяет", knownRoles);
                    var executor = FieldRole(fields, "Исполнитель", knownRoles);
                    if (verdictPolicy is not null && submission is not null && FullSha.IsMatch(submission)
                        && string.Equals(submission, verdictSubmission, StringComparison.OrdinalIgnoreCase)
                        && messageId is not null && ExactGuid.IsMatch(messageId)
                        && Guid.TryParseExact(messageId, "D", out var parsedId) && parsedId != Guid.Empty
                        && reviewer is not null && executor is not null && reviewer != executor
                        && reviewer == verdictPolicy.ReviewerRole && executor == verdictPolicy.ExecutorRole)
                    {
                        link = new BoardVerdictLink(parsedId, submission.ToLowerInvariant(), verdict, reviewer, executor);
                        diagnostic = null;
                        nextAction = null;
                    }
                }
                else diagnostic = "Неизвестный вердикт; адресат не определён.";
                break;
        }
        return new BoardSourceCard(id, title, status, relativePath, nextAction, nextRole,
            string.IsNullOrWhiteSpace(blockReason) ? null : blockReason,
            string.IsNullOrWhiteSpace(unblock) ? null : unblock, diagnostic, link, submissionSha);
    }

    private static string? FieldRole(Dictionary<string, string> fields, string name,
        IReadOnlyCollection<string> knownRoles) =>
        VerifiedRole(fields.GetValueOrDefault(name), knownRoles);

    private static string? VerifiedRole(string? value, IReadOnlyCollection<string> knownRoles) =>
        value is not null && Role.IsMatch(value) && knownRoles.Contains(value, StringComparer.Ordinal)
            ? value : null;
}
