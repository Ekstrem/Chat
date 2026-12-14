using Messages.Application;
using Chat.Shared.Security;
using Messages.Application.Commands;
using Messages.Application.Queries;
using Messages.InternalContracts;
using MediatR;
using Messages.Storage;
using Microsoft.AspNetCore.Mvc;

namespace Messages.Api.Controllers;

/// <summary>Контракт канала: команды записи и запросы чтения (03-command-api, 04-query-api).</summary>
[ApiController]
[Route("messages")]
public sealed class MessagesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IAccessVerdictClient _access;

    public MessagesController(IMediator mediator, IAccessVerdictClient access)
    {
        _mediator = mediator;
        _access = access;
    }

    private ChatIdentity Identity => ChatIdentity.FromPrincipal(
        User,
        HttpContext.RequestServices.GetRequiredService<ChatAuthenticationState>().AllowAnonymous(HttpContext))
        ?? new ChatIdentity(string.Empty, string.Empty, "anonymous");

    private ActionResult? RequireSelf(string product, string role)
        => Identity.IsSameAgent(product, role)
            ? null
            : StatusCode(StatusCodes.Status403Forbidden, new { reasons = new[] { "identity: claim не соответствует цели" } });

    private async Task<ActionResult?> RequireProduct(string? product)
    {
        if (string.IsNullOrWhiteSpace(product) || Identity.IsBypass || Identity.IsService || Identity.IsLm ||
            string.Equals(Identity.Product, product, StringComparison.Ordinal)) return null;
        var verdict = await _access.CanReadAsync(Identity.Product, Identity.Role, product, HttpContext.RequestAborted);
        return verdict.Allowed ? null : StatusCode(403, new { reasons = new[] { verdict.Reason } });
    }

    private string? EffectiveProduct(string? product)
        => Identity.IsBypass || Identity.IsService || Identity.IsLm || !string.IsNullOrWhiteSpace(product)
            ? product
            : Identity.Product;

    private async Task<ActionResult?> RequireWriteTargets(string senderProduct, string to)
    {
        if (Identity.IsBypass) return null;
        foreach (var token in to.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = token.Split('@');
            var targetProduct = parts.Length >= 3 ? parts[^1]
                : token.StartsWith("ALL@", StringComparison.OrdinalIgnoreCase) ? token[4..]
                : senderProduct;
            var hasAt = token.Contains('@');
            var target = !hasAt
                ? token
                : token.StartsWith("ALL", StringComparison.OrdinalIgnoreCase)
                    ? targetProduct
                    : parts.Length == 2
                        ? $"{token}@{senderProduct}"
                        : token;
            if (!AccessTargetGuard.IsValid(target))
            {
                return BadRequest(new { reasons = new[] { $"to: неверный формат адресата {token}; ожидается @роль@product или product" } });
            }
            var verdict = await _access.CanWriteAsync(Identity.Product, Identity.Role, target, HttpContext.RequestAborted);
            if (!verdict.Allowed)
            {
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { reasons = new[] { verdict.Reason }, escalationRole = verdict.EscalationRole });
            }
        }
        return null;
    }

    private static string NormalizeWriteTargets(string to)
        => string.Join('+', to.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token.Contains('@') ? token : $"ALL@{token}"));

    private static string ReaderRole(string addressee)
    {
        var separator = addressee.LastIndexOf('@');
        return separator > 0 ? addressee[..separator] : addressee;
    }

    private static string? ReaderProduct(string addressee)
    {
        var separator = addressee.LastIndexOf('@');
        return separator > 0 ? addressee[(separator + 1)..] : null;
    }

    /// <summary>Messages.SendMessage — создать сообщение.</summary>
    [HttpPost("send")]
    public async Task<ActionResult<ChatOperationResult>> Send([FromBody] SendMessageRequest request, CancellationToken cancellationToken)
    {
        if (request.CorrelationToken == Guid.Empty)
        {
            return BadRequest(ChatOperationResult.Fail("correlationToken: обязателен и не может быть пустым"));
        }

        var utf8Error = InvalidUtf8Reason(request.Text);
        if (utf8Error is not null)
        {
            return BadRequest(ChatOperationResult.Fail(utf8Error));
        }

        var denied = RequireSelf(request.Product, request.Role);
        denied ??= await RequireWriteTargets(request.Product, request.To);
        if (denied is not null) return denied;

        HttpContext.Items["ChatCorrelationToken"] = request.CorrelationToken;
        var configuration = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var environment = HttpContext.RequestServices.GetRequiredService<IHostEnvironment>();
        string? verifiedSubject = null;
        if (environment.IsDevelopment() &&
            string.Equals(configuration["DevVerdict:Enabled"], "true", StringComparison.OrdinalIgnoreCase) &&
            configuration["AuthMode"] == "required" &&
            configuration["Jwt:Issuer"] == "chat-msg-dev" && configuration["Jwt:Audience"] == "chat-messages-dev" &&
            configuration["DevVerdict:SigningKey"] is { Length: >= 32 } devKey &&
            devKey != configuration["Jwt:SigningKey"] && devKey != configuration["Jwt:VerifierSigningKey"] &&
            User.Identity?.IsAuthenticated == true && User.FindFirst("kind")?.Value == "agent" &&
            User.FindFirst("product")?.Value == "Chat" && User.FindFirst("role")?.Value == request.Role &&
            request.Product == "Chat")
        {
            verifiedSubject = DevVerdictAttestation.CreateProof(request.CorrelationToken, "Chat", request.Role,
                request.To.Trim(), request.Text, request.Attachments, request.ReplyTo, request.ExtendedFields, devKey);
        }
        ChatOperationResult result;
        try
        {
            result = await _mediator
                .Send(new SendMessageCommand(
                    request.CorrelationToken,
                    request.Product,
                    request.Role,
                    NormalizeWriteTargets(request.To),
                    request.Text,
                    request.Attachments,
                    request.ReplyTo,
                    request.ExtendedFields,
                    verifiedSubject), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(ChatOperationResult.Fail(exception.Message));
        }

        return ToActionResult(result);
    }

    /// <summary>U2 BE-006: невалидный UTF-8/управляющие отвергаются на границе, без замены.</summary>
    private static string? InvalidUtf8Reason(string? text)
    {
        if (text is null) return "text: обязателен";
        if (text.Contains('\uFFFD', StringComparison.Ordinal))
            return "text: невалидный UTF-8 (обнаружен U+FFFD)";
        if (text.Any(ch => char.IsControl(ch) && ch != '\n' && ch != '\r' && ch != '\t'))
            return "text: управляющие символы запрещены (кроме \\n, \\r, \\t)";
        for (var index = 0; index < text.Length; index += 1)
        {
            if (char.IsHighSurrogate(text[index]))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                    return "text: одиночный суррогат UTF-16 запрещён";
                index += 1;
            }
            else if (char.IsLowSurrogate(text[index]))
            {
                return "text: одиночный суррогат UTF-16 запрещён";
            }
        }
        return null;
    }

    /// <summary>Messages.AddAttachment — добавить вложение.</summary>
    [HttpPost("{id:guid}/attachments")]
    public async Task<ActionResult<ChatOperationResult>> AddAttachment(Guid id, [FromBody] AddAttachmentRequest request, CancellationToken cancellationToken)
    {
        if (request.CorrelationToken == Guid.Empty)
        {
            return BadRequest(ChatOperationResult.Fail("correlationToken: обязателен и не может быть пустым"));
        }

        var denied = RequireSelf(string.Empty, request.Role);
        if (denied is not null) return denied;

        HttpContext.Items["ChatCorrelationToken"] = request.CorrelationToken;
        var result = await _mediator
            .Send(new AddAttachmentCommand(
                request.CorrelationToken,
                id,
                request.AttachmentId,
                request.Role), cancellationToken)
            .ConfigureAwait(false);

        return ToActionResult(result);
    }

    /// <summary>Messages.ReadMessage — отметить сообщение прочитанным.</summary>
    [HttpPost("{id:guid}/read")]
    public async Task<ActionResult<ChatOperationResult>> Read(Guid id, [FromBody] ReadMessageRequest request, CancellationToken cancellationToken)
    {
        if (request.CorrelationToken == Guid.Empty)
        {
            return BadRequest(ChatOperationResult.Fail("correlationToken: обязателен и не может быть пустым"));
        }

        var denied = RequireSelf(ReaderProduct(request.Addressee) ?? string.Empty, ReaderRole(request.Addressee));
        if (denied is not null) return denied;

        HttpContext.Items["ChatCorrelationToken"] = request.CorrelationToken;
        var result = await _mediator
            .Send(new ReadMessageCommand(
                request.CorrelationToken,
                id,
                request.Addressee), cancellationToken)
            .ConfigureAwait(false);

        return ToActionResult(result);
    }

    /// <summary>Messages.ReadInbox — только адресованное роли и новое (MCP read_inbox).</summary>
    [HttpGet("inbox")]
    public async Task<ActionResult<InboxView>> Inbox([FromQuery] string role, [FromQuery] string? product = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return BadRequest(new { reasons = new[] { "role: обязателен и не может быть пустым" } });
        }

        if (string.IsNullOrWhiteSpace(product))
        {
            return BadRequest(new { reasons = new[] { "product: обязателен и не может быть пустым" } });
        }

        var denied = RequireSelf(product, role);
        if (denied is not null) return denied;

        return Ok(await _mediator.Send(new ReadInboxQuery(role, product), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Messages.ReadCursor — только маркер last_read; не двигает курсор.</summary>
    [HttpGet("read-cursor")]
    public async Task<ActionResult<ReadCursorView>> ReadCursor(
        [FromQuery] string role,
        [FromQuery] string product,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return BadRequest(new { reasons = new[] { "role: обязателен и не может быть пустым" } });
        }
        if (string.IsNullOrWhiteSpace(product))
        {
            return BadRequest(new { reasons = new[] { "product: обязателен и не может быть пустым" } });
        }

        if (!Identity.IsService)
        {
            var denied = RequireSelf(product, role);
            if (denied is not null) return denied;
        }

        return Ok(await _mediator.Send(new ReadCursorQuery(role, product), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Messages.Recent — сводка «что нового» после метки.</summary>
    [HttpGet("recent")]
    public async Task<ActionResult<SummaryView>> Recent(
        [FromQuery] long since = 0,
        [FromQuery] int limit = 200,
        [FromQuery] string? product = null,
        CancellationToken cancellationToken = default)
    {
        var denied = await RequireProduct(product);
        if (denied is not null) return denied;
        return Ok(await _mediator.Send(new RecentQuery(since, limit, EffectiveProduct(product)), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Messages.Search — поиск по истории.</summary>
    [HttpGet("search")]
    public async Task<ActionResult<IReadOnlyList<MessageView>>> Search(
        [FromQuery] string? text = null,
        [FromQuery] string? to = null,
        [FromQuery] string? from = null,
        [FromQuery] string? product = null,
        [FromQuery] int limit = 100,
        [FromQuery] long? timestamp = null,
        CancellationToken cancellationToken = default)
    {
        var denied = await RequireProduct(product);
        if (denied is not null) return denied;
        return Ok(await _mediator.Send(new SearchQuery(text, to, from, EffectiveProduct(product), limit, timestamp), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Messages.LastTimestamp — последняя метка чата.</summary>
    [HttpGet("last-timestamp")]
    public async Task<ActionResult<long>> LastTimestamp(CancellationToken cancellationToken)
        => Ok(await _mediator.Send(new LastTimestampQuery(), cancellationToken).ConfigureAwait(false));

    /// <summary>Messages.ScanSecrets — пост-скан секретов в ленте.</summary>
    [HttpGet("scan-secrets")]
    public async Task<ActionResult<SecretScanReport>> ScanSecrets(
        [FromQuery] string? product = null,
        [FromQuery] long? since = null,
        [FromQuery] string? role = null,
        [FromQuery] int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        var denied = await RequireProduct(product);
        if (denied is not null) return denied;
        return Ok(await _mediator.Send(new ScanSecretsQuery(EffectiveProduct(product), since, role, limit), cancellationToken).ConfigureAwait(false));
    }

    private ActionResult<ChatOperationResult> ToActionResult(ChatOperationResult result)
    {
        if (result.Success)
        {
            return Ok(result);
        }

        return result.IsNotFound ? NotFound(result) : BadRequest(result);
    }
}

/// <summary>Тело запроса SendMessage.</summary>
public sealed class SendMessageRequest
{
    /// <summary>Маркер корреляции команды.</summary>
    public Guid CorrelationToken { get; set; }

    /// <summary>Проект.</summary>
    public string Product { get; set; } = string.Empty;

    /// <summary>Роль-автор.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Адресаты: @роль, @A + @B или ALL.</summary>
    public string To { get; set; } = string.Empty;

    /// <summary>Текст сообщения.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Вложения.</summary>
    public Guid[]? Attachments { get; set; }

    /// <summary>Ответ на сообщение.</summary>
    public Guid? ReplyTo { get; set; }

    /// <summary>Расширяемые поля канала.</summary>
    public Dictionary<string, string>? ExtendedFields { get; set; }
}

/// <summary>Тело запроса AddAttachment.</summary>
public sealed class AddAttachmentRequest
{
    /// <summary>Маркер корреляции команды.</summary>
    public Guid CorrelationToken { get; set; }

    /// <summary>Идентификатор вложения.</summary>
    public Guid AttachmentId { get; set; }

    /// <summary>Роль, добавляющая вложение.</summary>
    public string Role { get; set; } = string.Empty;
}

/// <summary>Тело запроса ReadMessage.</summary>
public sealed class ReadMessageRequest
{
    /// <summary>Маркер корреляции команды.</summary>
    public Guid CorrelationToken { get; set; }

    /// <summary>Адресат, прочитавший сообщение.</summary>
    public string Addressee { get; set; } = string.Empty;
}
