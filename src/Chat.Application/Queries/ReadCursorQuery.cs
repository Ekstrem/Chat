using Chat.Domain;
using Chat.InternalContracts;
using Chat.InternalContracts.Views;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Messages.ReadCursor: только чтение MV last_read, без выборки сообщений и записи.</summary>
public sealed record ReadCursorQuery(string Role, string Product) : IRequest<ReadCursorView>;
