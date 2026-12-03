using Chat.Domain;
using Chat.InternalContracts;
using Chat.InternalContracts.Views;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Messages.ReadCursor: только чтение MV last_read, без выборки сообщений и записи.</summary>
public sealed record ReadCursorQuery(string Role, string Product) : IRequest<ReadCursorView>;

public sealed class ReadCursorHandler : IQueryHandler, IRequestHandler<ReadCursorQuery, ReadCursorView>
{
    private readonly IQueryableReadRepository<IChat, LastReadReadModel> _cursors;

    public ReadCursorHandler(IQueryableReadRepository<IChat, LastReadReadModel> cursors)
        => _cursors = cursors;

    public Task<ReadCursorView> Handle(ReadCursorQuery request, CancellationToken cancellationToken)
    {
        var lastReadAt = _cursors.GetQueryable()
            .Where(row => row.Product == request.Product && row.Role == request.Role)
            .Select(row => (long?)row.LastReadAt)
            .FirstOrDefault();

        return Task.FromResult(new ReadCursorView
        {
            Product = request.Product,
            Role = request.Role,
            LastReadAt = lastReadAt
        });
    }
}
