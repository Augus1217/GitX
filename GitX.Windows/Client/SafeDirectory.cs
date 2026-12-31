using System.Text;

namespace GitX.Client;

public sealed class DubiousOwnershipException : IOException
{
    public string RepositoryPath { get; }
    public string SafeDirectoryEntry { get; }
    public bool IsWslPath { get; }
    public string RawStderr { get; }

    public DubiousOwnershipException(string repositoryPath, string safeDirectoryEntry, string rawStderr)
        : base(rawStderr)
    {
        RepositoryPath = repositoryPath;
        SafeDirectoryEntry = safeDirectoryEntry;
        RawStderr = rawStderr;
        IsWslPath = GitSafeDirectory.IsWslPath(repositoryPath) || GitSafeDirectory.IsWslPath(safeDirectoryEntry);
    }
}

public static class GitSafeDirectory
{
    private const string PrefixToken = "%(prefix)/";
    private const string DubiousMarker = "detected dubious ownership in repository";
    private const string DubiousAtMarker = "detected dubious ownership in repository at ";

    public static bool IsDubiousOwnershipError(string? stderr) =>
        !string.IsNullOrWhiteSpace(stderr)
        && stderr.Contains(DubiousMarker, StringComparison.OrdinalIgnoreCase);

    public static bool IsWslPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var candidate = StripPrefix(path.Trim()).Replace('\\', '/');
        return candidate.StartsWith("//wsl.localhost/", StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith("//wsl$/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate, "//wsl.localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate, "//wsl$", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatSafeDirectoryEntry(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Safe directory path cannot be empty.", nameof(path));
        if (ContainsControlChar(path))
            throw new ArgumentException("Safe directory path cannot contain control characters.", nameof(path));

        var trimmed = path.Trim();
        if (trimmed == "*")
            throw new ArgumentException("Wildcard safe.directory is not allowed.", nameof(path));

        if (trimmed.StartsWith(PrefixToken, StringComparison.OrdinalIgnoreCase))
        {
            var rest = trimmed[PrefixToken.Length..].Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(rest) || rest == "*")
                throw new ArgumentException("Invalid prefixed safe.directory path.", nameof(path));

            if (rest.StartsWith("//", StringComparison.Ordinal))
            {
                rest = TrimTrailingSlashes(rest, minLength: 2);
                if (rest.Length <= 2)
                    throw new ArgumentException("Invalid UNC safe.directory path.", nameof(path));
            }
            else if (IsWindowsDrivePath(rest))
            {
                rest = rest.Length == 2 ? rest + "/" : TrimTrailingSlashes(rest, minLength: 3);
            }
            else
            {
                rest = TrimTrailingSlashes(rest, minLength: 1);
            }

            return PrefixToken + rest;
        }

        var normalized = trimmed.Replace('\\', '/');
        if (normalized.StartsWith("//", StringComparison.Ordinal))
        {
            normalized = TrimTrailingSlashes(normalized, minLength: 2);
            if (normalized.Length <= 2)
                throw new ArgumentException("Invalid UNC safe.directory path.", nameof(path));
            return PrefixToken + normalized;
        }

        if (IsWindowsDrivePath(normalized))
            return normalized.Length == 2 ? normalized + "/" : TrimTrailingSlashes(normalized, minLength: 3);

        return TrimTrailingSlashes(normalized, minLength: 1);
    }

    public static string FormatDisplayPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var stripped = StripPrefix(path.Trim());
        if (stripped.StartsWith("//", StringComparison.Ordinal) || stripped.StartsWith("\\\\", StringComparison.Ordinal))
        {
            var unc = stripped.Replace('/', '\\');
            return TrimTrailingBackslashes(unc, minLength: 2);
        }
        if (IsWindowsDrivePath(stripped))
        {
            var win = stripped.Replace('/', '\\');
            return win.Length == 2 ? win + "\\" : TrimTrailingBackslashes(win, minLength: 3);
        }
        return stripped;
    }

    public static bool TryParseError(string? stderr, string fallbackDirectory,
        out string repositoryPath, out string safeDirectoryEntry)
    {
        repositoryPath = "";
        safeDirectoryEntry = "";
        if (!IsDubiousOwnershipError(stderr)) return false;

        var text = stderr!;
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            var atIndex = line.IndexOf(DubiousAtMarker, StringComparison.OrdinalIgnoreCase);
            if (atIndex >= 0 && repositoryPath.Length == 0)
            {
                var afterAt = line[(atIndex + DubiousAtMarker.Length)..].Trim();
                repositoryPath = UnwrapRepositoryAtPath(afterAt).Trim();
                continue;
            }

            var gitConfigIndex = line.IndexOf("git config", StringComparison.OrdinalIgnoreCase);
            var safeKeyIndex = line.IndexOf("safe.directory", StringComparison.OrdinalIgnoreCase);
            if (gitConfigIndex >= 0 && safeKeyIndex > gitConfigIndex && safeDirectoryEntry.Length == 0)
            {
                var afterKey = line[(safeKeyIndex + "safe.directory".Length)..].Trim();
                var parsed = UnwrapPossibleQuotedValue(afterKey).Trim();
                if (parsed.Length > 0 && parsed != "*" && !ContainsControlChar(parsed))
                {
                    try { safeDirectoryEntry = FormatSafeDirectoryEntry(parsed); }
                    catch (ArgumentException) { }
                }
            }
        }

        if (repositoryPath.Length == 0)
        {
            repositoryPath = safeDirectoryEntry.Length > 0
                ? StripPrefix(safeDirectoryEntry)
                : (fallbackDirectory ?? "").Trim();
        }

        if (safeDirectoryEntry.Length == 0 && repositoryPath.Length > 0)
        {
            try { safeDirectoryEntry = FormatSafeDirectoryEntry(repositoryPath); }
            catch (ArgumentException) { return false; }
        }

        if (safeDirectoryEntry.Length == 0 || safeDirectoryEntry == "*")
            return false;

        return true;
    }

    public static async Task<string> TrustDirectoryAsync(string safeDirectoryEntry,
        CancellationToken token = default, string? gitExecutable = null,
        IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        var entry = FormatSafeDirectoryEntry(safeDirectoryEntry);
        var git = string.IsNullOrWhiteSpace(gitExecutable) ? Commands.FindGit() : gitExecutable;
        var workDir = GetSafeConfigWorkingDirectory();

        var (exitCode, stdout, _) = await Commands.RunWithResult(
            git, workDir, ["config", "--global", "--get-all", "safe.directory"], token, extraEnv: extraEnv)
            .ConfigureAwait(false);
        if (exitCode == 0)
        {
            var existing = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (existing.Any(line => string.Equals(line, entry, StringComparison.Ordinal)))
                return entry;
        }

        await Commands.Run(
            git, workDir, ["config", "--global", "--add", "safe.directory", entry], token, extraEnv: extraEnv)
            .ConfigureAwait(false);
        return entry;
    }

    private static string GetSafeConfigWorkingDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile) && Directory.Exists(userProfile))
            return userProfile;
        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory) && Directory.Exists(AppContext.BaseDirectory))
            return AppContext.BaseDirectory;
        return Environment.CurrentDirectory;
    }

    private static string StripPrefix(string value) =>
        value.StartsWith(PrefixToken, StringComparison.OrdinalIgnoreCase)
            ? value[PrefixToken.Length..]
            : value;

    private static bool IsWindowsDrivePath(string value) =>
        value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':';

    private static bool ContainsControlChar(string value) =>
        value.IndexOfAny(['\r', '\n', '\0']) >= 0;

    private static string TrimTrailingSlashes(string value, int minLength)
    {
        var end = value.Length;
        while (end > minLength && value[end - 1] == '/')
            end--;
        return end == value.Length ? value : value[..end];
    }

    private static string TrimTrailingBackslashes(string value, int minLength)
    {
        var end = value.Length;
        while (end > minLength && value[end - 1] == '\\')
            end--;
        return end == value.Length ? value : value[..end];
    }

    private static string UnwrapRepositoryAtPath(string input)
    {
        if (input.Length >= 2 && input[0] == '\'' && input[^1] == '\''
            && !input.Contains("'\\''", StringComparison.Ordinal))
            return input[1..^1];
        return UnwrapPossibleQuotedValue(input);
    }

    private static string UnwrapPossibleQuotedValue(string input)
    {
        if (input.Length == 0) return "";
        var quote = input[0];
        if (quote != '\'' && quote != '"') return input;

        var sb = new StringBuilder(input.Length);
        for (int i = 1; i < input.Length; i++)
        {
            var ch = input[i];
            if (quote == '\'')
            {
                if (ch == '\'')
                {
                    // Handle POSIX shell escaping sequence: '\'' -> '
                    if (i + 3 < input.Length && input[i + 1] == '\\' && input[i + 2] == '\'' && input[i + 3] == '\'')
                    {
                        sb.Append('\'');
                        i += 3;
                        continue;
                    }
                    return sb.ToString();
                }
                sb.Append(ch);
            }
            else
            {
                if (ch == '\\' && i + 1 < input.Length && (input[i + 1] == '"' || input[i + 1] == '\\'))
                {
                    sb.Append(input[i + 1]);
                    i++;
                    continue;
                }
                if (ch == '"')
                    return sb.ToString();
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }
}
