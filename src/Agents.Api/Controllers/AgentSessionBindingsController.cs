using Agents.Application;
using Agents.InternalContracts;
using Chat.Shared.Security;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Agents.Api.Controllers;

/// <summary>Service-only batch seed/resync; публичный GET /agents не раскрывает sessionId.</summary>
[ApiController]
[Route("agents/session-bindings")]
public sealed class AgentSessionBindingsController : ControllerBase
{
    private readonly IMediator _mediator;

    public AgentSessionBindingsController(IMediator mediator) => _mediator = mediator;

    [HttpGet]
    [EndpointAuthenticationHandledMetadata]
    public async Task<ActionResult<IReadOnlyList<SessionView>>> List(
        [FromQuery] string? product, CancellationToken cancellationToken)
    {
        // В отличие от глобального middleware: валидный JWT без product claim = 403,
        // а отсутствие/битый JWT = 401. Trusted bypass здесь НИКОГДА не разрешён.
        if (User.Identity?.IsAuthenticated != true) return Unauthorized();
        var identity = ChatIdentity.FromPrincipal(User, false);
        if (identity?.IsService != true || string.IsNullOrWhiteSpace(identity.Product))
            return StatusCode(403);
        if (string.IsNullOrWhiteSpace(product)) return BadRequest("product обязателен");
        if (!string.Equals(identity.Product, product, StringComparison.Ordinal))
            return StatusCode(403);

        return Ok(await _mediator.Send(new SessionBindingsQuery(product), cancellationToken));
    }
}
