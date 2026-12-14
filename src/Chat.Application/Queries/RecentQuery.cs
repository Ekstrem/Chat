using Chat.Domain;
using Chat.InternalContracts;
using Chat.InternalContracts.Views;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Запрос Recent: сводка «что нового» после указанной метки.</summary>
public sealed record RecentQuery(long Since, int Limit = 200, string? Product = null) : IRequest<SummaryView>;
