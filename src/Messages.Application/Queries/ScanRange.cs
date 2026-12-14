using System.Text.RegularExpressions;
using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

public sealed class ScanRange
{
    public long? Since { get; set; }
    public string? Product { get; set; }
    public string? Role { get; set; }
}
