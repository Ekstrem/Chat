using Chat.Domain;
using Chat.InternalContracts;
using Chat.InternalContracts.Views;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Запрос ReadInbox: только адресованное роли и новее её курсора (MCP read_inbox).</summary>
public sealed record ReadInboxQuery(string Role, string? Product = null) : IRequest<InboxView>;

/// <summary>
/// Обработчик ReadInbox: читает только Read Store (MV inbox + last_read).
/// При возврате сообщений автоматически сдвигает серверный курсор —
/// push-мост и MCP разделяют один last_read (п.4 требований плагина).
/// </summary>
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
        var cursor = _cursors.GetQueryable()
            .Where(row => row.Role == request.Role)
            .Select(row => row.LastReadAt)
            .FirstOrDefault();

        var query = _inbox.GetQueryable()
            .Where(row => (row.Role == request.Role || row.Role == "ALL")
                          && (cursor == null || row.Timestamp > cursor));

        var hasProductFilter = !string.IsNullOrWhiteSpace(request.Product);
        if (hasProductFilter)
        {
            query = query.Where(row => row.Product == request.Product);
        }

        var rows = query
            .OrderBy(row => row.Timestamp)
            .ToList();

        // Только нефильтрованное чтение подтверждает весь inbox роли. Product-фильтр
        // не должен скрывать более старые сообщения других проектов общим курсором.
        var readUpTo = !hasProductFilter && rows.Count > 0
            ? rows.Max(row => row.Timestamp)
            : cursor ?? 0;

        if (!hasProductFilter && rows.Count > 0 && readUpTo > (cursor ?? 0))
        {
            var cursorRow = _cursors.GetQueryable()
                .FirstOrDefault(row => row.Role == request.Role);

            await _cursorStore.UpsertAsync(new LastReadReadModel
            {
                Id = cursorRow?.Id ?? DeterministicId.For("last_read", request.Role),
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
            Messages = rows.Select(row => new InboxItemView
            {
                MessageId = row.MessageId,
                Product = row.Product ?? string.Empty,
                From = row.From,
                Timestamp = row.Timestamp,
                Text = row.Text
            }).ToList()
        };
    }
}