using Chat.Domain;
using Chat.InternalContracts;
using Chat.InternalContracts.Views;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Запрос ReadInbox: только адресованное роли и новее курсора (product, role).</summary>
public sealed record ReadInboxQuery(string Role, string? Product = null) : IRequest<InboxView>;

/// <summary>Читает Read Store и продвигает только курсор своего продукта.</summary>
public sealed class ReadInboxHandler : IQueryHandler, IRequestHandler<ReadInboxQuery, InboxView>
{
    private readonly IQueryableReadRepository<IChat, InboxRowReadModel> _inbox;
    private readonly IQueryableReadRepository<IChat, LastReadReadModel> _cursors;
    private readonly IReadModelStore<IChat, LastReadReadModel> _cursorStore;

    public ReadInboxHandler(
        IQueryableReadRepository<IChat, InboxRowReadModel> inbox,
        IQueryableReadRepository<IChat, LastReadReadModel> cursors,
        IReadModelStore<IChat, LastReadReadModel> cursorStore)
    {
        _inbox = inbox;
        _cursors = cursors;
        _cursorStore = cursorStore;
    }

    public async Task<InboxView> Handle(ReadInboxQuery request, CancellationToken cancellationToken)
    {
        var hasProductFilter = !string.IsNullOrWhiteSpace(request.Product);
        var productKey = hasProductFilter ? request.Product!.Trim() : string.Empty;

        var cursor = _cursors.GetQueryable()
            .Where(row => row.Role == request.Role && row.Product == productKey)
            .Select(row => row.LastReadAt)
            .FirstOrDefault();

        var baseQuery = _inbox.GetQueryable()
            .Where(row => (row.Role == request.Role ||
                           (hasProductFilter && row.Role == "ALL" && row.Product == productKey)));

        if (hasProductFilter)
        {
            baseQuery = baseQuery.Where(row => row.Product == productKey);
        }

        // Граница проекции считается ДО курсора роли; readUpTo и storeVersion независимы.
        var storeVersion = baseQuery.Select(row => (long?)row.Version).Max() ?? 0;
        var query = baseQuery.Where(row => cursor == null || row.Timestamp > cursor);

        var rows = query.OrderBy(row => row.Timestamp).ToList();
        var readUpTo = rows.Count > 0 ? rows.Max(row => row.Timestamp) : cursor ?? 0;

        if (rows.Count > 0 && readUpTo > (cursor ?? 0))
        {
            var cursorRow = _cursors.GetQueryable()
                .FirstOrDefault(row => row.Role == request.Role && row.Product == productKey);

            await _cursorStore.UpsertAsync(new LastReadReadModel
            {
                Id = cursorRow?.Id ?? DeterministicId.For("last_read", productKey, request.Role),
                Product = productKey,
                Role = request.Role,
                LastReadAt = readUpTo
            }, cancellationToken).ConfigureAwait(false);
        }

        return new InboxView
        {
            Role = request.Role,
            Product = request.Product,
            Since = cursor,
            ReadUpTo = readUpTo,
            StoreVersion = storeVersion,
            Messages = rows.Select(row => new InboxItemView
            {
                MessageId = row.MessageId,
                Product = row.SourceProduct ?? row.Product ?? string.Empty,
                From = row.From,
                Timestamp = row.Timestamp,
                Text = row.Text
            }).ToList()
        };
    }
}
