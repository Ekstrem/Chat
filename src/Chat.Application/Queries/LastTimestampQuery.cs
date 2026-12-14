using Chat.Domain;
using Chat.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Запрос LastTimestamp: последняя метка чата (монотонность, производная MAX).</summary>
public sealed record LastTimestampQuery : IRequest<long>;
