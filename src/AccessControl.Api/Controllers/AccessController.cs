using AccessControl.Domain.Abstraction;
using AccessControl.Api.Security;
using Chat.Shared.Security;
using AccessControl.Application;
using AccessControl.InternalContracts;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace AccessControl.Api.Controllers;

/// <summary>BC-Access-Control: динамические права в сервисе, не в JWT claims.</summary>
[ApiController]
[Route("access")]
public sealed class AccessController : ControllerBase
{
    private readonly IMediator _mediator;
    public AccessController(IMediator mediator) => _mediator = mediator;

    private ChatIdentity Identity => ChatIdentity.FromPrincipal(User,
        HttpContext.RequestServices.GetRequiredService<ChatAuthenticationState>().AllowAnonymous(HttpContext))
        ?? new ChatIdentity(string.Empty, string.Empty, "anonymous");
    private string Actor => Identity.IsBypass ? "@LM@Chat" : $"{Identity.Role}@{Identity.Product}";

    [HttpPost("write/grant")]
    public Task<ActionResult<AccessOperationResult>> GrantWrite(AccessGrantRequest request, CancellationToken ct)
        => Manage(request, () => new GrantWriteAccessCommand(request.CorrelationToken, request.SubjectProduct,
            request.SubjectRole, request.Target, request.ExpiresAt, Actor, request.Throttle), ct);

    [HttpPost("write/revoke")]
    public Task<ActionResult<AccessOperationResult>> RevokeWrite(AccessGrantRequest request, CancellationToken ct)
        => Manage(request, () => new RevokeWriteAccessCommand(request.CorrelationToken, request.SubjectProduct,
            request.SubjectRole, request.Target, Actor), ct);

    [HttpPost("read/grant")]
    public Task<ActionResult<AccessOperationResult>> GrantRead(AccessGrantRequest request, CancellationToken ct)
        => Manage(request, () => new GrantReadAccessCommand(request.CorrelationToken, request.SubjectProduct,
            request.SubjectRole, request.Target, request.ExpiresAt, Actor, request.Throttle), ct);

    [HttpPost("read/revoke")]
    public Task<ActionResult<AccessOperationResult>> RevokeRead(AccessGrantRequest request, CancellationToken ct)
        => Manage(request, () => new RevokeReadAccessCommand(request.CorrelationToken, request.SubjectProduct,
            request.SubjectRole, request.Target, Actor), ct);

    [HttpPost("delegations")]
    public async Task<ActionResult<AccessOperationResult>> Delegate(DelegateRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new DelegateTopicCommand(request.CorrelationToken, request.Delegate,
            request.TopicKind, request.TopicId, request.TopicProduct, request.ExpiresAt, Actor), ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("delegations/revoke")]
    public async Task<ActionResult<AccessOperationResult>> RevokeDelegation(RevokeDelegationRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new RevokeDelegationCommand(request.CorrelationToken, request.Delegate,
            request.TopicKind, request.TopicId, request.TopicProduct, Actor), ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPost("managers")]
    public async Task<ActionResult<AccessOperationResult>> Managers(SetManagersRequest request, CancellationToken ct)
    {
        if (!Identity.IsBypass && !string.Equals(Identity.Role, "@EX", StringComparison.OrdinalIgnoreCase)) return StatusCode(403);
        var result = await _mediator.Send(new SetManagersCommand(request.CorrelationToken, request.SubjectProduct,
            request.SubjectRole, request.Managers, Actor), ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpGet("rights")]
    public async Task<ActionResult<RightsView>> Rights(string product, string role, CancellationToken ct)
    {
        if (!await CanView(product, role)) return StatusCode(403);
        var result = await _mediator.Send(new MyRightsQuery(product, role), ct);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("delegations")]
    public async Task<ActionResult<IReadOnlyList<DelegationView>>> Delegations(string product, string role, CancellationToken ct)
    {
        if (!await CanView(product, role)) return StatusCode(403);
        return Ok(await _mediator.Send(new MyDelegationsQuery(product, role), ct));
    }

    [HttpGet("can-write")]
    public async Task<ActionResult<VerdictView>> CanWrite([FromQuery] VerdictRequest request, CancellationToken ct)
    {
        if (!await CanView(request.Product, request.Role)) return StatusCode(403);
        var requireExactGrant = HttpContext.Items.ContainsKey(BoardDevServiceScopeMiddleware.ExactGrantRequiredItem);
        return Ok(await _mediator.Send(request.ToWriteQuery() with { RequireExactDevGrant = requireExactGrant }, ct));
    }

    [HttpGet("can-read")]
    public async Task<ActionResult<VerdictView>> CanRead([FromQuery] VerdictRequest request, CancellationToken ct)
    {
        if (!await CanView(request.Product, request.Role)) return StatusCode(403);
        return Ok(await _mediator.Send(request.ToReadQuery(), ct));
    }

    private async Task<ActionResult<AccessOperationResult>> Manage(
        AccessGrantRequest request,
        Func<IRequest<AccessOperationResult>> command,
        CancellationToken ct)
    {
        if (!await CanManage(request.SubjectProduct, request.SubjectRole)) return StatusCode(403);
        var result = await _mediator.Send(command(), ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    private async Task<bool> CanView(string product, string role)
        => Identity.IsService || Identity.IsSameAgent(product, role) || await CanManage(product, role);

    private async Task<bool> CanManage(string product, string role)
    {
        // G-3: LM управляет правами только субъектов своего product; владелец — безусловно.
        if (Identity.IsBypass || string.Equals(Identity.Role, "@EX", StringComparison.OrdinalIgnoreCase)) return true;
        if (Identity.IsLm && string.Equals(Identity.Product, product, StringComparison.OrdinalIgnoreCase)) return true;
        var rights = await _mediator.Send(new MyRightsQuery(product, role));
        // Базовая запись «@LM» в Managers — не явный менеджер (см. AgentAccessIdentity.IsAccessManager).
        return rights?.Managers.Contains(Actor) == true
               || (!Identity.IsLm && rights?.Managers.Contains(Identity.Role) == true);
    }
}

public class AccessGrantRequest
{
    public Guid CorrelationToken { get; set; }
    public string SubjectProduct { get; set; } = string.Empty;
    public string SubjectRole { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public long ExpiresAt { get; set; }
    public ThrottleRequest? Throttle { get; set; }
}
public class DelegateRequest
{
    public Guid CorrelationToken { get; set; }
    public string Delegate { get; set; } = string.Empty;
    public TopicKind TopicKind { get; set; }
    public string TopicId { get; set; } = string.Empty;
    public string TopicProduct { get; set; } = string.Empty;
    public long ExpiresAt { get; set; }
}
public class RevokeDelegationRequest
{
    public Guid CorrelationToken { get; set; }
    public string Delegate { get; set; } = string.Empty;
    public TopicKind TopicKind { get; set; }
    public string TopicId { get; set; } = string.Empty;
    public string TopicProduct { get; set; } = string.Empty;
}
public class SetManagersRequest
{
    public Guid CorrelationToken { get; set; }
    public string SubjectProduct { get; set; } = string.Empty;
    public string SubjectRole { get; set; } = string.Empty;
    public string[] Managers { get; set; } = Array.Empty<string>();
}
public class VerdictRequest
{
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public TopicKind? TopicKind { get; set; }
    public string? TopicId { get; set; }
    public string? TopicProduct { get; set; }
    public int CurrentHourCount { get; set; }
    public int CurrentWindowCount { get; set; }
    public long Now { get; set; }
    public CanWriteQuery ToWriteQuery() => new(Product, Role, Target, TopicKind, TopicId, TopicProduct, CurrentHourCount, CurrentWindowCount, Now);
    public CanReadQuery ToReadQuery() => new(Product, Role, Target, TopicKind, TopicId, TopicProduct, CurrentHourCount, CurrentWindowCount, Now);
}
