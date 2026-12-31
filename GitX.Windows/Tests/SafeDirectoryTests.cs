using System.Diagnostics;
using System.Text;
using GitX.Client;

internal static class SafeDirectoryTests
{
    public static async Task Run(string root, Action<bool, string> check)
    {
        // 1. Error detection
        check(GitSafeDirectory.IsDubiousOwnershipError(
            "fatal: detected dubious ownership in repository at '//wsl.localhost/Ubuntu-24.04/home/code'"),
            "detects dubious ownership stderr");
        check(!GitSafeDirectory.IsDubiousOwnershipError("fatal: not a git repository"),
            "ignores unrelated git errors");
        check(!GitSafeDirectory.IsDubiousOwnershipError(null),
            "handles null stderr safely");

        // 2. WSL path detection
        check(GitSafeDirectory.IsWslPath(@"\\wsl.localhost\Ubuntu-24.04\home\code"),
            "detects backslash wsl.localhost path");
        check(GitSafeDirectory.IsWslPath("//wsl.localhost/Ubuntu-24.04/home/code"),
            "detects forward-slash wsl.localhost path");
        check(GitSafeDirectory.IsWslPath(@"\\wsl$\Ubuntu\home\user\repo"),
            "detects legacy wsl$ path");
        check(GitSafeDirectory.IsWslPath("%(prefix)///wsl.localhost/Ubuntu-24.04/home/code"),
            "detects prefixed safe.directory WSL path");
        check(!GitSafeDirectory.IsWslPath(@"C:\Users\dev\repo"),
            "does not flag Windows drive path as WSL");
        check(!GitSafeDirectory.IsWslPath(@"\\server\share\repo"),
            "does not flag generic SMB share as WSL");

        // 3. Formatting safe.directory entries
        check(GitSafeDirectory.FormatSafeDirectoryEntry(@"\\wsl.localhost\Ubuntu-24.04\home\code\")
            == "%(prefix)///wsl.localhost/Ubuntu-24.04/home/code",
            "formats backslash WSL path with %(prefix)/ and trims trailing slash");
        check(GitSafeDirectory.FormatSafeDirectoryEntry("//wsl$/Ubuntu/home/code/")
            == "%(prefix)///wsl$/Ubuntu/home/code",
            "formats forward-slash wsl$ path with %(prefix)/");
        check(GitSafeDirectory.FormatSafeDirectoryEntry("%(prefix)///wsl.localhost/Ubuntu-24.04/home/code/")
            == "%(prefix)///wsl.localhost/Ubuntu-24.04/home/code",
            "preserves existing %(prefix)/ on WSL path");
        check(GitSafeDirectory.FormatSafeDirectoryEntry(@"C:\Work\My Repo\")
            == "C:/Work/My Repo",
            "normalizes Windows drive path slashes");
        check(GitSafeDirectory.FormatSafeDirectoryEntry(@"C:\") == "C:/",
            "preserves Windows drive root slash");
        check(GitSafeDirectory.FormatSafeDirectoryEntry("/tmp/example-repo/") == "/tmp/example-repo",
            "trims trailing slash on POSIX path");

        bool rejectedEmpty = false;
        try { GitSafeDirectory.FormatSafeDirectoryEntry("   "); }
        catch (ArgumentException) { rejectedEmpty = true; }
        check(rejectedEmpty, "rejects empty safe.directory entry");

        bool rejectedWildcard = false;
        try { GitSafeDirectory.FormatSafeDirectoryEntry("*"); }
        catch (ArgumentException) { rejectedWildcard = true; }
        check(rejectedWildcard, "rejects wildcard safe.directory entry");

        bool rejectedNewline = false;
        try { GitSafeDirectory.FormatSafeDirectoryEntry("C:/repo\nmalicious"); }
        catch (ArgumentException) { rejectedNewline = true; }
        check(rejectedNewline, "rejects control characters in safe.directory entry");

        // 4. Display path formatting
        check(GitSafeDirectory.FormatDisplayPath("%(prefix)///wsl.localhost/Ubuntu-24.04/home/code")
            == @"\\wsl.localhost\Ubuntu-24.04\home\code",
            "formats prefixed WSL safe.directory back to UNC display path");
        check(GitSafeDirectory.FormatDisplayPath("//wsl.localhost/Ubuntu-24.04/home/code/")
            == @"\\wsl.localhost\Ubuntu-24.04\home\code",
            "formats forward-slash WSL path to UNC display path");
        check(GitSafeDirectory.FormatDisplayPath("C:/Work/Repo/") == @"C:\Work\Repo",
            "formats Windows path backslashes for display");

        // 5. Parsing git stderr
        const string wslStderr =
            "fatal: detected dubious ownership in repository at '//wsl.localhost/Ubuntu-24.04/home/code'\n" +
            "To add an exception for this directory, call:\n\n" +
            "\tgit config --global --add safe.directory '%(prefix)///wsl.localhost/Ubuntu-24.04/home/code'\n";
        check(GitSafeDirectory.TryParseError(wslStderr, @"\\wsl.localhost\Ubuntu-24.04\home\code", out var parsedRepo, out var parsedEntry)
            && parsedRepo == "//wsl.localhost/Ubuntu-24.04/home/code"
            && parsedEntry == "%(prefix)///wsl.localhost/Ubuntu-24.04/home/code",
            "parses standard Git for Windows WSL dubious ownership stderr");

        const string quotedStderr =
            "fatal: detected dubious ownership in repository at '//wsl.localhost/Ubuntu/home/dev's repo'\n" +
            "To add an exception for this directory, call:\n" +
            "\tgit config --global --add safe.directory '%(prefix)///wsl.localhost/Ubuntu/home/dev'\\''s repo'\n";
        check(GitSafeDirectory.TryParseError(quotedStderr, "", out var quotedRepo, out var quotedEntry)
            && quotedRepo == "//wsl.localhost/Ubuntu/home/dev's repo"
            && quotedEntry == "%(prefix)///wsl.localhost/Ubuntu/home/dev's repo",
            "parses WSL path with spaces and escaped single quote");

        const string fallbackStderr =
            "fatal: detected dubious ownership in repository at '//wsl.localhost/Ubuntu-24.04/home/fallback'\n";
        check(GitSafeDirectory.TryParseError(fallbackStderr, "", out var fbRepo, out var fbEntry)
            && fbRepo == "//wsl.localhost/Ubuntu-24.04/home/fallback"
            && fbEntry == "%(prefix)///wsl.localhost/Ubuntu-24.04/home/fallback",
            "derives %(prefix)/ safe.directory entry when git omits suggestion line");

        const string windowsStderr =
            "fatal: detected dubious ownership in repository at 'D:/Shared/Repo'\n" +
            "To add an exception for this directory, call:\n" +
            "\tgit config --global --add safe.directory D:/Shared/Repo\n";
        check(GitSafeDirectory.TryParseError(windowsStderr, "", out var winRepo, out var winEntry)
            && winRepo == "D:/Shared/Repo"
            && winEntry == "D:/Shared/Repo",
            "parses standard Windows drive dubious ownership stderr");

        const string wildcardStderr =
            "fatal: detected dubious ownership in repository at '//wsl.localhost/Ubuntu/home/code'\n" +
            "\tgit config --global --add safe.directory *\n";
        check(GitSafeDirectory.TryParseError(wildcardStderr, "", out _, out var safeFromWildcard)
            && safeFromWildcard == "%(prefix)///wsl.localhost/Ubuntu/home/code",
            "ignores wildcard suggestion and falls back to specific repository path");

        var ex = new DubiousOwnershipException(parsedRepo, parsedEntry, wslStderr.Trim());
        check(ex.IsWslPath && ex.RepositoryPath == parsedRepo && ex.SafeDirectoryEntry == parsedEntry,
            "DubiousOwnershipException exposes parsed metadata and IsWslPath");

        // 6. End-to-end idempotent TrustDirectoryAsync with isolated global config
        var tempConfig = Path.Combine(root, "safe-directory-test.gitconfig");
        var env = new Dictionary<string, string>
        {
            ["GIT_CONFIG_GLOBAL"] = tempConfig,
            ["GIT_CONFIG_NOSYSTEM"] = "1"
        };
        const string target = @"\\wsl.localhost\Ubuntu-24.04\home\code";
        var first = await GitSafeDirectory.TrustDirectoryAsync(target, CancellationToken.None, extraEnv: env);
        var second = await GitSafeDirectory.TrustDirectoryAsync(first, CancellationToken.None, extraEnv: env);
        var (getExit, getStdout, _) = await RunGitAsync(
            root, ["config", "--global", "--get-all", "safe.directory"], env);
        var savedEntries = getStdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        check(first == "%(prefix)///wsl.localhost/Ubuntu-24.04/home/code"
            && second == first
            && getExit == 0
            && savedEntries.Length == 1
            && savedEntries[0] == first,
            "TrustDirectoryAsync writes %(prefix)/ entry once and stays idempotent");

        bool trustRejectedWildcard = false;
        try { await GitSafeDirectory.TrustDirectoryAsync("*", CancellationToken.None, extraEnv: env); }
        catch (ArgumentException) { trustRejectedWildcard = true; }
        check(trustRejectedWildcard, "TrustDirectoryAsync refuses wildcard entry");
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunGitAsync(
        string workingDirectory, string[] args, IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        if (extraEnv != null)
            foreach (var (k, v) in extraEnv)
                start.Environment[k] = v;
        using var process = Process.Start(start)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync());
        return (process.ExitCode, stdoutTask.Result, stderrTask.Result);
    }
}
