using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Polly.Timeout;

namespace Board.Api.Indexing;

/// <summary>Result-only verifier: no inbox reads, no trust in verdict text alone.</summary>
public sealed class BoardVerdictVerifier(HttpClient client)
{
    public async Task<bool?> VerifyAsync(string product, string cardId, BoardVerdictLink link,
        BoardVerdictOptions options, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.ServiceToken)
            || !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("https" or "http")
            || (endpoint.Scheme == "http" && !endpoint.IsLoopback
                && !endpoint.Host.EndsWith(".chat-board-msg-dev.svc.cluster.local", StringComparison.OrdinalIgnoreCase))
            || endpoint.AbsolutePath != "/messages/board-verdict/verify"
            || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            return null;
        // The token originates in trusted out-of-Git configuration. The verifier validates
        // its signature; this preflight prevents accidental use of agent or broad-scope JWTs.
        try
        {
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(options.ServiceToken);
            if (jwt.ValidTo <= DateTime.UtcNow
                || !jwt.Claims.Any(claim => claim.Type == "kind" && claim.Value == "service")
                || !jwt.Claims.Any(claim => claim.Type == "product" && claim.Value == product)
                || !jwt.Claims.Any(claim => claim.Type == "scope" && claim.Value == "verdict-result-only"))
                return null;
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException) { return null; }
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ServiceToken);
            request.Content = JsonContent.Create(new
            {
                messageId = link.MessageId, product, cardId, submissionSha = link.SubmissionSha,
                verdict = link.Verdict, reviewerRole = link.ReviewerRole, executorRole = link.ExecutorRole
            });
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var result = await response.Content.ReadFromJsonAsync<VerdictResult>(cancellationToken);
            return result?.Matched;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && (exception is HttpRequestException or JsonException or NotSupportedException or TaskCanceledException or TimeoutRejectedException))
        {
            return null;
        }
    }

    private sealed record VerdictResult(bool Matched);
}
