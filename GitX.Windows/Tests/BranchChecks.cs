using System.Diagnostics;
using System.Text;
using GitX.Client;

internal static class BranchChecks
{
    private static async Task<string> ReadGit(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new Exception($"{string.Join(" ", arguments)}: {stderr.Trim()}");
        return stdout;
    }

    private static async Task<bool> Rejects<T>(Func<Task> action) where T : Exception
    {
        try { await action(); return false; }
        catch (T) { return true; }
    }

    public static async Task Run(string root, Func<string[], Task> git, Action<bool, string> check)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, ".git", "分支 test")).FullName;
        Task RunGit(params string[] args) => git(["-C", path, .. args]);
        await RunGit("init", "-q", "-b", "main");
        await RunGit("config", "user.name", "GitX Tester");
        await RunGit("config", "user.email", "gitx@example.invalid");
        await RunGit("config", "commit.gpgsign", "false");
        await RunGit("config", "branch.autoSetupMerge", "always");
        var file = Path.Combine(path, "notes.txt");
        await File.WriteAllTextAsync(file, "base");
        await RunGit("add", "notes.txt");
        await RunGit("commit", "-qm", "base");
        await RunGit("init", "--bare", "-q", "-b", "main", "server.git");
        await RunGit("remote", "add", "team/fork", "server.git");
        await RunGit("remote", "add", "origin", ".");
        await RunGit("push", "-q", "server.git", "HEAD:refs/heads/feat/demo");
        await RunGit("update-ref", "refs/remotes/origin/feat/demo", "HEAD");
        await RunGit("update-ref", "refs/remotes/team/fork/pr/14", "HEAD");
        var repo = await Repository.Open(path, default);
        await repo.FetchBranches("team/fork", default);
        await RunGit("symbolic-ref", "refs/remotes/team/fork/HEAD", "refs/remotes/team/fork/feat/demo");
        var branches = await repo.Branches(default);
        var source = branches.Tracking.Single(b => b.Label == "team/fork/feat/demo");
        check(source.Name == "feat/demo" && branches.Tracking.Length == 3 && await repo.LastFetch(default) != null,
            "slash remote, no symbolic HEAD, manual PR ref retained and fetch time recorded");
        await File.WriteAllTextAsync(file, "local");
        await RunGit("commit", "-qam", "local");
        await RunGit("branch", "--no-track", source.Label);
        await RunGit("branch", "--no-track", "feat/demo");
        var names = await repo.Names("local", default);
        foreach (var invalid in new[] { "", "MAIN", "feat", "feat/demo/more", "-bad", "a..b", "a b", "@{-1}", "HEAD" })
            check(await Rejects<ArgumentException>(() => repo.ValidateBranchName(invalid, names, default)), "reject name '" + invalid + "'");
        await repo.ValidateBranchName("feature/测试", names, default);
        var collision = await repo.Branches(default);
        var untracked = collision.Local.Single(b => b.Name == "feat/demo");
        check(collision.AutomaticLocal(source) == null, "name alone never implies tracking");
        await repo.SetMissingUpstream(untracked, source);
        var tracked = await repo.Branches(default);
        var other = branches.Tracking.Single(b => b.Remote == "origin");
        check(tracked.AutomaticLocal(source)?.Name == "feat/demo" && tracked.AutomaticLocal(other) == null &&
            await Rejects<InvalidOperationException>(() => repo.SetMissingUpstream(untracked, other)), "preserve existing tracking with stale selection");
        var nextSource = branches.Tracking.Single(b => b.Name == "pr/14");
        check(BranchRef.SuggestedLocalName(source.Name, source, nextSource) == "pr/14"
            && BranchRef.SuggestedLocalName("my-work", source, nextSource) == "my-work"
            && BranchRef.SuggestedLocalName("my-work", source, null) == "my-work",
            "remote selection only updates an untouched name");
        string sibling = Path.Combine(path, "occupied");
        await repo.AddTree(sibling, null, "feat/demo", false);
        var occupied = (await repo.Worktrees(default)).Single(w => w.Occupies("feat/demo"));
        check(occupied.Path == (await Repository.Open(sibling, default)).Root && tracked.AutomaticLocal(source)?.Name == occupied.Branch,
            "unique upstream points to the existing worktree");
        await repo.ManageTree(occupied, "remove");
        await repo.AddTree(sibling, null, "HEAD", true);
        var detached = (await repo.Worktrees(default)).Single(w => w.Detached);
        check(!detached.Occupies(detached.Branch), "detached worktree does not occupy a branch named after its short hash");
        await repo.ManageTree(detached, "remove");
        await repo.CreateBranch("plain", false, source, track: false);
        await repo.CreateBranch("pinned", false, commit: source.Hash[..10]);
        var after = await repo.Branches(default);
        check(after.Local.Single(b => b.Name == "plain") is { Upstream: null } plain && plain.Hash == source.Hash &&
            after.Local.Single(b => b.Name == "pinned").Hash == source.Hash &&
            await Rejects<ArgumentException>(() => repo.BranchCommit("HEAD~1", default)), "no-track opt-out, explicit ref and commit preview");
        await File.WriteAllTextAsync(file, "unsaved");
        check(await Rejects<IOException>(() => repo.CreateBranch("retry", true, source)), "checkout blocked by local edits");
        await repo.CreateBranch("retry", false, source);
        check((await repo.Status(default)).Branch == "main" && await File.ReadAllTextAsync(file) == "unsaved"
            && (await repo.Branches(default)).AutomaticLocal(source) == null, "retry without checkout keeps edits and multiple upstream matches require confirmation");
        await RunGit("restore", "notes.txt");
        await RunGit("push", "-q", "server.git", "HEAD:refs/heads/feat/demo");
        await repo.FetchBranches("team/fork", default, source);
        await repo.CreateBranch("alias", true, source);
        var active = (await repo.Branches(default)).Local.Single(b => b.Current);
        check(active.Name == "alias" && active.Upstream == source.FullRef && active.Subject == "local",
            "fetch selected latest tip and switch with tracking despite ambiguous short name");
        var plan = await repo.PreparePush(default);
        check(plan.NeedsChoice && plan.UpstreamLabel == "team/fork/feat/demo" && plan.SameNameLabel == "team/fork/alias"
            && await Rejects<InvalidOperationException>(() => repo.Push("team/fork", "alias", false, false)),
            "mismatched branch requires an explicit target");
        await RunGit("commit", "-qm", "ahead", "--allow-empty");
        check(await Rejects<InvalidOperationException>(() => repo.Push(plan, PushDestination.Upstream, false, false)),
            "reject confirmation after the tip changes");
        var latest = await repo.PreparePush(default);
        await repo.Push(latest, PushDestination.Upstream, false, true);
        await RunGit("--git-dir=server.git", "show-ref", "--verify", "--quiet", "refs/heads/feat/demo");
        var pushed = await repo.Branches(default);
        check(pushed.Tracking.Single(b => b.FullRef == source.FullRef).Hash == latest.Tip &&
            !pushed.Tracking.Any(b => b.Label == latest.SameNameLabel), "lease push only to upstream");
        await RunGit("tag", "push-test");
        await repo.Push(latest, PushDestination.CreateSameName, true, false);
        await RunGit("--git-dir=server.git", "show-ref", "--verify", "--quiet", "refs/tags/push-test");
        check((await repo.Branches(default)).Tracking.Single(b => b.Label == latest.SameNameLabel).Hash == latest.Tip
            && (await repo.PreparePush(default)).Upstream == source.FullRef, "publish same-name branch with tags without changing upstream");
        await RunGit("commit", "-qm", "later", "--allow-empty");
        var next = await repo.PreparePush(default);
        check(await Rejects<IOException>(() => repo.Push(next, PushDestination.CreateSameName, false, true)),
            "create-only push cannot update an existing remote branch");
        await repo.Action("detach", source.Label);
        check((await repo.Status(default)).Head == latest.Tip &&
            await Rejects<InvalidOperationException>(() => repo.PreparePush(default)), "explicit detached checkout and push guard");
        await repo.Action("switch", "alias");
        await RunGit("--git-dir=server.git", "update-ref", "-d", "refs/heads/feat/demo");
        check(await Rejects<IOException>(() => repo.FetchBranches("team/fork", default, source)), "deleted remote source fails explicit fetch");

        await RunBranchPullChecks(root, git, check);
        await RunRejectedPushChecks(root, git, check);
    }

    private static async Task<Repository> MakeTempRepo(string root, string label, Func<string[], Task> git)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, ".git", label)).FullName;
        async Task RunGit(params string[] args) => await git(["-C", path, .. args]);
        await RunGit("init", "-q", "-b", "main");
        await RunGit("config", "user.name", "GitX Tester");
        await RunGit("config", "user.email", "gitx@example.invalid");
        await RunGit("config", "commit.gpgsign", "false");
        await RunGit("config", "core.autocrlf", "false");
        await RunGit("config", "core.hooksPath", ".git/empty-hooks");
        await RunGit("commit", "-qm", "base", "--allow-empty");
        return await Repository.Open(path, default);
    }

    private static async Task RunBranchPullChecks(string root, Func<string[], Task> git, Action<bool, string> check)
    {
        // Case 1: no remotes configured
        var noRemoteRepo = await MakeTempRepo(root, "pull-no-remote", git);
        check(await Rejects<InvalidOperationException>(() => noRemoteRepo.PreparePull(false)),
            "PreparePull fails when no remotes are configured");

        // Case 2: pull from explicit remote with track=true and track=false
        foreach (bool track in new[] { true, false })
        {
            var repo = await MakeTempRepo(root, track ? "pull-track-on" : "pull-track-off", git);
            Task RunGit(params string[] args) => git(["-C", repo.Root, .. args]);
            await RunGit("init", "--bare", "-q", "source.git");
            await RunGit("remote", "add", "team/fork", "source.git");
            await RunGit("switch", "-q", "-c", "source");
            await RunGit("commit", "-qm", "incoming", "--allow-empty");
            await RunGit("push", "-q", "source.git", "HEAD:refs/heads/feature/demo");
            await RunGit("switch", "-q", "main");
            await repo.FetchBranches("team/fork", default);

            var choice = await repo.PreparePull(rebase: track);
            check(choice != null && choice.Rebase == track, $"PreparePull prompts untracked branch (track={track})");
            var source = (await repo.Branches(default)).Tracking.Single(b => b.Remote == "team/fork" && b.Name == "feature/demo");
            await repo.SyncUntrackedBranch(choice!, "team/fork", BranchPullAction.ForPull(source, choice!.Rebase, track));

            var local = (await repo.Branches(default)).Local.Single(b => b.Current);
            check(local.Hash == source.Hash && (local.Upstream == source.FullRef) == track,
                $"SyncUntrackedBranch pulls and only tracks when requested (track={track})");
            var nextChoice = await repo.PreparePull(false);
            check((nextChoice == null) == track,
                $"subsequent PreparePull matches tracking state (track={track})");
        }

        // A non-pruning fetch leaves local refs for deleted heads and manually fetched PRs.
        var refreshRepo = await MakeTempRepo(root, "pull-refresh", git);
        Task RefreshGit(params string[] args) => git(["-C", refreshRepo.Root, .. args]);
        await RefreshGit("init", "--bare", "-q", "-b", "release", "remote.git");
        await RefreshGit("remote", "add", "team/fork", "remote.git");
        await RefreshGit("push", "-q", "remote.git", "HEAD:refs/heads/main", "HEAD:refs/heads/feature/live");
        await refreshRepo.FetchBranches("team/fork", default);
        await RefreshGit("--git-dir=remote.git", "update-ref", "-d", "refs/heads/main");
        await RefreshGit("update-ref", "refs/remotes/team/fork/pr/14", "HEAD");
        await RefreshGit("push", "-q", "remote.git", "HEAD:refs/tags/main");
        var sources = new PullSources();
        var refreshChoice = (await refreshRepo.PreparePull(false))!;
        Task<BranchRef[]> RefreshSources() => sources.Load(refreshRepo, refreshChoice, default, "team/fork");
        var refreshed = await RefreshSources();
        check(refreshed is [{ Remote: "team/fork", Name: "feature/live" }],
            "pull refresh offers only live remote heads, even with a same-name tag");
        var retained = (await refreshRepo.Branches(default)).Tracking;
        check(retained.Any(b => b.Name == "pr/14") && retained.Any(b => b.Name == "main"),
            "pull refresh leaves local tracking refs and manually fetched PRs intact");
        var reopened = await Repository.Open(refreshRepo.Root, default);
        var reopenedChoice = (await reopened.PreparePull(true))!;
        check(await sources.Load(reopened, reopenedChoice, default) is [{ Name: "feature/live" }],
            "reopening pull for the same repository keeps deleted heads and manual PR refs out of the picker");
        await RefreshGit("push", "-q", "remote.git", "HEAD:refs/heads/main");
        check((await RefreshSources()).Any(b => b.Name == "main")
              && (await sources.Load(reopened, reopenedChoice, default)).Any(b => b.Name == "main"),
            "refresh restores a recreated branch even at its former tip");
        await RefreshGit("--git-dir=remote.git", "update-ref", "-d", "refs/heads/main");
        await RefreshGit("--git-dir=remote.git", "update-ref", "-d", "refs/heads/feature/live");
        check((await RefreshSources()).Length == 0,
            "a standard fetch excludes the last deleted head even when a tag remains");

        await RefreshGit("config", "--add", "remote.team/fork.fetch", "+refs/pull/*/head:refs/remotes/team/fork/pr/*");
        await RefreshGit("push", "-q", "remote.git", "HEAD:refs/pull/15/head", "HEAD:refs/heads/feature/live");
        var custom = await RefreshSources();
        check(custom is [{ Name: "feature/live" }] && (await refreshRepo.Branches(default)).Tracking.Any(b => b.Name == "pr/15"),
            "custom PR mappings are fetched but are not pullable branch heads");
        await RefreshGit("--git-dir=remote.git", "update-ref", "-d", "refs/heads/feature/live");
        check((await RefreshSources()).Length == 0,
            "an empty remote leaves no pull source after refresh");
        check((await sources.Load(reopened, reopenedChoice, default)).Length == 0,
            "reopening an empty remote does not resurrect the last source");
        var otherRepo = await MakeTempRepo(root, "other-pull-refresh", git);
        await git(["-C", otherRepo.Root, "remote", "add", "team/fork", "remote.git"]);
        await git(["-C", otherRepo.Root, "fetch", "-q", refreshRepo.Root, "HEAD:refs/remotes/team/fork/main"]);
        var otherChoice = (await otherRepo.PreparePull(false))!;
        check(await sources.Load(otherRepo, otherChoice, default) is [{ Name: "main" }],
            "a missing head does not hide an identical ref in another repository");

        await RefreshGit("remote", "set-url", "--push", "team/fork", "missing.git");
        var unavailable = (await refreshRepo.PreparePull(false))!;
        check(await Rejects<IOException>(() => sources.Publish(refreshRepo, unavailable, "team/fork", default))
              && (await sources.Load(refreshRepo, unavailable, default)).Length == 0,
            "failed publish does not release cached exclusions");
        await RefreshGit("config", "--unset", "remote.team/fork.pushurl");
        await sources.Publish(refreshRepo, refreshChoice, "team/fork", default);
        await RefreshGit("switch", "-q", "-c", "another", "--no-track");
        var another = (await refreshRepo.PreparePull(false))!;
        check(await sources.Load(refreshRepo, another, default) is [{ Name: "main" }],
            "publishing at the same tip restores only that source for the next untracked branch");
        await RefreshGit("--git-dir=remote.git", "update-ref", "-d", "refs/heads/main");
        await sources.Load(refreshRepo, another, default, "team/fork");
        await RefreshGit("switch", "-q", "main");
        await RefreshGit("branch", "--unset-upstream");
        await RefreshGit("remote", "add", "second", "remote.git");
        await RefreshGit("update-ref", "refs/remotes/second/main", "HEAD");
        var both = (await refreshRepo.PreparePull(false))!;
        var candidates = await sources.Load(refreshRepo, both, default);
        check(candidates is [{ Remote: "second", Name: "main" }] && both.PreferredRemote(candidates) == "second",
            "cached exclusions do not affect other remotes or select a stale default");
        await RefreshGit("commit", "--allow-empty", "-qm", "new tip");
        await RefreshGit("update-ref", "refs/remotes/team/fork/main", "HEAD");
        check((await sources.Load(refreshRepo, both, default)).Any(b => b.Remote == "team/fork" && b.Name == "main"),
            "a new tracking tip is not hidden by a previous refresh");
        await RefreshGit("remote", "set-url", "team/fork", "other.git");
        var changed = (await refreshRepo.PreparePull(false))!;
        check((await sources.Load(refreshRepo, changed, default)).Any(b => b.Name == "feature/live"),
            "changing a remote URL invalidates its cached exclusions");

        // Case 3: failed pull & branch switch do not alter tracking
        var staleRepo = await MakeTempRepo(root, "pull-stale", git);
        Task StaleGit(params string[] args) => git(["-C", staleRepo.Root, .. args]);
        await StaleGit("remote", "add", "origin", ".");
        await StaleGit("update-ref", "refs/remotes/origin/missing", "HEAD");
        var staleChoice = (await staleRepo.PreparePull(false))!;
        var missingSource = (await staleRepo.Branches(default)).Tracking.Single(b => b.Name == "missing");
        check(await Rejects<IOException>(() => staleRepo.SyncUntrackedBranch(
                staleChoice, "origin", BranchPullAction.ForPull(missingSource, false, true))),
            "failed pull does not set upstream");
        check((await staleRepo.PreparePull(false))?.Id == staleChoice.Id,
            "failed pull leaves untracked branch unchanged");
        await StaleGit("switch", "-q", "-c", "other");
        check(await Rejects<InvalidOperationException>(() => staleRepo.SyncUntrackedBranch(
                staleChoice, "origin", BranchPullAction.ForPull(missingSource, false, true))),
            "SyncUntrackedBranch rejects stale branch switch");

        // Case 4: PreferredRemote, changed remote URL rejection, and empty-lease publish safety
        var pubRepo = await MakeTempRepo(root, "pull-publish", git);
        Task PubGit(params string[] args) => git(["-C", pubRepo.Root, .. args]);
        await PubGit("init", "--bare", "-q", "destination.git");
        await PubGit("remote", "add", "fork", "destination.git");
        await PubGit("remote", "add", "origin", ".");
        await PubGit("update-ref", "refs/remotes/fork/main", "HEAD");
        await PubGit("commit", "-qm", "second", "--allow-empty");
        var pubChoice = (await pubRepo.PreparePull(false))!;
        var tracking = (await pubRepo.Branches(default)).Tracking;
        check(pubChoice.PreferredRemote(tracking) == "fork",
            "PreferredRemote prefers remote with same-name tracking branch");

        await PubGit("remote", "set-url", "fork", ".");
        check(await Rejects<InvalidOperationException>(() => pubRepo.SyncUntrackedBranch(
                pubChoice, "fork", BranchPullAction.ForPublish())),
            "publish rejects changed remote URL");

        await PubGit("remote", "set-url", "fork", "destination.git");
        await PubGit("push", "-q", "destination.git", "HEAD~1:refs/heads/main");
        check(await Rejects<IOException>(() => pubRepo.SyncUntrackedBranch(
                pubChoice, "fork", BranchPullAction.ForPublish())),
            "empty-lease publish does not overwrite an existing remote branch");

        await PubGit("update-ref", "-d", "refs/remotes/fork/main");
        await PubGit("--git-dir=destination.git", "update-ref", "-d", "refs/heads/main");
        await pubRepo.SyncUntrackedBranch(pubChoice, "fork", BranchPullAction.ForPublish());
        var pubLocal = (await pubRepo.Branches(default)).Local.Single(b => b.Current);
        check(pubLocal.Upstream == "refs/remotes/fork/main" && pubLocal.Hash == pubChoice.Local.Hash,
            "empty-lease publish creates new remote branch and sets upstream");
    }

    private static async Task RunRejectedPushChecks(string root, Func<string[], Task> git, Action<bool, string> check)
    {
        async Task<Repository> SetupDiverged(string label, bool conflict = false)
        {
            var repo = await MakeTempRepo(root, label, git);
            Task RunGit(params string[] args) => git(["-C", repo.Root, .. args]);
            await RunGit("init", "--bare", "-q", "server.git");
            await RunGit("remote", "add", "origin", "server.git");
            await RunGit("push", "-q", "-u", "origin", "main");
            await RunGit("clone", "-q", "-b", "main", "server.git", "peer");
            foreach (var side in new[] { "peer", "local" })
            {
                var dir = side == "peer" ? Path.Combine(repo.Root, "peer") : repo.Root;
                var file = conflict ? "same.txt" : side + ".txt";
                await File.WriteAllTextAsync(Path.Combine(dir, file), side);
                await git(["-C", dir, "add", file]);
                await git(["-C", dir, "-c", "user.name=Tester", "-c", "user.email=test@example.invalid",
                    "-c", "commit.gpgsign=false", "commit", "-qm", side]);
            }
            await git(["-C", Path.Combine(repo.Root, "peer"), "push", "-q", "origin", "main"]);
            return repo;
        }

        // All 4 combinations: (rebase: false/true) x (retry: false/true)
        foreach (bool rebase in new[] { false, true })
        foreach (bool retry in new[] { false, true })
        {
            var repo = await SetupDiverged($"rej-rb{rebase}-rt{retry}");
            Task RunGit(params string[] args) => git(["-C", repo.Root, .. args]);
            if (rebase) await RunGit("fetch", "-q", "origin");
            var serverBefore = await ReadGit(repo.Root, "--git-dir=server.git", "rev-parse", "main");
            RejectedPushInfo? rejection = null;
            var plan = await repo.PreparePush(default);
            try { await repo.Push(plan, PushDestination.Normal, false, false, "origin"); }
            catch (RejectedPushException ex) { rejection = ex.Info; }
            check(rejection != null && rejection.Destination == "origin/main",
                $"diverged push throws RejectedPushException (rebase={rebase}, retry={retry})");

            await repo.UpdateRejectedPush(rejection!, rebase, retry);
            var serverAfter = await ReadGit(repo.Root, "--git-dir=server.git", "rev-parse", "main");
            var localHead = (await repo.Status(default)).Head;
            var parents = (await ReadGit(repo.Root, "log", "-1", "--format=%P")).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            check(serverAfter.Trim() == (retry ? localHead : serverBefore.Trim())
                  && parents.Length == (rebase ? 1 : 2)
                  && File.Exists(Path.Combine(repo.Root, "peer.txt"))
                  && File.Exists(Path.Combine(repo.Root, "local.txt")),
                $"UpdateRejectedPush handles rebase={rebase}, retry={retry} cleanly");
        }

        // Conflict stops push & stale branch switch rejected
        var conflictRepo = await SetupDiverged("rej-conflict", conflict: true);
        Task ConfGit(params string[] args) => git(["-C", conflictRepo.Root, .. args]);
        var remoteBeforeConflict = (await ReadGit(conflictRepo.Root, "--git-dir=server.git", "rev-parse", "main")).Trim();
        RejectedPushInfo? conflictRej = null;
        try { await conflictRepo.Push(await conflictRepo.PreparePush(default), PushDestination.Normal, false, false, "origin"); }
        catch (RejectedPushException ex) { conflictRej = ex.Info; }
        check(conflictRej != null, "conflict repo throws RejectedPushException");
        await ConfGit("switch", "-q", "-c", "other");
        check(await Rejects<InvalidOperationException>(() => conflictRepo.UpdateRejectedPush(conflictRej!, false, true)),
            "UpdateRejectedPush rejects stale branch switch");
        await ConfGit("switch", "-q", "main");
        check(await Rejects<IOException>(() => conflictRepo.UpdateRejectedPush(conflictRej!, false, true)),
            "UpdateRejectedPush stops on conflict");
        var remoteAfterConflict = (await ReadGit(conflictRepo.Root, "--git-dir=server.git", "rev-parse", "main")).Trim();
        check((await conflictRepo.Status(default)).Changes.Any(c => c.Conflict)
              && remoteAfterConflict == remoteBeforeConflict,
            "conflicted rejected push leaves remote untouched and marks conflict");

        // Mismatched upstream retains destination & rejects changed remote URL
        var mismatchRepo = await SetupDiverged("rej-mismatch");
        Task MisGit(params string[] args) => git(["-C", mismatchRepo.Root, .. args]);
        await MisGit("branch", "-m", "feature/local");
        var misPlan = await mismatchRepo.PreparePush(default);
        RejectedPushInfo? misRej = null;
        try { await mismatchRepo.Push(misPlan, PushDestination.Upstream, false, false); }
        catch (RejectedPushException ex) { misRej = ex.Info; }
        check(misRej != null && misRej.Destination == "origin/main" && misRej.Source.Local == "feature/local",
            "mismatched upstream rejected push preserves target remote branch");
        await MisGit("remote", "set-url", "origin", "peer");
        check(await Rejects<InvalidOperationException>(() => mismatchRepo.UpdateRejectedPush(misRej!, false, true)),
            "UpdateRejectedPush rejects changed remote URL");
        await MisGit("remote", "set-url", "origin", "server.git");
        await mismatchRepo.UpdateRejectedPush(misRej!, false, true);
        var misRemoteHead = (await ReadGit(mismatchRepo.Root, "--git-dir=server.git", "rev-parse", "refs/heads/main")).Trim();
        check(misRemoteHead == (await mismatchRepo.Status(default)).Head,
            "mismatched upstream rejected push retries onto original target branch");

        await TestForceDeleteUnmergedBranch(root, git, check);
    }

    private static async Task TestForceDeleteUnmergedBranch(string root, Func<string[], Task> git, Action<bool, string> check)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, ".git", "force-delete-branch")).FullName;
        Task RunGit(params string[] args) => git(["-C", dir, .. args]);
        await RunGit("init", "-q", "-b", "main");
        await RunGit("config", "user.name", "GitX Tester");
        await RunGit("config", "user.email", "gitx@example.invalid");
        await RunGit("config", "commit.gpgsign", "false");
        await RunGit("commit", "--allow-empty", "-qm", "base");
        await RunGit("branch", "merged");
        await RunGit("checkout", "-q", "-b", "feat/demo");
        await RunGit("commit", "--allow-empty", "-qm", "unique");
        await RunGit("checkout", "-q", "main");

        var repo = await Repository.Open(dir, default);
        await repo.DeleteBranchAsync("merged", force: false);
        var afterMergedDelete = await repo.Names("local", default);
        check(!afterMergedDelete.Contains("merged"), "merged branch deletes cleanly without force");

        UnmergedBranchDeleteException? caught = null;
        try { await repo.DeleteBranchAsync("feat/demo", force: false); }
        catch (UnmergedBranchDeleteException ex) { caught = ex; }
        var stillThere = await repo.Names("local", default);
        check(caught != null && caught.BranchName == "feat/demo" && stillThere.Contains("feat/demo"),
            "unmerged branch delete throws UnmergedBranchDeleteException and leaves branch intact");

        await repo.DeleteBranchAsync("feat/demo", force: true);
        var afterForceDelete = await repo.Names("local", default);
        check(!afterForceDelete.Contains("feat/demo"), "force delete removes unmerged local branch");

        check(await Rejects<IOException>(() => repo.DeleteBranchAsync("missing", force: false)),
            "deleting missing branch throws IOException instead of UnmergedBranchDeleteException");
        check(await Rejects<IOException>(() => repo.DeleteBranchAsync("main", force: false)),
            "deleting checked-out branch throws IOException instead of UnmergedBranchDeleteException");

        check(Repository.IsUnmergedBranchDeleteError("error: the branch 'feat/demo' is not fully merged.\n", "feat/demo"),
            "IsUnmergedBranchDeleteError matches standard C-locale message");
        check(!Repository.IsUnmergedBranchDeleteError("error: the branch 'other' is not fully merged.\n", "feat/demo")
              && !Repository.IsUnmergedBranchDeleteError("error: branch 'feat/demo' not found.\n", "feat/demo")
              && !Repository.IsUnmergedBranchDeleteError(null, "feat/demo")
              && !Repository.IsUnmergedBranchDeleteError("", "feat/demo"),
            "IsUnmergedBranchDeleteError rejects mismatched or empty errors");
    }
}
