namespace Board.Api;

/// <summary>Только доверенная конфигурация сервиса вне индексируемого git-дерева.</summary>
public sealed class BoardOptions
{
    public Dictionary<string, BoardProjectOptions> Projects { get; set; } = new(StringComparer.Ordinal);
    public int PollSeconds { get; set; } = 30;
    public int MaxAgeSeconds { get; set; } = 120;
    public string ParserVersion { get; set; } = "board-card-v1";
    public string NextActionVersion { get; set; } = "board-next-v1";
}
