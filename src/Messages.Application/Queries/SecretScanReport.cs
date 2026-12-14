using System.Text.RegularExpressions;
using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

/// <summary>Отчёт пост-скана секретов.</summary>
public sealed class SecretScanReport
{
    public long ScannedAt { get; set; }
    public int ScannedCount { get; set; }
    public ScanRange Range { get; set; } = new();
    public List<SecretFinding> Findings { get; set; } = new();
    public bool Incomplete { get; set; }
}
