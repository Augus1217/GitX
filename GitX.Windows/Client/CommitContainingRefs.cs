namespace GitX.Client;

public sealed record CommitContainingRefs(
    string CommitHash,
    string[] LocalBranches,
    string[] RemoteBranches,
    string[] Tags,
    DateTime? LastFetch)
{
    public int TotalCount => LocalBranches.Length + RemoteBranches.Length + Tags.Length;
    public bool IsEmpty => TotalCount == 0;

    public static CommitContainingRefs Parse(
        string commitHash,
        string raw,
        string? currentBranch = null,
        DateTime? lastFetch = null)
    {
        List<string> locals = [];
        List<string> remotes = [];
        List<string> tags = [];
        HashSet<string> seenLocals = new(StringComparer.Ordinal);
        HashSet<string> seenRemotes = new(StringComparer.Ordinal);
        HashSet<string> seenTags = new(StringComparer.Ordinal);

        foreach (var rawLine in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;
            var sep = line.IndexOf('\0');
            var refName = sep >= 0 ? line[..sep] : line;
            var symref = sep >= 0 ? line[(sep + 1)..] : "";
            // Skip symbolic refs such as refs/remotes/origin/HEAD.
            if (symref.Length > 0) continue;

            if (refName.StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                var name = refName["refs/heads/".Length..];
                if (name.Length > 0 && seenLocals.Add(name)) locals.Add(name);
            }
            else if (refName.StartsWith("refs/remotes/", StringComparison.Ordinal))
            {
                var name = refName["refs/remotes/".Length..];
                if (name.Length > 0 && seenRemotes.Add(name)) remotes.Add(name);
            }
            else if (refName.StartsWith("refs/tags/", StringComparison.Ordinal))
            {
                var name = refName["refs/tags/".Length..];
                if (name.Length > 0 && seenTags.Add(name)) tags.Add(name);
            }
        }

        locals.Sort((a, b) =>
        {
            if (!string.IsNullOrEmpty(currentBranch))
            {
                bool aCurr = string.Equals(a, currentBranch, StringComparison.Ordinal);
                bool bCurr = string.Equals(b, currentBranch, StringComparison.Ordinal);
                if (aCurr != bCurr) return aCurr ? -1 : 1;
            }
            return StringComparer.OrdinalIgnoreCase.Compare(a, b);
        });
        remotes.Sort(StringComparer.OrdinalIgnoreCase);
        // Preserve git for-each-ref --sort=-creatordate order for tags (newest first).

        return new CommitContainingRefs(
            commitHash,
            [.. locals],
            [.. remotes],
            [.. tags],
            lastFetch);
    }
}

public sealed record CommitContainingRefsResult(CommitContainingRefs? Refs, string? Error)
{
    public bool Succeeded => Refs != null && Error == null;
}

public sealed partial class Repository
{
    public async Task<CommitContainingRefsResult> QueryContainingRefsAsync(
        string commitHash,
        string? currentBranch = null,
        CancellationToken token = default)
    {
        var hash = (commitHash ?? "").Trim();
        if (hash.Length is < 4 or > 64 || !hash.All(char.IsAsciiHexDigit))
            return new CommitContainingRefsResult(null, "无效的提交哈希。 / Invalid commit hash.");

        try
        {
            var (exitCode, stdout, stderr) = await GitResult([
                "for-each-ref",
                "--sort=-creatordate",
                "--contains=" + hash,
                "--format=%(refname)%00%(symref)",
                "refs/heads",
                "refs/remotes",
                "refs/tags"
            ], token).ConfigureAwait(false);

            if (exitCode != 0)
            {
                var reason = string.IsNullOrWhiteSpace(stderr)
                    ? $"git for-each-ref failed (exit code {exitCode})"
                    : stderr.Trim();
                return new CommitContainingRefsResult(null, reason);
            }

            DateTime? lastFetch = null;
            try { lastFetch = await LastFetch(token).ConfigureAwait(false); }
            catch { }

            var parsed = CommitContainingRefs.Parse(hash, stdout, currentBranch, lastFetch);
            return new CommitContainingRefsResult(parsed, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new CommitContainingRefsResult(null, ex.Message);
        }
    }
}
