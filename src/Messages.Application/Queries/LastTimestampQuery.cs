using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

/// <summary>Запрос LastTimestamp: последняя метка чата (монотонность, производная MAX).</summary>
public sealed record LastTimestampQuery : IRequest<long>;
