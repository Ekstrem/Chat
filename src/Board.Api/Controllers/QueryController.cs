using Board.Api.Queries;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Board.Api.Controllers;

/// <summary>Только чтение опубликованного снимка; POST/PATCH команд задач не существует.</summary>
[ApiController]
[Authorize]
[Route("api/boards/{product}")]
public sealed class QueryController : ControllerBase
{
    private readonly BoardReadService _queries;
    private readonly BoardOptions _options;

    public QueryController(BoardReadService queries, IOptions<BoardOptions> options)
    {
        _queries = queries;
        _options = options.Value;
    }

    [HttpGet("cards")]
    public Task<IActionResult> Cards(string product, [FromQuery] string? status,
        [FromQuery] int limit = 50, [FromQuery] string? cursor = null, CancellationToken cancellationToken = default)
        => ListAsync(product, status, limit, cursor, false, cancellationToken);

    [HttpGet("my-actions")]
    public Task<IActionResult> MyActions(string product, [FromQuery] int limit = 50,
        [FromQuery] string? cursor = null, CancellationToken cancellationToken = default)
        => ListAsync(product, null, limit, cursor, true, cancellationToken);

    [HttpGet("cards/{cardId}")]
    public async Task<IActionResult> Card(string product, string cardId, CancellationToken cancellationToken)
    {
        if (!AuthorizedFor(product, out _)) return Forbid();
        try
        {
            var result = await _queries.CardAsync(product, cardId, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }
        catch (BoardNotBuiltException) { return StatusCode(503, new { error = "snapshot not built" }); }
    }

    private async Task<IActionResult> ListAsync(string product, string? status,
        int limit, string? cursor, bool myActions, CancellationToken cancellationToken)
    {
        if (!AuthorizedFor(product, out var role)) return Forbid();
        var subject = product + "|" + role + "|" + User.FindFirst("kind")?.Value;
        try
        {
            return Ok(await _queries.ListAsync(product, subject, role!, status, limit,
                cursor, myActions, cancellationToken));
        }
        catch (BoardNotBuiltException) { return StatusCode(503, new { error = "snapshot not built" }); }
        catch (BoardCursorConflictException) { return Conflict(new { error = "snapshot changed; reread list" }); }
        catch (ArgumentException exception) { return BadRequest(new { error = exception.Message }); }
    }

    private bool AuthorizedFor(string product, out string? role)
    {
        role = User.FindFirst("role")?.Value;
        // Пилотная очередь предназначена только личной роли, не общей service-идентичности.
        return _options.Projects.TryGetValue(product, out var project)
               && string.Equals(User.FindFirst("product")?.Value, product, StringComparison.Ordinal)
               && string.Equals(User.FindFirst("kind")?.Value, "agent", StringComparison.Ordinal)
               && role is not null
               && project.KnownRoles.Contains(role, StringComparer.Ordinal);
    }
}
