namespace GitX.Client;

public sealed record RemoteEndpoint(string Name, string FetchUrl, string PushUrls);

public sealed record BranchPullAction(bool Publish, BranchRef? Source, bool Rebase, bool Track)
{
    public static BranchPullAction ForPull(BranchRef source, bool rebase, bool track) =>
        new(false, source, rebase, track);

    public static BranchPullAction ForPublish() =>
        new(true, null, false, false);
}

public sealed record BranchPull(BranchRef Local, bool Rebase, RemoteEndpoint[] Remotes)
{
    public string Id => Local.FullRef + ":" + Local.Hash;

    public string PreferredRemote(IEnumerable<BranchRef> trackingBranches)
    {
        var names = Remotes.Select(r => r.Name).ToArray();
        var tracking = trackingBranches as IReadOnlyList<BranchRef> ?? trackingBranches.ToArray();
        var matches = names.Where(name =>
            tracking.Any(b => b.Remote == name && b.Name == Local.Name)).ToArray();
        var candidates = matches.Length > 0 ? matches : names;
        return candidates.Contains("origin", StringComparer.Ordinal)
            ? "origin"
            : candidates.FirstOrDefault() ?? "";
    }
}

// Each window remembers only the local tips that a successful refresh proved missing.
// Keep the refs themselves intact for other Git operations, including manually fetched PRs.
public sealed class PullSources
{
    private readonly Dictionary<(string Root, string Remote), (string Url, HashSet<(string Ref, string Tip)> Missing)> entries = [];

    public async Task Publish(Repository repo, BranchPull choice, string remote, CancellationToken token)
    {
        await repo.SyncUntrackedBranch(choice, remote, BranchPullAction.ForPublish(), token).ConfigureAwait(false);

        // A deleted branch can be recreated at exactly the old tip. A separate push URL
        // does not establish that the branch is available on the fetch remote.
        var endpoint = choice.Remotes.First(r => r.Name == remote);
        if (!endpoint.PushUrls.Split(['\r', '\n']).Contains(endpoint.FetchUrl, StringComparer.Ordinal)) return;
        lock (entries)
        {
            var key = (repo.Root, remote);
            if (!entries.TryGetValue(key, out var entry) || entry.Url != endpoint.FetchUrl) return;
            var published = $"refs/remotes/{remote}/{choice.Local.Name}";
            entry.Missing.RemoveWhere(item => item.Ref == published);
            if (entry.Missing.Count == 0) entries.Remove(key);
        }
    }

    public async Task<BranchRef[]> Load(Repository repo, BranchPull choice, CancellationToken token, string? refreshRemote = null)
    {
        var endpoints = choice.Remotes.ToDictionary(r => r.Name, StringComparer.Ordinal);
        HashSet<string>? live = null;
        if (refreshRemote != null)
        {
            if (!endpoints.TryGetValue(refreshRemote, out var endpoint))
                throw new InvalidOperationException("请重新选择远端。 / Select the remote again.");
            live = await repo.FetchPullRefs(endpoint, token).ConfigureAwait(false);
        }

        var tracking = (await repo.Branches(token).ConfigureAwait(false)).Tracking;
        token.ThrowIfCancellationRequested();
        lock (entries)
        {
            if (refreshRemote != null && live != null)
            {
                var missing = tracking.Where(b => b.Remote == refreshRemote && !live.Contains(b.FullRef))
                    .Select(b => (b.FullRef, b.Hash)).ToHashSet();
                var key = (repo.Root, refreshRemote);
                if (missing.Count == 0) entries.Remove(key);
                else entries[key] = (endpoints[refreshRemote].FetchUrl, missing);
            }

            return tracking.Where(b => b.Remote != null && endpoints.TryGetValue(b.Remote, out var endpoint)
                && (!entries.TryGetValue((repo.Root, b.Remote), out var entry)
                    || entry.Url != endpoint.FetchUrl || !entry.Missing.Contains((b.FullRef, b.Hash)))).ToArray();
        }
    }
}

public sealed partial class Repository
{
    internal async Task<RemoteEndpoint[]> RemoteEndpoints(CancellationToken token)
    {
        var names = await Names("remote", token).ConfigureAwait(false);
        var endpoints = new List<RemoteEndpoint>(names.Length);
        foreach (var name in names)
        {
            var fetchUrl = (await Git(["remote", "get-url", "--", name], token).ConfigureAwait(false)).TrimEnd('\r', '\n');
            var pushUrls = (await Git(["remote", "get-url", "--push", "--all", "--", name], token).ConfigureAwait(false)).TrimEnd('\r', '\n');
            endpoints.Add(new RemoteEndpoint(name, fetchUrl, pushUrls));
        }
        return endpoints.ToArray();
    }

    public async Task<BranchPull?> PreparePull(bool rebase, CancellationToken token = default)
    {
        var catalog = await Branches(token).ConfigureAwait(false);
        var local = catalog.Local.FirstOrDefault(b => b.Current);
        if (local == null)
            throw new InvalidOperationException("请先切换到有提交的本地分支。 / Switch to a local branch with a commit first.");
        if (local.Upstream != null) return null;
        var remotes = await RemoteEndpoints(token).ConfigureAwait(false);
        if (remotes.Length == 0)
            throw new InvalidOperationException("当前仓库没有远程仓库，请先添加远程仓库再拉取。 / No remote configured. Add a remote before pulling.");
        return new BranchPull(local, rebase, remotes);
    }

    internal async Task<HashSet<string>> FetchPullRefs(RemoteEndpoint endpoint, CancellationToken token)
    {
        var remote = endpoint.Name;
        var url = await Git(["remote", "get-url", "--", remote], token).ConfigureAwait(false);
        if (url.TrimEnd('\r', '\n') != endpoint.FetchUrl)
            throw new InvalidOperationException("远程配置已变化，请重新拉取。 / Remote settings changed. Start the pull again.");
        var prefix = $"refs/remotes/{remote}/";
        var mapping = await Git(["config", "--get-all", $"remote.{remote}.fetch"], token, allowDifference: true)
            .ConfigureAwait(false);
        // --porcelain disables recursive fetching, so keep normal fetch behavior for submodules.
        if (mapping.TrimEnd('\r', '\n') == $"+refs/heads/*:{prefix}*" &&
            (await Git(["ls-files", "--cached", "--others", "--", ".gitmodules"], token).ConfigureAwait(false)).Length == 0)
        {
            // With the standard mapping, the verbose report includes unchanged heads too.
            // Reuse this fetch to avoid a second connection and a second credential prompt.
            var (exit, output, error) = await GitResult(
                ["fetch", "--porcelain", "--verbose", "--no-prune", "--no-tags", "--", remote], token)
                .ConfigureAwait(false);
            if (exit == 0)
                return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line[(line.LastIndexOf(' ') + 1)..])
                    .ToHashSet(StringComparer.Ordinal);
            if (exit != 129) throw new IOException(GitCredentials.Message(error.Trim()));
        }

        // Verify heads separately when the fetch cannot report them. Preserve manual PR refs.
        await FetchBranches(remote, token).ConfigureAwait(false);
        var advertised = await Git(["ls-remote", "--refs", "--", remote, "refs/heads/*"], token).ConfigureAwait(false);
        return advertised.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line[(line.IndexOf('\t') + 1)..])
            .Where(name => name.StartsWith("refs/heads/", StringComparison.Ordinal))
            .Select(name => prefix + name["refs/heads/".Length..])
            .ToHashSet(StringComparer.Ordinal);
    }

    public async Task SyncUntrackedBranch(BranchPull choice, string remote, BranchPullAction action, CancellationToken token = default)
    {
        var current = await PreparePull(choice.Rebase, token).ConfigureAwait(false);
        var destination = choice.Remotes.FirstOrDefault(r => r.Name == remote);
        if (current == null || current.Id != choice.Id || destination == null || !current.Remotes.Contains(destination))
            throw new InvalidOperationException("分支、提交或远程配置已变化，请重新拉取。 / Branch, commit or remote settings changed. Start the pull again.");

        var local = choice.Local;
        if (action.Publish)
        {
            // The empty lease only permits creating a new remote branch.
            var fullRef = local.FullRef;
            await Git(["push", "--set-upstream", $"--force-with-lease={fullRef}:", "--", remote, $"{fullRef}:{fullRef}"], token)
                .ConfigureAwait(false);
            return;
        }

        if (action.Source is not { } source
            || source.Remote != remote
            || string.IsNullOrEmpty(source.Name)
            || source.FullRef != $"refs/remotes/{remote}/{source.Name}")
        {
            throw new InvalidOperationException("请重新选择远程分支。 / Select the remote branch again.");
        }

        await Git(["pull", action.Rebase ? "--rebase" : "--no-rebase", "--", remote, "refs/heads/" + source.Name], token)
            .ConfigureAwait(false);

        if (action.Track)
        {
            // A failed pull (including conflicts) must not change tracking.
            try
            {
                await SetMissingUpstream(local, source).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"拉取已完成，但设置上游失败：{ex.Message} / Pull completed, but tracking failed: {ex.Message}",
                    ex);
            }
        }
    }
}
