namespace Chat.InternalContracts.Views;

/// <summary>Только маркер прочитанного (product, role); null — роль ещё не читала.</summary>
public sealed class ReadCursorView
{
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public long? LastReadAt { get; set; }
}
