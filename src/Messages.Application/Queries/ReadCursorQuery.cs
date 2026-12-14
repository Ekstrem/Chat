using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

/// <summary>Messages.ReadCursor: только чтение MV last_read, без выборки сообщений и записи.</summary>
public sealed record ReadCursorQuery(string Role, string Product) : IRequest<ReadCursorView>;
