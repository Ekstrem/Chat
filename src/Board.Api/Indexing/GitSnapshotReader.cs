using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Board.Api.Indexing;

/// <summary>Reads immutable git objects; the caller supplies a trusted, explicit card manifest.</summary>
public sealed class GitSnapshotReader : IGitSnapshotReader
{
    private static readonly Regex ShaPattern = new("\\A(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})\\z", RegexOptions.CultureInvariant);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public async Task<string> ReadHeadAsync(string repoRoot, string branch, CancellationToken ct)
    {
        ValidateRepository(repoRoot);
        if (string.IsNullOrEmpty(branch)) throw new ArgumentException("A configured branch is required.", nameof(branch));
        var name = branch.StartsWith("refs/heads/", StringComparison.Ordinal) ? branch["refs/heads/".Length..] : branch;
        // Never allow a revision expression, option, remote ref, or ambiguous shorthand.
        if (name.Length == 0 || name.StartsWith("-", StringComparison.Ordinal) || name.EndsWith("/", StringComparison.Ordinal)
            || name.Contains("..", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal)
            || name.Split('/').Any(s => s.Length == 0 || s.StartsWith(".", StringComparison.Ordinal)
                || s.EndsWith(".", StringComparison.Ordinal) || s.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.')))
            throw new ArgumentException("Invalid configured branch.", nameof(branch));
        var output = await RunGitAsync(repoRoot, ct, "rev-parse", "--verify", "--end-of-options", $"refs/heads/{name}^{{commit}}");
        var sha = StrictUtf8.GetString(output).TrimEnd('\r', '\n');
        ValidateSha(sha, nameof(branch));
        return sha.ToLowerInvariant();
    }

    public async Task<string> ReadCardTextAsync(string repoRoot, string commitSha, string relativePath, CancellationToken ct)
    {
        ValidateRepository(repoRoot);
        ValidateSha(commitSha, nameof(commitSha));
        ValidatePath(relativePath);

        // ls-tree inspects tree entries rather than working-tree files; -r does not follow
        // symlinks or descend into gitlinks. Exact path comparison defeats pathspec expansion.
        var listing = await RunGitAsync(repoRoot, ct, "ls-tree", "-r", "-z", "--full-tree", commitSha, "--", relativePath);
        var entries = StrictUtf8.GetString(listing).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length != 1) throw new InvalidDataException($"Expected one regular card at '{relativePath}'.");
        var entry = entries[0];
        var tab = entry.IndexOf('\t');
        if (tab < 0 || !string.Equals(entry[(tab + 1)..], relativePath, StringComparison.Ordinal))
            throw new InvalidDataException($"Card path is not an exact tree entry: '{relativePath}'.");
        var descriptor = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (descriptor.Length != 3 || descriptor[1] != "blob" || descriptor[0] is not ("100644" or "100755"))
            throw new InvalidDataException($"Card must be an ordinary git file: '{relativePath}'.");
        ValidateSha(descriptor[2], nameof(relativePath));
        var bytes = await RunGitAsync(repoRoot, ct, "cat-file", "blob", descriptor[2]);
        return StrictUtf8.GetString(bytes);
    }

    public async Task<bool> CommitExistsAsync(string repoRoot, string commitSha, CancellationToken ct)
    {
        ValidateRepository(repoRoot);
        if (commitSha is null || commitSha.Length != 40 || !ShaPattern.IsMatch(commitSha))
            throw new ArgumentException("Expected a full 40-digit commit SHA.", nameof(commitSha));
        try
        {
            await RunGitAsync(repoRoot, ct, "cat-file", "-e", commitSha + "^{commit}");
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static void ValidatePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.StartsWith("/", StringComparison.Ordinal)
            || relativePath.Contains('\\') || relativePath.Contains(':') || relativePath.Contains("..", StringComparison.Ordinal)
            || relativePath.Any(c => char.IsControl(c) || c is '*' or '?' or '[' or ']' or '\0')
            || relativePath.Split('/').Any(s => s.Length == 0 || s is "." or ".."))
            throw new ArgumentException("Card path must be an exact relative git path without traversal or pathspec syntax.", nameof(relativePath));
    }

    private static void ValidateSha(string sha, string parameter)
    {
        if (sha is null || !ShaPattern.IsMatch(sha))
            throw new ArgumentException("Expected a full 40- or 64-digit hexadecimal SHA.", parameter);
    }

    private static void ValidateRepository(string repoRoot)
    {
        if (string.IsNullOrWhiteSpace(repoRoot) || !Path.IsPathFullyQualified(repoRoot) || !Directory.Exists(repoRoot))
            throw new ArgumentException("A trusted absolute repository directory is required.", nameof(repoRoot));
    }

    private static async Task<byte[]> RunGitAsync(string repoRoot, CancellationToken ct, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("--no-optional-locks");
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(repoRoot);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        ct.ThrowIfCancellationRequested();
        if (!process.Start()) throw new IOException("Could not start git.");
        try
        {
            await using var output = new MemoryStream();
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(output, ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(ct));
            if (process.ExitCode != 0) throw new IOException($"Git read failed ({process.ExitCode}): {await stderr}");
            return output.ToArray();
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
