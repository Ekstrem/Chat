using Chat.Shared.Security;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using Messages.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Messages.Api.Controllers;

/// <summary>Development-only, result-only exact-ID verifier. Never returns message text.</summary>
[ApiController]
[Route("messages/board-verdict")]
public sealed class BoardVerdictVerificationController : ControllerBase
{
    private readonly EventStoreDbContext _events;
    private readonly IValueObjectSerializer _serializer;
    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;
    private readonly ChatAuthenticationState _auth;

    public BoardVerdictVerificationController(EventStoreDbContext events, IValueObjectSerializer serializer,
        IConfiguration configuration, IHostEnvironment environment, ChatAuthenticationState auth)
    {
        _events = events;
        _serializer = serializer;
        _configuration = configuration;
        _environment = environment;
        _auth = auth;
    }

    [HttpPost("verify")]
    public async Task<ActionResult<BoardVerdictVerificationResult>> Verify(
        [FromBody] BoardVerdictVerificationRequest request, CancellationToken cancellationToken)
    {
        if (!_environment.IsDevelopment() || !_configuration.GetValue<bool>("DevVerdict:Enabled")) return NotFound();
        if (_auth.Bypass || _auth.Optional || _configuration["AuthMode"] != "required" ||
            _configuration["Jwt:Issuer"] != "chat-msg-dev" || _configuration["Jwt:Audience"] != "chat-messages-dev" ||
            _configuration["Jwt:VerifierIssuer"] != "chat-verdict-dev" ||
            _configuration["Jwt:VerifierAudience"] != "chat-verdict-dev" ||
            !HttpContext.Items.ContainsKey("DevVerifierJwtValidated") ||
            User.Identity?.IsAuthenticated != true || User.FindFirst("kind")?.Value != "service" ||
            User.FindFirst("product")?.Value != "Chat" || !User.HasClaim("scope", "verdict-result-only"))
            return StatusCode(StatusCodes.Status403Forbidden);
        if (_configuration["DevVerdict:SigningKey"] is not { Length: >= 32 } key)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (request.MessageId == Guid.Empty) return Ok(new BoardVerdictVerificationResult(false));
        var entries = await _events.Set<DomainEventEntry>().AsNoTracking()
            .Where(item => item.Id == request.MessageId && item.CommandName == "SendMessage")
            .Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (entries.Count != 1) return Ok(new BoardVerdictVerificationResult(false));
        return Ok(new BoardVerdictVerificationResult(DevVerdictAttestation.Verify(entries[0], _serializer, key,
            request.Product ?? string.Empty, request.CardId ?? string.Empty, request.SubmissionSha ?? string.Empty,
            request.Verdict ?? string.Empty, request.ReviewerRole ?? string.Empty, request.ExecutorRole ?? string.Empty)));
    }
}

public sealed record BoardVerdictVerificationRequest(Guid MessageId, string? Product, string? CardId,
    string? SubmissionSha, string? Verdict, string? ReviewerRole, string? ExecutorRole);
public sealed record BoardVerdictVerificationResult(bool Matched);
