using Agents.Application;
using Chat.Shared.Security;
using Grpc.Core;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Agents.Api.Grpc.V1;

/// <summary>Dev-only gRPC binding к тому же Agents.CurrentSession read-path, что REST.</summary>
public sealed class AgentsQueryGrpcService : AgentsQueryService.AgentsQueryServiceBase
{
    private readonly IMediator _mediator;

    public AgentsQueryGrpcService(IMediator mediator) => _mediator = mediator;

    public override async Task<SessionView> CurrentSession(CurrentSessionRequest request, ServerCallContext context)
    {
        var http = context.GetHttpContext();
        var authentication = await http.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        var identity = authentication.Succeeded
            ? ChatIdentity.FromPrincipal(authentication.Principal, false)
            : null;

        if (identity is null)
            throw new RpcException(new Status(StatusCode.Unauthenticated, "service JWT required"));
        if (!identity.IsService)
            throw new RpcException(new Status(StatusCode.PermissionDenied, "kind=service required"));

        var view = await _mediator.Send(
            new CurrentSessionQuery(request.Product, request.Role), context.CancellationToken);
        if (view is null)
            throw new RpcException(new Status(StatusCode.NotFound, "session not found"));

        return new SessionView
        {
            Product = view.Product,
            Role = view.Role,
            SessionId = view.SessionId,
            RegisteredAt = view.RegisteredAt
        };
    }
}
