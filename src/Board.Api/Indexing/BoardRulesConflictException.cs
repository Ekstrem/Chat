namespace Board.Api.Indexing;

/// <summary>Один rulesEpoch не может описывать две версии правил проекта.</summary>
public sealed class BoardRulesConflictException : Exception
{
    public BoardRulesConflictException(string product)
        : base($"Board rulesEpoch reused for different rules in product {product}") { }
}
