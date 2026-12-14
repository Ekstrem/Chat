using Agents.Application;
using Agents.InternalContracts;
using Agents.Storage;
using Chat.Shared.Security;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Agents.Api.Controllers;

/// <summary>BC-Agents: self-only регистрация и service-only resolve/current-session.</summary>
[ApiController]
[Route("agents")]
public sealed class AgentsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly RegistryEventLog _registry;

    public AgentsController(IMediator mediator, RegistryEventLog registry)
    {
        _mediator = mediator;
        _registry = registry;
    }

    private ChatIdentity Identity => ChatIdentity.FromPrincipal(User,
        HttpContext.RequestServices.GetRequiredService<ChatAuthenticationState>().AllowAnonymous(HttpContext))
        ?? new ChatIdentity(string.Empty, string.Empty, "anonymous");

    [HttpPost("register")]
    public async Task<ActionResult<AgentOperationResult>> Register(
        [FromBody] RegisterAgentRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RegisterSessionCommand(
                request.CorrelationToken, request.Product, request.Role, request.SessionId, Actor(request.Role)),
            cancellationToken);
        if (result.Success)
        {
            await _registry.AppendAsync(new AgentRegistryEvent
            {
                EventId = DeterministicId.For(
                    AgentRegistryEvent.RegisteredType,
                    result.AgentId.ToString("N"),
                    request.SessionId),
                EventType = AgentRegistryEvent.RegisteredType,
                OccurredAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Product = request.Product,
                Role = request.Role,
                SessionId = request.SessionId,
                RegisteredAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CorrelationId = request.CorrelationToken
            }, cancellationToken);
        }
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("deregister")]
    public async Task<ActionResult<AgentOperationResult>> Deregister(
        [FromBody] AgentTargetRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new DeregisterSessionCommand(
                request.CorrelationToken, request.Product, request.Role, Actor(request.Role)),
            cancellationToken);
        if (result.Success)
        {
            await _registry.AppendAsync(new AgentRegistryEvent
            {
                EventId = DeterministicId.For(
                    AgentRegistryEvent.DeregisteredType,
                    request.Product,
                    request.Role,
                    request.CorrelationToken.ToString("N")),
                EventType = AgentRegistryEvent.DeregisteredType,
                OccurredAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Product = request.Product,
                Role = request.Role,
                CorrelationId = request.CorrelationToken
            }, cancellationToken);
        }
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("remove")]
    public async Task<ActionResult<AgentOperationResult>> Remove([FromBody] AgentTargetRequest request, CancellationToken cancellationToken)
    {
        if (!Identity.IsBypass && !string.Equals(Identity.Role, "@EX", StringComparison.OrdinalIgnoreCase)) return StatusCode(403);
        var result = await _mediator.Send(new RemoveAgentCommand(
            request.CorrelationToken, request.Product, request.Role, Identity.IsBypass ? "@EX" : Identity.Role), cancellationToken);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpGet("resolve")]
    public async Task<ActionResult<AgentView>> Resolve(string product, string role, CancellationToken cancellationToken)
    {
        if (!Identity.IsBypass && !Identity.IsService && !Identity.IsLm && Identity.Role != "@EX") return StatusCode(403);
        var view = await _mediator.Send(new ResolveQuery(product, role), cancellationToken);
        return view is null ? NotFound() : Ok(view);
    }

    [HttpGet("current-session")]
    public async Task<ActionResult<SessionView>> CurrentSession(string product, string role, CancellationToken cancellationToken)
    {
        if (!Identity.IsBypass && !Identity.IsService) return StatusCode(403);
        var view = await _mediator.Send(new CurrentSessionQuery(product, role), cancellationToken);
        return view is null ? NotFound() : Ok(view);
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AgentView>>> List(string? product, CancellationToken cancellationToken)
    {
        if (!Identity.IsBypass && !Identity.CanUseProduct(product ?? string.Empty)) return StatusCode(403);
        return Ok(await _mediator.Send(new ListByProductQuery(product ?? string.Empty), cancellationToken));
    }

    private string Actor(string targetRole) => Identity.IsBypass ? targetRole : Identity.Role;

    private async Task<ActionResult<AgentOperationResult>> SelfCommand(
        Func<IRequest<AgentOperationResult>> command,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(command(), cancellationToken);
        return result.Success ? Ok(result) : BadRequest(result);
    }
}

public class RegisterAgentRequest : AgentTargetRequest
{
    public string SessionId { get; set; } = string.Empty;
}

public class AgentTargetRequest
{
    public Guid CorrelationToken { get; set; }
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
}
