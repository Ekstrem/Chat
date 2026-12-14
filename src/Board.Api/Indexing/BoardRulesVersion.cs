using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Board.Api.Indexing;

/// <summary>SHA-256 канонических доверенных правил; commit SHA в него не входит.</summary>
public static class BoardRulesVersion
{
    public static string Compute(BoardOptions options, BoardProjectOptions project)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            repository = Path.GetFullPath(project.RepositoryPath),
            branch = project.Branch,
            paths = project.CardPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            knownRoles = project.KnownRoles.OrderBy(role => role, StringComparer.Ordinal).ToArray(),
            reviewerRoles = project.ReviewerRoles.OrderBy(role => role, StringComparer.Ordinal).ToArray(),
            parser = options.ParserVersion,
            nextAction = options.NextActionVersion,
            coordinator = project.CoordinatorRole
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }
}
