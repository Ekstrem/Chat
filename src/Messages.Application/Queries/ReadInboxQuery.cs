using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

/// <summary>Запрос ReadInbox: только адресованное роли и новее курсора (product, role).</summary>
public sealed record ReadInboxQuery(string Role, string? Product = null) : IRequest<InboxView>;
