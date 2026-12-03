using Chat.Api.Security;
using Chat.Application.Agents;
using Chat.InternalContracts.Agents;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Chat.Api.Controllers;

/// <summary>BC-Agents: self-only регистрация и service-only resolve/current-session.</summary>
[ApiController]
[Route("agents")]
public sealed class AgentsController : ControllerBase
{
    private readonly IMediator _mediator;
    public AgentsController(IMediator mediator) => _mediator = mediator;

    private ChatIdentity Identity => ChatIdentity.FromPrincipal(User,
        HttpContext.RequestServices.GetRequiredService<ChatAuthenticationState>().Bypass)
        ?? new ChatIdentity(string.Empty, string.Empty, "anonymous");

    [HttpPost("register")]
    public Task<ActionResult<AgentOperationResult>> Register([FromBody] RegisterAgentRequest request, CancellationToken cancellationToken)
        => SelfCommand(request.Product, request.Role,
            () => new RegisterSessionCommand(request.CorrelationToken, request.Product, request.Role, request.SessionId, Actor(request.Role)), cancellationToken);

    [HttpPost("deregister")]
    public Task<ActionResult<AgentOperationResult>> Deregister([FromBody] AgentTargetRequest request, CancellationToken cancellationToken)
        => SelfCommand(request.Product, request.Role,
            () => new DeregisterSessionCommand(request.CorrelationToken, request.Product, request.Role, Actor(request.Role)), cancellationToken);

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
    public async Task<ActionResult<IReadOnlyList<AgentView>>> List(string product, CancellationToken cancellationToken)
    {
        if (!Identity.IsBypass && !Identity.CanUseProduct(product)) return StatusCode(403);
        return Ok(await _mediator.Send(new ListByProductQuery(product), cancellationToken));
    }

    private string Actor(string targetRole) => Identity.IsBypass ? targetRole : Identity.Role;

    private async Task<ActionResult<AgentOperationResult>> SelfCommand(
        string product,
        string role,
        Func<IRequest<AgentOperationResult>> command,
        CancellationToken cancellationToken)
    {
        if (!Identity.IsSameAgent(product, role)) return StatusCode(403);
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
