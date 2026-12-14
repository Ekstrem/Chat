namespace Board.Api.Queries;

public sealed record BoardItemDto(BoardSnapshotDto Snapshot, BoardCardDto Item);
