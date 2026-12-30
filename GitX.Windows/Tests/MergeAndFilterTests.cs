using System.Net;
using System.Net.Http;
using System.Text.Json;
using GitX.Client;

internal static class MergeAndFilterTests
{
    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline", new IOException("No network"));
    }

    public static async Task Run(string root, string bridge, Func<string[], Task> git, Action<bool, string> check)
    {
        TestFilteredCommitAndSettings(root, check);
        TestStageTrackedUnit(check);
        await TestStageTrackedEndToEnd(root, bridge, check);
        TestGitHubProjectAndRecords(check);
        await TestOfflineCacheScope(root, check);
        TestOverlappingVirtualMergeLayout(check);
        TestBranchMergeFilter(check);
        await TestGitMergeAnalysisEndToEnd(root, bridge, check);
        await TestCommitContainingRefsUnitAndEndToEnd(root, bridge, check);
        await TestDetachedHeadLeaveGuardEndToEnd(root, bridge, check);
        await TestPreCommitRiskUnitAndEndToEnd(root, bridge, check);
    }

    private static void TestFilteredCommitAndSettings(string root, Action<bool, string> check)
    {
        var login = new Change("src/Login.cs", null, 'M', true);
        var hidden = new Change("src/hidden file.cs", null, 'M', true);
        var snap = new Snapshot("main", "1111111111111111111111111111111111111111", [login, hidden]);

        check(FilteredCommit.Evaluate(snap, "   ", [login, hidden], _ => "Default", "staging", false, false) == null,
            "whitespace filter produces no filtered commit review");
        check(FilteredCommit.Evaluate(snap, "src/", [login, hidden], _ => "Default", "staging", false, false) == null,
            "matching filter produces no filtered commit review");

        var review = FilteredCommit.Evaluate(snap, "  LOGIN  ", [login, hidden], _ => "Default", "staging", false, false);
        check(review != null && review.TotalFileCount == 2 && review.HiddenPaths.SequenceEqual(["src/hidden file.cs"]),
            "filtered commit review detects hidden files case-insensitively");

        var same = FilteredCommit.Evaluate(snap, "login", [login, hidden], _ => "Default", "staging", false, false);
        check(review != null && same != null && review.ScopeMatches(same),
            "ScopeMatches accepts identical commit scope");
        check(review != null && !review.ScopeMatches(review with { Amend = true }),
            "ScopeMatches rejects changed amend flag");
        check(review != null && !review.ScopeMatches(review with { Push = true }),
            "ScopeMatches rejects changed push flag");
        check(review != null && !review.ScopeMatches(review with { Branch = "other" }),
            "ScopeMatches rejects changed branch");
        check(review != null && !review.ScopeMatches(review with { Head = "2222222222222222222222222222222222222222" }),
            "ScopeMatches rejects changed head");
        check(review != null && !review.ScopeMatches(review with { Mode = "changelists" }),
            "ScopeMatches rejects changed mode");
        check(review != null && !review.ScopeMatches(review with { Files = [login] }),
            "ScopeMatches rejects changed files");

        var stateDir = Path.Combine(root, ".git", "settings-merge-filter");
        Directory.CreateDirectory(stateDir);
        var legacyFile = Path.Combine(stateDir, "legacy.json");
        File.WriteAllText(legacyFile, "{}");
        var legacy = WorkspaceState.Load(legacyFile);
        check(legacy.ConfirmFilteredCommit
              && legacy.MergeDisplay.Enabled
              && legacy.MergeDisplay.Github
              && legacy.MergeDisplay.Lines
              && legacy.MergeDisplay.Numbers
              && legacy.MergeDisplay.Methods
              && !legacy.MergeDisplay.HideMerged,
            "legacy workspace.json defaults confirmFilteredCommit and mergeDisplay properly");

        legacy.ConfirmFilteredCommit = false;
        legacy.MergeDisplay = legacy.MergeDisplay with { Lines = false, HideMerged = true };
        var savedFile = Path.Combine(stateDir, "saved.json");
        legacy.Save(savedFile);
        var reloaded = WorkspaceState.Load(savedFile);
        check(!reloaded.ConfirmFilteredCommit && reloaded.MergeDisplay == legacy.MergeDisplay,
            "workspace.json round-trips confirmFilteredCommit and mergeDisplay");
    }

    private static void TestStageTrackedUnit(Action<bool, string> check)
    {
        var project = new Project { Root = "/repo" };
        project.Assignments["secret.env"] = Project.Protected;
        project.Assignments["private-dir\\"] = Project.Protected;
        project.Assignments["old-name.txt"] = Project.Protected;

        check(project.IsPathProtected("secret.env"), "IsPathProtected matches exact file");
        check(project.IsPathProtected("private-dir/nested/config.json"), "IsPathProtected normalizes directory prefix");
        check(project.IsPathProtected("old-name.txt"), "IsPathProtected matches original rename path");
        check(!project.IsPathProtected("public/file.txt"), "IsPathProtected allows unrelated path");

        var head = new string('a', 40);
        var stagedRename = new Change("new-name.txt", "old-name.txt", 'R', true);
        var unstagedAfterRename = new Change("new-name.txt", null, 'M', false);
        var mod = new Change("src/app.cs", null, 'M', false);
        var del = new Change("src/old.cs", null, 'D', false);
        var guarded = new Change("private-dir/a.txt", null, 'M', false);
        var untracked = new Change("debug.log", null, '?', false);
        var conflict = new Change("merge.txt", null, 'U', false);

        var snap = new Snapshot("main", head, [stagedRename, unstagedAfterRename, mod, del, guarded, untracked, conflict]);
        var review = StageTracked.Evaluate(snap, project, "app", _ => "Default");
        check(review.ModifiedFiles.Select(c => c.Path).SequenceEqual(["src/app.cs"]),
            "StageTracked classifies modified tracked files");
        check(review.DeletedFiles.Select(c => c.Path).SequenceEqual(["src/old.cs"]),
            "StageTracked classifies deleted tracked files");
        check(review.ProtectedFiles.Select(c => c.Path).SequenceEqual(["new-name.txt", "private-dir/a.txt"]),
            "StageTracked protects renamed origin and directory prefix");
        check(review.UntrackedFiles.Select(c => c.Path).SequenceEqual(["debug.log"]),
            "StageTracked excludes untracked files");
        check(review.ConflictedFiles.Select(c => c.Path).SequenceEqual(["merge.txt"]),
            "StageTracked excludes conflicted files");
        check(review.HiddenToStagePaths.SequenceEqual(["src/old.cs"]),
            "StageTracked reports hidden files to stage under filter");
        check(review.CanStage && review.TotalToStageCount == 2 && review.ExcludedCount == 4,
            "StageTracked counts staged and excluded groups");

        var same = StageTracked.Evaluate(snap, project, "missing", _ => "Default");
        check(review.ScopeMatches(same), "StageTracked ScopeMatches ignores filter text only");
        check(!review.ScopeMatches(review with { Branch = "other" }), "StageTracked ScopeMatches rejects branch change");
        check(!review.ScopeMatches(review with { Head = new string('b', 40) }), "StageTracked ScopeMatches rejects head change");

        var onlyUntracked = new Snapshot("main", head, [untracked, guarded]);
        var emptyReview = StageTracked.Evaluate(onlyUntracked, project, "", _ => "Default");
        check(!emptyReview.CanStage && emptyReview.HasAnythingToReview && emptyReview.ExcludedCount == 2,
            "StageTracked marks untracked/protected-only review as non-stageable");
    }

    private static async Task TestStageTrackedEndToEnd(string root, string bridge, Action<bool, string> check)
    {
        async Task<string> RunGitOut(string dir, params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo("git")
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(start)!;
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            await Task.WhenAll(stdoutTask, stderrTask, p.WaitForExitAsync());
            if (p.ExitCode != 0)
                throw new IOException($"git {string.Join(' ', args)} failed ({p.ExitCode}): {stderrTask.Result.Trim()}");
            return stdoutTask.Result.TrimEnd('\r', '\n');
        }

        var dir = Directory.CreateDirectory(Path.Combine(root, ".git", "stage-tracked-e2e")).FullName;
        await RunGitOut(dir, "init", "-b", "main");
        await RunGitOut(dir, "config", "user.name", "Test");
        await RunGitOut(dir, "config", "user.email", "test@example.invalid");
        await RunGitOut(dir, "config", "commit.gpgsign", "false");
        await RunGitOut(dir, "config", "core.hooksPath", ".git/no-hooks");

        await File.WriteAllTextAsync(Path.Combine(dir, "tracked.txt"), "base\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "remove-me.txt"), "bye\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "-file [1].txt"), "spec\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "secret.env"), "base\n");
        Directory.CreateDirectory(Path.Combine(dir, "private-dir"));
        await File.WriteAllTextAsync(Path.Combine(dir, "private-dir", "cfg.txt"), "base\n");
        await RunGitOut(dir, "add", "-A");
        await RunGitOut(dir, "commit", "-m", "base");

        await File.WriteAllTextAsync(Path.Combine(dir, "tracked.txt"), "updated\n");
        File.Delete(Path.Combine(dir, "remove-me.txt"));
        await File.WriteAllTextAsync(Path.Combine(dir, "-file [1].txt"), "spec2\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "debug.log"), "untracked\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "secret.env"), "changed\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "private-dir", "cfg.txt"), "changed\n");

        var project = new Project { Root = dir };
        project.Assignments["secret.env"] = Project.Protected;
        project.Assignments["private-dir/"] = Project.Protected;

        var testRepo = await Repository.Open(dir, default, bridge);
        var before = await testRepo.Status(default);
        var review = StageTracked.Evaluate(before, project, "tracked", _ => "Default");
        check(review.ModifiedFiles.Length == 2 && review.DeletedFiles.Length == 1
              && review.ProtectedFiles.Length == 2 && review.UntrackedFiles.Length == 1,
            "StageTracked e2e evaluates all file categories");

        // Stale snapshot rejection
        await File.WriteAllTextAsync(Path.Combine(dir, "extra.log"), "extra\n");
        bool staleRejected = false;
        try { await testRepo.StageTracked(project, review); }
        catch (InvalidOperationException) { staleRejected = true; }
        check(staleRejected && (await RunGitOut(dir, "diff", "--cached", "--name-only")).Length == 0,
            "StageTracked rejects stale workspace snapshot without staging");
        File.Delete(Path.Combine(dir, "extra.log"));

        // Perform tracked staging
        await testRepo.StageTracked(project, review);
        var after = await testRepo.Status(default);
        check(after.Changes.Any(c => c.Path == "tracked.txt" && c.Staged)
              && after.Changes.Any(c => c.Path == "-file [1].txt" && c.Staged)
              && after.Changes.Any(c => c.Path == "remove-me.txt" && c.Staged && c.Code == 'D'),
            "StageTracked stages modified, special-char, and deleted tracked files");
        check(after.Changes.Any(c => c.Path == "debug.log" && c.Code == '?' && !c.Staged)
              && after.Changes.Any(c => c.Path == "secret.env" && !c.Staged)
              && after.Changes.Any(c => c.Path == "private-dir/cfg.txt" && !c.Staged),
            "StageTracked leaves untracked and protected files unstaged");

        // P0-A-01 linkage: FilteredCommit recomputes hidden staged paths
        var commitReview = FilteredCommit.Evaluate(
            after, "tracked", after.Changes.Where(c => c.Staged && !c.Conflict), _ => "Default", "staging", false, false);
        check(commitReview != null
              && commitReview.HiddenPaths.OrderBy(p => p).SequenceEqual(["-file [1].txt", "remove-me.txt"]),
            "FilteredCommit recomputes hidden staged files right after StageTracked");
    }

    private static void TestGitHubProjectAndRecords(Action<bool, string> check)
    {
        var project = GitHubProject.Parse("git@github.com:Owner/Repo.git");
        check(project is { Name: "owner/repo" }, "GitHubProject parses git@ URL");
        check(GitHubProject.Parse("https://github.com/Owner/Repo/") == project, "GitHubProject parses https URL with trailing slash");
        check(GitHubProject.Parse("ssh://git@github.com/owner/repo.git") == project, "GitHubProject parses ssh URL");
        check(GitHubProject.Parse("git://github.com/owner/repo.git") == project, "GitHubProject parses git:// URL");

        foreach (var bad in new[]
        {
            "https://github.com.evil.invalid/org/repo",
            "https://github.com/org/repo/pulls",
            "file:///repo",
            "https://github.com/o/../",
            "https://github.com/o/r?token=test",
            "https://github.com:443/o/r"
        })
        {
            check(GitHubProject.Parse(bad) == null, $"GitHubProject rejects '{bad}'");
        }

        var sha = new string('b', 40);
        var json = """
            [{"number":21,"merged_at":"2026-01-01","merge_commit_sha":"__SHA__",
              "base":{"ref":"main","sha":"__SHA__","repo":{"full_name":"owner/repo"}},
              "head":{"ref":"feature","sha":"__SHA__","repo":{"full_name":"Owner/Repo"}}}]
            """.Replace("__SHA__", sha);
        check(project!.ParseRecords(json).Length == 1, "ParseRecords accepts valid same-repo merged PR");
        check(project.ParseRecords(json.Replace("Owner/Repo", "fork/repo")).Length == 0, "ParseRecords rejects fork PR");
        check(project.ParseRecords(json.Replace("\"2026-01-01\"", "null")).Length == 0, "ParseRecords rejects unmerged PR");
        check(project.ParseRecords(json.Replace(sha, "--invalid")).Length == 0, "ParseRecords rejects invalid SHA");
    }

    private static async Task TestOfflineCacheScope(string root, Action<bool, string> check)
    {
        var cacheDir = Path.Combine(root, ".git", "merge-cache-test");
        Directory.CreateDirectory(cacheDir);
        var pr = new MergeRecord(
            "owner/repo", 21, "feature", "main",
            new string('a', 40), new string('b', 40), new string('c', 40),
            "2026-01-01T12:00:00Z");
        var payload = new { Date = DateTimeOffset.MinValue, Records = new[] { pr } };
        await File.WriteAllTextAsync(Path.Combine(cacheDir, "owner+repo.json"), JsonSerializer.Serialize(payload));

        using var http = new HttpClient(new OfflineHandler());
        var client = new GitHubMergeRecords(cacheDir, http);
        var project = GitHubProject.Parse("https://github.com/owner/repo")!;
        var response = await client.LoadAsync(project);
        check(response.Offline && response.Records.SequenceEqual([pr]), "offline cache serves matching repository records");

        var other = GitHubProject.Parse("https://github.com/owner/other")!;
        var otherResponse = await client.LoadAsync(other);
        check(otherResponse.Offline && otherResponse.Records.Length == 0, "offline cache is scoped per repository");
    }

    private static void TestOverlappingVirtualMergeLayout(Action<bool, string> check)
    {
        var commits = Enumerable.Range(0, 6)
            .Select(i => new Commit(i.ToString(), i.ToString(), "", "", 0, 0, 0, [], [], []))
            .ToArray();
        var links = new[]
        {
            new BranchMerge(BranchMergeState.Merged, BranchMergeMethod.Squash, "main",
                new MergeRecord("owner/repo", 1, "f1", "main", "3", "base", "0", "2026-01-01"), 2),
            new BranchMerge(BranchMergeState.Merged, BranchMergeMethod.Squash, "main",
                new MergeRecord("owner/repo", 2, "f2", "main", "1", "base", "4", "2026-01-02"), 2)
        };
        var layout = VirtualMergeLayout.Build(commits, links);
        check(layout.Segments.TryGetValue("2", out var middle)
              && middle.Select(s => s.Lane).Distinct().Count() == 2
              && middle.All(s => s.Part == VirtualSegmentPart.Middle),
            "overlapping virtual merge links use distinct lanes");
        check(layout.Segments["0"].First().Part == VirtualSegmentPart.Top
              && layout.Segments["4"].First().Part == VirtualSegmentPart.Bottom
              && !layout.Segments.ContainsKey("5"),
            "virtual merge segment parts match top/bottom endpoints");
        check(commits.All(c => c.Incoming.Length == 0 && c.Outgoing.Length == 0),
            "virtual merge layout never mutates commit edges");
    }

    private static void TestBranchMergeFilter(Action<bool, string> check)
    {
        var sha = new string('a', 40);
        var main = new BranchRef("refs/heads/main", "main", null, sha, "main", null, false);
        var current = new BranchRef("refs/heads/current", "current", null, sha, "cur", null, true);
        var merged = new BranchRef("refs/heads/merged", "merged", null, sha, "done", null, false);
        var occupied = new BranchRef("refs/heads/occupied", "occupied", null, sha, "wt", null, false);
        var active = new BranchRef("refs/heads/active", "active", null, sha, "wip", null, false);
        var originSame = new BranchRef("refs/remotes/origin/merged", "merged", "origin", sha, "done", null, false);
        var originMoved = new BranchRef("refs/remotes/origin/merged", "merged", "origin", new string('b', 40), "moved", null, false);

        var pr = new MergeRecord("owner/repo", 7, "merged", "main", sha, new string('c', 40), new string('d', 40), "2026-01-01");
        var byBranch = new Dictionary<string, BranchMerge>(StringComparer.Ordinal)
        {
            ["current"] = new(BranchMergeState.Merged, BranchMergeMethod.Native, "main", null, null),
            ["merged"] = new(BranchMergeState.Merged, BranchMergeMethod.Squash, "main", pr, 2),
            ["occupied"] = new(BranchMergeState.Merged, BranchMergeMethod.Native, "main", null, null),
            ["active"] = new(BranchMergeState.Advanced, BranchMergeMethod.Squash, "main", pr, 2)
        };
        var trees = new[] { new Worktree("/wt", "occupied", false, false, false) };
        var opts = new MergeDisplayOptions { Enabled = true, HideMerged = true };
        var visible = BranchMergeFilter.VisibleLocalBranches([main, current, merged, occupied, active], trees, byBranch, opts, revealHidden: false);
        check(visible.Select(b => b.Name).SequenceEqual(["main", "current", "occupied", "active"]),
            "hideMerged keeps main, current, worktree-occupied, and non-merged branches");
        check(BranchMergeFilter.InfoForBranch(originSame, byBranch) != null
              && BranchMergeFilter.InfoForBranch(originMoved, byBranch) == null,
            "remote origin branch badge requires exact PR head match");
    }

    private static async Task TestGitMergeAnalysisEndToEnd(string root, string bridge, Action<bool, string> check)
    {
        async Task<string> RunGitOut(string dir, params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo("git")
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(start)!;
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            await Task.WhenAll(stdoutTask, stderrTask, p.WaitForExitAsync());
            if (p.ExitCode != 0)
            {
                var err = stderrTask.Result.Trim();
                throw new IOException(string.IsNullOrEmpty(err)
                    ? $"git {string.Join(' ', args)} failed ({p.ExitCode})"
                    : $"git {string.Join(' ', args)} failed ({p.ExitCode}): {err}");
            }
            return stdoutTask.Result.TrimEnd('\r', '\n');
        }

        async Task<string> PrepareRepo(string name, int count = 3)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, ".git", name)).FullName;
            await RunGitOut(dir, "init", "-b", "main");
            await RunGitOut(dir, "config", "user.name", "Test");
            await RunGitOut(dir, "config", "user.email", "test@example.invalid");
            await RunGitOut(dir, "config", "commit.gpgsign", "false");
            await RunGitOut(dir, "config", "core.hooksPath", ".git/no-hooks");
            await File.WriteAllTextAsync(Path.Combine(dir, "base"), "base");
            await RunGitOut(dir, "add", "base");
            await RunGitOut(dir, "commit", "-m", "base");
            await RunGitOut(dir, "switch", "-c", "feature");
            for (int i = 1; i <= count; i++)
            {
                await File.WriteAllTextAsync(Path.Combine(dir, $"part{i}"), $"part{i}");
                await RunGitOut(dir, "add", $"part{i}");
                await RunGitOut(dir, "commit", "-m", $"part{i}");
            }
            var tip = await RunGitOut(dir, "rev-parse", "HEAD");
            await RunGitOut(dir, "switch", "main");
            return tip;
        }

        static MergeRecord Rec(string head, string baseSha, string result) =>
            new("owner/repo", 21, "feature", "main", head, baseSha, result, "2026-01-01T12:00:00Z");

        async Task<BranchMerge?> Analyze(Repository r, params MergeRecord[] records)
        {
            var catalog = await r.Branches(default);
            var native = await r.NativeMergedBranches(catalog);
            var map = await r.AnalyzeMergedBranches(catalog, records, native);
            return map.GetValueOrDefault("feature");
        }

        // Squash + advanced + layout pinning + unrelated rewrite
        var squashHead = await PrepareRepo("merge-squash");
        var squashDir = Path.Combine(root, ".git", "merge-squash");
        var squashRepo = await Repository.Open(squashDir, default, bridge);
        var squashBase = await RunGitOut(squashDir, "rev-parse", "main");
        await RunGitOut(squashDir, "merge", "--squash", "feature");
        await RunGitOut(squashDir, "commit", "-m", "Combined (#21)");
        var squashResult = await RunGitOut(squashDir, "rev-parse", "main");
        var pr = Rec(squashHead, squashBase, squashResult);
        check(await Analyze(squashRepo) == null, "squash without PR record is not reported merged");
        var match = await Analyze(squashRepo, pr);
        check(match is { Method: BranchMergeMethod.Squash, State: BranchMergeState.Merged, CommitCount: 3, IsVirtual: true },
            "squash PR with multi-commit evidence detected as virtual squash merge");

        await File.WriteAllTextAsync(Path.Combine(squashDir, "later"), "later");
        await RunGitOut(squashDir, "add", "later");
        await RunGitOut(squashDir, "commit", "-m", "later");
        await RunGitOut(squashDir, "switch", "feature");
        await File.WriteAllTextAsync(Path.Combine(squashDir, "more"), "more");
        await RunGitOut(squashDir, "add", "more");
        await RunGitOut(squashDir, "commit", "-m", "more");
        var advanced = await Analyze(squashRepo, pr);
        check(advanced is { State: BranchMergeState.Advanced }, "new commits after squash merge reported as advanced");

        var rows = await squashRepo.History(default);
        var layout = VirtualMergeLayout.Build(rows, [advanced!]);
        var currentHead = await RunGitOut(squashDir, "rev-parse", "HEAD");
        check(layout.Segments.TryGetValue(squashResult, out var rSegs) && rSegs.Length == 1
              && layout.Segments.TryGetValue(squashHead, out var hSegs) && hSegs.Length == 1
              && !layout.Segments.ContainsKey(currentHead),
            "virtual merge link pins to original PR head instead of new commits");

        var hidden = VirtualMergeLayout.Build(rows, [advanced!], showLines: false);
        check(hidden.Segments.Count == 0 && hidden.Badges.ContainsKey(squashResult),
            "hiding virtual merge lines keeps result commit badges");
        check(VirtualMergeLayout.Build(rows.Where(r => r.Hash != squashHead).ToArray(), [advanced!]).Segments.Count == 0,
            "virtual merge layout drops segment when head commit is not visible");

        await RunGitOut(squashDir, "switch", "main");
        await RunGitOut(squashDir, "branch", "-f", "feature", squashBase);
        await RunGitOut(squashDir, "switch", "feature");
        await File.WriteAllTextAsync(Path.Combine(squashDir, "unrelated"), "unrelated");
        await RunGitOut(squashDir, "add", "unrelated");
        await RunGitOut(squashDir, "commit", "-m", "unrelated");
        check((await Analyze(squashRepo, pr))?.State == BranchMergeState.Unverified,
            "rewritten unrelated branch stays unverified");
        check((await RunGitOut(squashDir, "status", "--porcelain")).Length == 0,
            "merge analysis never mutates working tree");

        // Rebase + ordinary --no-ff merge
        var rbHead = await PrepareRepo("merge-rebase", 2);
        var rbDir = Path.Combine(root, ".git", "merge-rebase");
        var rbRepo = await Repository.Open(rbDir, default, bridge);
        await File.WriteAllTextAsync(Path.Combine(rbDir, "on-main"), "on-main");
        await RunGitOut(rbDir, "add", "on-main");
        await RunGitOut(rbDir, "commit", "-m", "on-main");
        var rbBase = await RunGitOut(rbDir, "rev-parse", "HEAD");
        await RunGitOut(rbDir, "cherry-pick", "feature~1", "feature");
        var rbResult = await RunGitOut(rbDir, "rev-parse", "HEAD");
        check(await Analyze(rbRepo, Rec(rbHead, rbBase, rbResult)) is { Method: BranchMergeMethod.Rebase, IsVirtual: true },
            "multi-commit rebase merge matched via git cherry");
        await RunGitOut(rbDir, "merge", "--no-ff", "feature", "-m", "merged");
        var noFfResult = await RunGitOut(rbDir, "rev-parse", "HEAD");
        check((await Analyze(rbRepo))?.Method == BranchMergeMethod.Native, "native merge detected without PR record");
        check(await Analyze(rbRepo, Rec(rbHead, rbResult, noFfResult)) is { Method: BranchMergeMethod.Merge, IsVirtual: false },
            "ordinary --no-ff merge keeps real edges");
        await RunGitOut(rbDir, "branch", "-f", "feature", "main");
        check(await Analyze(rbRepo, Rec(rbHead, rbResult, noFfResult)) is { State: BranchMergeState.Merged, Method: BranchMergeMethod.Merge },
            "fast-forwarded branch matching merged target stays merged");
        await RunGitOut(rbDir, "switch", "feature");
        await File.WriteAllTextAsync(Path.Combine(rbDir, "after-merge"), "after-merge");
        await RunGitOut(rbDir, "add", "after-merge");
        await RunGitOut(rbDir, "commit", "-m", "after-merge");
        check(await Analyze(rbRepo, Rec(rbHead, rbResult, noFfResult)) is { State: BranchMergeState.Advanced, Method: BranchMergeMethod.Merge },
            "new unmerged commit after fast-forward reports advanced");

        // Single commit is ambiguous & wrong target stays unverified
        var singleHead = await PrepareRepo("merge-single", 1);
        var singleDir = Path.Combine(root, ".git", "merge-single");
        var singleRepo = await Repository.Open(singleDir, default, bridge);
        var singleBase = await RunGitOut(singleDir, "rev-parse", "main");
        await RunGitOut(singleDir, "merge", "--squash", "feature");
        await RunGitOut(singleDir, "commit", "-m", "combined");
        var singleResult = await RunGitOut(singleDir, "rev-parse", "main");
        var singlePr = Rec(singleHead, singleBase, singleResult);
        check((await Analyze(singleRepo, singlePr))?.Method == BranchMergeMethod.Unspecified,
            "single rewritten commit stays unspecified");
        await RunGitOut(singleDir, "switch", "feature");
        await RunGitOut(singleDir, "branch", "-f", "main", singleBase);
        check(await Analyze(singleRepo, singlePr) is { State: BranchMergeState.Unverified, IsVirtual: false },
            "moved target branch marks PR unverified");

        // Remote-only source after local branch deletion
        var remHead = await PrepareRepo("merge-remote");
        var remDir = Path.Combine(root, ".git", "merge-remote");
        var remRepo = await Repository.Open(remDir, default, bridge);
        var remBase = await RunGitOut(remDir, "rev-parse", "main");
        await RunGitOut(remDir, "merge", "--squash", "feature");
        await RunGitOut(remDir, "commit", "-m", "combined");
        var remResult = await RunGitOut(remDir, "rev-parse", "main");
        await RunGitOut(remDir, "remote", "add", "origin", "https://github.com/owner/repo.git");
        await RunGitOut(remDir, "update-ref", "refs/remotes/origin/feature", remHead);
        await RunGitOut(remDir, "branch", "-D", "feature");
        check((await Analyze(remRepo, Rec(remHead, remBase, remResult)))?.Method == BranchMergeMethod.Squash,
            "remote-only origin branch still analyzed after local deletion");
    }

    private static async Task TestCommitContainingRefsUnitAndEndToEnd(string root, string bridge, Action<bool, string> check)
    {
        var raw = string.Join("\n",
            "refs/heads/zeta\0",
            "refs/heads/feature/login\0",
            "refs/heads/main\0",
            "refs/remotes/origin/HEAD\0refs/remotes/origin/main",
            "refs/remotes/origin/main\0",
            "refs/tags/v2.0\0",
            "refs/tags/v1.0\0");
        var parsed = CommitContainingRefs.Parse("abc1234", raw, currentBranch: "feature/login");
        check(parsed.LocalBranches.SequenceEqual(["feature/login", "main", "zeta"])
              && parsed.RemoteBranches.SequenceEqual(["origin/main"])
              && parsed.Tags.SequenceEqual(["v2.0", "v1.0"]),
            "CommitContainingRefs.Parse skips symrefs and puts current branch first");

        var dir = Path.Combine(root, ".git", "containing-refs-test");
        Directory.CreateDirectory(dir);
        await RunGitOut(dir, "init", "-q", "-b", "main");
        await RunGitOut(dir, "config", "user.name", "Tester");
        await RunGitOut(dir, "config", "user.email", "tester@example.invalid");
        await RunGitOut(dir, "config", "commit.gpgsign", "false");
        await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "base\n");
        await RunGitOut(dir, "add", "a.txt");
        await RunGitOut(dir, "commit", "-m", "base");
        var fixHash = (await RunGitOut(dir, "rev-parse", "HEAD")).Trim();
        await File.WriteAllTextAsync(Path.Combine(dir, "b.txt"), "next\n");
        await RunGitOut(dir, "add", "b.txt");
        await RunGitOut(dir, "commit", "-m", "next");
        await RunGitOut(dir, "tag", "v0.1.0");
        var tipHash = (await RunGitOut(dir, "rev-parse", "HEAD")).Trim();
        await RunGitOut(dir, "update-ref", "refs/remotes/origin/main", tipHash);
        await RunGitOut(dir, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");

        var repo = await Repository.Open(dir, default, bridge);
        var found = await repo.QueryContainingRefsAsync(fixHash, currentBranch: "main");
        check(found.Succeeded
              && found.Refs!.LocalBranches.Contains("main")
              && found.Refs.RemoteBranches.SequenceEqual(["origin/main"])
              && found.Refs.Tags.Contains("v0.1.0"),
            "QueryContainingRefsAsync lists local branches, remote branches (excluding symref), and tags");

        await RunGitOut(dir, "checkout", "--detach", fixHash);
        await File.WriteAllTextAsync(Path.Combine(dir, "orphan.txt"), "x\n");
        await RunGitOut(dir, "add", "orphan.txt");
        await RunGitOut(dir, "commit", "-m", "orphan");
        var orphanHash = (await RunGitOut(dir, "rev-parse", "HEAD")).Trim();
        var orphan = await repo.QueryContainingRefsAsync(orphanHash);
        check(orphan.Succeeded && orphan.Refs!.IsEmpty,
            "QueryContainingRefsAsync returns succeeded empty result for orphan commit");

        var missing = await repo.QueryContainingRefsAsync("deadbeefdeadbeefdeadbeefdeadbeefdeadbeef");
        check(!missing.Succeeded && !string.IsNullOrWhiteSpace(missing.Error),
            "QueryContainingRefsAsync reports failure for missing commit");
    }

    private static async Task TestDetachedHeadLeaveGuardEndToEnd(string root, string bridge, Action<bool, string> check)
    {
        var dir = Path.Combine(root, ".git", "detached-guard-test");
        Directory.CreateDirectory(dir);
        await RunGitOut(dir, "init", "-q", "-b", "main");
        await RunGitOut(dir, "config", "user.name", "Tester");
        await RunGitOut(dir, "config", "user.email", "tester@example.invalid");
        await RunGitOut(dir, "config", "commit.gpgsign", "false");
        await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "base\n");
        await RunGitOut(dir, "add", "a.txt");
        await RunGitOut(dir, "commit", "-m", "base");
        var baseHash = (await RunGitOut(dir, "rev-parse", "HEAD")).Trim();
        var repo = await Repository.Open(dir, default, bridge);

        check(!(await repo.EvaluateDetachedHeadLeaveAsync("main", "main")).NeedsConfirmation,
            "attached branch is safe to switch");

        await RunGitOut(dir, "checkout", "--detach", baseHash);
        check(!(await repo.EvaluateDetachedHeadLeaveAsync("main", "main")).NeedsConfirmation,
            "detached commit contained by branch is safe to switch");

        await File.WriteAllTextAsync(Path.Combine(dir, "d.txt"), "detached\n");
        await RunGitOut(dir, "add", "d.txt");
        await RunGitOut(dir, "commit", "-m", "detached work");
        var orphanHash = (await RunGitOut(dir, "rev-parse", "HEAD")).Trim();

        check(!(await repo.EvaluateDetachedHeadLeaveAsync("same", orphanHash)).NeedsConfirmation,
            "staying on same detached commit is safe");

        var eval = await repo.EvaluateDetachedHeadLeaveAsync("main", "main");
        check(eval.Status == DetachedHeadLeaveStatus.OrphanedCommit && eval.HeadOid == orphanHash,
            "unreferenced detached commit requires confirmation");

        await repo.SaveDetachedCommitAsBranchAsync("saved-orphan", orphanHash, checkout: false);
        var savedTip = (await RunGitOut(dir, "rev-parse", "refs/heads/saved-orphan")).Trim();
        check(savedTip == orphanHash, "SaveDetachedCommitAsBranchAsync points branch to original commit");
        check(!(await repo.EvaluateDetachedHeadLeaveAsync("main", "main")).NeedsConfirmation,
            "detached commit becomes safe after saving branch");
    }

    private static async Task TestPreCommitRiskUnitAndEndToEnd(string root, string bridge, Action<bool, string> check)
    {
        var pathRisks = PreCommitRiskAnalyzer.CheckIncompatiblePaths(
            ["normal.txt", "bad:file?.txt", "CON.txt", "trail.", "Foo.txt"],
            ["foo.txt"]);
        check(pathRisks.Any(r => r.Path == "bad:file?.txt" && r.Reasons.Any(x => x.Kind == IncompatiblePathKind.InvalidCharacter))
              && pathRisks.Any(r => r.Path == "CON.txt" && r.Reasons.Any(x => x.Kind == IncompatiblePathKind.ReservedWindowsName))
              && pathRisks.Any(r => r.Path == "trail." && r.Reasons.Any(x => x.Kind == IncompatiblePathKind.TrailingSpaceOrDot))
              && pathRisks.Any(r => r.Path == "Foo.txt" && r.Reasons.Any(x => x.Kind == IncompatiblePathKind.CaseCollision))
              && pathRisks.All(r => r.Path != "normal.txt"),
            "PreCommitRiskAnalyzer catches incompatible filenames and case collisions");

        check(PreCommitRiskAnalyzer.ContainsCRLFText("a\r\nb\r\n"u8)
              && !PreCommitRiskAnalyzer.ContainsCRLFText("a\nb\n"u8)
              && !PreCommitRiskAnalyzer.ContainsCRLFText([0x61, 0x00, 0x0D, 0x0A, 0x62]),
            "PreCommitRiskAnalyzer detects CRLF text while ignoring LF and binary data");

        var stateDir = Path.Combine(root, ".git", "settings-precommit-risk");
        Directory.CreateDirectory(stateDir);
        var legacyPath = Path.Combine(stateDir, "legacy.json");
        File.WriteAllText(legacyPath, "{}");
        var legacy = WorkspaceState.Load(legacyPath);
        check(legacy.ConfirmPreCommitRisks, "legacy workspace.json defaults ConfirmPreCommitRisks to true");
        legacy.ConfirmPreCommitRisks = false;
        var savedPath = Path.Combine(stateDir, "saved.json");
        legacy.Save(savedPath);
        check(!WorkspaceState.Load(savedPath).ConfirmPreCommitRisks,
            "workspace.json round-trips ConfirmPreCommitRisks");

        var dir = Path.Combine(root, ".git", "precommit-risk-e2e");
        Directory.CreateDirectory(dir);
        await RunGitOut(dir, "init", "-q", "-b", "main");
        await RunGitOut(dir, "config", "user.name", "Tester");
        await RunGitOut(dir, "config", "user.email", "tester@example.invalid");
        await RunGitOut(dir, "config", "commit.gpgsign", "false");
        await RunGitOut(dir, "config", "core.autocrlf", "false");
        await File.WriteAllTextAsync(Path.Combine(dir, "tracked.txt"), "small\n");
        await File.WriteAllTextAsync(Path.Combine(dir, "crlf.txt"), "l1\r\nl2\r\n");
        await RunGitOut(dir, "add", "tracked.txt", "crlf.txt");
        await File.WriteAllTextAsync(Path.Combine(dir, "tracked.txt"), new string('x', 2048) + "\r\n");

        var repo = await Repository.Open(dir, default, bridge);
        var snap = await repo.Status(default);
        var stagingReport = await repo.InspectPreCommitRisksAsync(
            snap.Changes.Where(c => c.Staged), "staging", snap, largeFileThresholdBytes: 1024);
        check(stagingReport.LargeFiles.Length == 0 && stagingReport.CrlfFiles.Select(f => f.Path).SequenceEqual(["crlf.txt"]),
            "staging pre-commit inspection checks index blobs instead of unstaged edits");

        var clReport = await repo.InspectPreCommitRisksAsync(
            snap.Changes, "changelists", snap, largeFileThresholdBytes: 1024);
        check(clReport.LargeFiles.Select(f => f.Path).SequenceEqual(["tracked.txt"])
              && clReport.CrlfFiles.Select(f => f.Path).ToHashSet().SetEquals(["tracked.txt", "crlf.txt"]),
            "changelists pre-commit inspection checks working tree sizes and CRLF");
    }
}
