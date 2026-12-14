using Board.Api.Storage;

namespace Board.Api.Queries;

public sealed record BoardCardDto(
    string CardId, string Title, string Status, string SourcePath,
    string? NextAction, string? NextRole, string? BlockReason,
    string? UnblockCondition, string? Diagnostic)
{
    public static BoardCardDto FromRow(BoardCard row) => new(
        row.CardId, row.Title, row.Status, row.SourcePath,
        row.NextAction, row.NextRole, row.BlockReason,
        row.UnblockCondition, row.Diagnostic);
}
