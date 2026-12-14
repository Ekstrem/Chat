using System.Text.RegularExpressions;
using Chat.Domain;
using Chat.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

public sealed class SecretFinding
{
    public Guid MessageId { get; set; }
    public long Timestamp { get; set; }
    public string Product { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public List<AddresseeView> To { get; set; } = new();
    public string PatternId { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public string Excerpt { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
}
