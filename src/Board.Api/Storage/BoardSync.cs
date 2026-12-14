namespace Board.Api.Storage;

/// <summary>Указатель активной завершённой публикации; null = снимок ещё не построен.</summary>
public sealed class BoardSync
{
    public string Product { get; set; } = string.Empty;
    public long? ActiveGeneration { get; set; }
    public long? MaxPublishedEpoch { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public DateTimeOffset? LastSuccessfulCheckAt { get; set; }
    public string LastAttemptResult { get; set; } = "unbuilt";
}
