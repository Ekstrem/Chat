namespace Board.Api.Storage;

/// <summary>Только опубликованное поколение; SHA отдельно от хеша конфигурации правил.</summary>
public sealed class BoardGeneration
{
    public string Product { get; set; } = string.Empty;
    public long Generation { get; set; }
    public string CommitSha { get; set; } = string.Empty;
    public string RulesVersion { get; set; } = string.Empty;
    public long RulesEpoch { get; set; }
    public DateTimeOffset PublishedAt { get; set; }
}
