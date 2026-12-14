namespace Board.Api.Storage;

/// <summary>Строка неизменяемого поколения; не хранит токен, сессию или переписку.</summary>
public sealed class BoardCard
{
    public string Product { get; set; } = string.Empty;
    public long Generation { get; set; }
    public string CardId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string? NextAction { get; set; }
    public string? NextRole { get; set; }
    public string? BlockReason { get; set; }
    public string? UnblockCondition { get; set; }
    public string? Diagnostic { get; set; }
}
