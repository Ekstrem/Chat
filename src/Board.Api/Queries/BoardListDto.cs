namespace Board.Api.Queries;

public sealed record BoardListDto(
    BoardSnapshotDto Snapshot, IReadOnlyList<BoardCardDto> Items,
    int Total, string? NextCursor);
