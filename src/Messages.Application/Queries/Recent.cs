using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

/// <summary>Запрос Recent: сводка «что нового» после указанной метки.</summary>
public sealed record RecentQuery(long Since, int Limit = 200, string? Product = null) : IRequest<SummaryView>;

/// <summary>Обработчик Recent: читает только Read Store (MV messages).</summary>
public sealed class RecentHandler : IQueryHandler, IRequestHandler<RecentQuery, SummaryView>
{
    private readonly IQueryableReadRepository<IMessages, MessageReadModel> _messages;

    public RecentHandler(IQueryableReadRepository<IMessages, MessageReadModel> messages) => _messages = messages;

    public Task<SummaryView> Handle(RecentQuery request, CancellationToken cancellationToken)
    {
        var query = _messages.GetQueryable()
            .Where(row => row.Timestamp > request.Since);

        if (!string.IsNullOrWhiteSpace(request.Product))
        {
            query = query.Where(row => row.Product == request.Product);
        }

        var rows = query
            .OrderByDescending(row => row.Timestamp)
            .Take(request.Limit <= 0 ? 200 : request.Limit)
            .ToList();
        // Пагинация recent — последние N (свежие), а не первые N (хвост истории).
        // Возвращаем в хронологическом порядке для удобства чтения.
        rows.Reverse();

        var view = new SummaryView
        {
            Since = request.Since,
            Product = request.Product,
            Messages = rows.Select(row => new SummaryItemView
            {
                MessageId = row.Id,
                Product = row.Product,
                From = row.Role,
                To = row.To,
                Timestamp = row.Timestamp,
                Text = row.Text
            }).ToList()
        };

        return Task.FromResult(view);
    }
}