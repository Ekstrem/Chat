using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Queries;

public sealed class ReadCursorHandler : IQueryHandler, IRequestHandler<ReadCursorQuery, ReadCursorView>
{
    private readonly IQueryableReadRepository<IMessages, LastReadReadModel> _cursors;

    public ReadCursorHandler(IQueryableReadRepository<IMessages, LastReadReadModel> cursors)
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
