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
