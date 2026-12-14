using System.Diagnostics;

namespace Board.IntegrationTests;

internal sealed class BoardGitFixture : IAsyncDisposable
{
    private BoardGitFixture(string root) => Root = root;
    public string Root { get; }
    public string CardPath(string name) => Path.Combine(Root, "cards", name + ".md");

    public static async Task<BoardGitFixture> CreateAsync()
    {
        // Тестовые git-репозитории лежат в output проекта, не в чужом системном Temp.
        var root = Path.Combine(AppContext.BaseDirectory, "TestResults", "BoardFixtures",
            "board_fixture_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var fixture = new BoardGitFixture(root);
        await fixture.GitAsync("init", "-b", "main");
        Directory.CreateDirectory(Path.Combine(root, "cards"));
        return fixture;
    }

    public async Task<string> CommitAsync()
    {
        await GitAsync("add", "-A");
        await GitAsync("-c", "user.name=Board Test", "-c", "user.email=board@example.test",
            "commit", "--allow-empty", "-m", "test revision");
        return (await GitAsync("rev-parse", "HEAD")).Trim();
    }

    public async Task<string> GitAsync(params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("git start failed");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(output, error, process.WaitForExitAsync());
        if (process.ExitCode != 0) throw new IOException("git failed: " + await error);
        return await output;
    }

    public ValueTask DisposeAsync()
    {
        var resolved = Path.GetFullPath(Root);
        var fixtures = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "TestResults", "BoardFixtures"));
        if (!resolved.StartsWith(fixtures + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(resolved).StartsWith("board_fixture_", StringComparison.Ordinal))
            throw new InvalidOperationException("Unsafe fixture cleanup path");
        if (Directory.Exists(resolved))
        {
            // Git помечает object files read-only в Windows; снимем атрибут только внутри проверенного fixture.
            foreach (var file in Directory.EnumerateFiles(resolved, "*", new EnumerationOptions
                     { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var checkedFile = Path.GetFullPath(file);
                if (!checkedFile.StartsWith(resolved + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unsafe fixture file path");
                File.SetAttributes(checkedFile, FileAttributes.Normal);
            }
            Directory.Delete(resolved, recursive: true);
        }
        return ValueTask.CompletedTask;
    }
}
