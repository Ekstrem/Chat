namespace Board.Api;

/// <summary>Trusted per-project verification transport; token must be supplied outside Git.</summary>
public sealed class BoardVerdictOptions
{
    public string? Endpoint { get; set; }
    public string? ServiceToken { get; set; }
    public Dictionary<string, BoardVerdictCardOptions> Cards { get; set; } = new(StringComparer.Ordinal);
}
