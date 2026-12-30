using System.Text.Json;
using GitX.Client;

internal static class WindowsParityTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        TestGroupRenameValidationAndPersistence(root, check);
        TestBranchSearchAndKeyboardNavigation(check);
        TestBranchTreeGroupingAndNavigation(check);
        TestRejectedPushPorcelainParser(check);
        TestInterfaceLayoutModelAndPersistence(root, check);
    }

    private static void TestGroupRenameValidationAndPersistence(string root, Action<bool, string> check)
    {
        var dir = Path.Combine(root, ".git", "windows-parity-groups");
        Directory.CreateDirectory(dir);
        var stateFile = Path.Combine(dir, "workspace.json");

        var state = new WorkspaceState();
        state.AddGroup("Work");
        state.AddGroup("Tools");
        var repo = state.Remember(Path.Combine(root, "demo"));
        repo.Group = "Tools";
        state.CollapsedGroups.Add("Tools");

        check(state.HasGroup("work"), "HasGroup matches case-insensitively");
        check(state.HasGroup("  WORK  "), "HasGroup trims whitespace");
        check(state.HasGroup("work", excluding: "Tools"), "HasGroup keeps other groups when excluding");
        check(!state.HasGroup("tools", excluding: "Tools"), "HasGroup excludes the current group itself");
        check(!state.HasGroup("   "), "HasGroup ignores blank strings");

        check(state.TryRenameGroup("Tools", "   ") == GroupRenameOutcome.Empty
              && state.Groups.Contains("Tools"),
            "blank group rename target is rejected");

        check(state.TryRenameGroup("Tools", "  work  ") == GroupRenameOutcome.Duplicate
              && state.Groups.Count == 2
              && state.Groups.Contains("Work")
              && state.Groups.Contains("Tools")
              && repo.Group == "Tools"
              && state.CollapsedGroups.Contains("Tools"),
            "duplicate group rename is rejected without merging projects or collapsed state");

        check(state.TryRenameGroup("Tools", "Tools") == GroupRenameOutcome.Unchanged,
            "unchanged group name reports Unchanged");

        check(state.TryRenameGroup("Tools", "tools") == GroupRenameOutcome.Renamed
              && state.Groups.Contains("tools")
              && repo.Group == "tools"
              && state.CollapsedGroups.Contains("tools")
              && !state.CollapsedGroups.Contains("Tools"),
            "case-only rename on the same group succeeds and migrates metadata");

        check(state.TryRenameGroup("Work", "  Company Projects  ") == GroupRenameOutcome.Renamed,
            "valid rename trims surrounding whitespace");

        state.Save(stateFile);
        var reloaded = WorkspaceState.Load(stateFile);
        check(reloaded.Groups.Contains("Company Projects")
              && reloaded.Groups.Contains("tools")
              && reloaded.Projects.First().Group == "tools"
              && reloaded.CollapsedGroups.Contains("tools"),
            "renamed groups persist cleanly across save and load");
    }

    private static void TestBranchSearchAndKeyboardNavigation(Action<bool, string> check)
    {
        static BranchRef MakeBranch(string name, string? remote = null, bool current = false) =>
            new(
                remote == null ? $"refs/heads/{name}" : $"refs/remotes/{remote}/{name}",
                name,
                remote,
                "0123456789abcdef0123456789abcdef01234567",
                "subject",
                null,
                current);

        var main = MakeBranch("main", current: true);
        var localFeat = MakeBranch("feat/Demo");
        var other = MakeBranch("chore/cleanup");
        var remoteFeat = MakeBranch("feat/demo", remote: "origin");
        var catalog = new BranchCatalog(["origin"], [localFeat, main, other], [remoteFeat]);

        var filtered = BranchSearch.Filter(catalog, "  AT/DEMO ");
        check(filtered.Local.SequenceEqual([localFeat]) && filtered.Remote.SequenceEqual([remoteFeat]),
            "BranchSearch.Filter trims, ignores case, and splits local/remote groups");

        var qualified = BranchSearch.Filter(catalog, "origin/");
        check(qualified.Local.Length == 0 && qualified.Remote.SequenceEqual([remoteFeat]),
            "BranchSearch.Filter matches remote prefix labels");

        var empty = BranchSearch.Filter(catalog, "missing");
        check(empty.Local.Length == 0 && empty.Remote.Length == 0,
            "BranchSearch.Filter returns empty arrays when nothing matches");

        var cleared = BranchSearch.Filter(catalog, "");
        check(cleared.Local.SequenceEqual([main, localFeat, other]) && cleared.Remote.SequenceEqual([remoteFeat]),
            "BranchSearch.Filter keeps current local branch first and preserves group ordering");

        BranchRef[] matches = [main, localFeat, remoteFeat];
        check(BranchSearch.SubmitTarget(matches, "", null) == null,
            "SubmitTarget does nothing on empty query with no highlight");
        check(BranchSearch.SubmitTarget(matches, "   ", localFeat.FullRef) == localFeat,
            "SubmitTarget uses highlighted item even when query is blank");
        check(BranchSearch.SubmitTarget(matches, "feat", null) == main,
            "SubmitTarget defaults to first match for non-empty query");
        check(BranchSearch.SubmitTarget(matches, "feat", remoteFeat.FullRef) == remoteFeat,
            "SubmitTarget prefers explicit highlight over first match");
        check(BranchSearch.SubmitTarget(matches, "feat", "refs/heads/stale") == main,
            "SubmitTarget falls back to first match when highlight is stale on non-empty query");
        check(BranchSearch.SubmitTarget(matches, "", "refs/heads/stale") == null,
            "SubmitTarget returns null when highlight is stale on empty query");
        check(BranchSearch.SubmitTarget([], "missing", null) == null,
            "SubmitTarget returns null for empty match list");

        check(BranchSearch.StepHighlight([], null, 1) == null,
            "StepHighlight returns null for empty list");
        check(BranchSearch.StepHighlight(matches, null, 1) == main.FullRef,
            "StepHighlight selects first item when stepping down from none");
        check(BranchSearch.StepHighlight(matches, null, -1) == remoteFeat.FullRef,
            "StepHighlight selects last item when stepping up from none");
        check(BranchSearch.StepHighlight(matches, main.FullRef, 1) == localFeat.FullRef,
            "StepHighlight advances down");
        check(BranchSearch.StepHighlight(matches, main.FullRef, -1) == main.FullRef,
            "StepHighlight clamps at top boundary");
        check(BranchSearch.StepHighlight(matches, remoteFeat.FullRef, 1) == remoteFeat.FullRef,
            "StepHighlight clamps at bottom boundary");
        check(BranchSearch.StepHighlight(matches, remoteFeat.FullRef, -1) == localFeat.FullRef,
            "StepHighlight advances up");
    }

    private static void TestBranchTreeGroupingAndNavigation(Action<bool, string> check)
    {
        static BranchRef Local(string name, bool current = false) =>
            new($"refs/heads/{name}", name, null, "0123456789abcdef0123456789abcdef01234567", "subject", null, current);
        static BranchRef Remote(string remote, string name) =>
            new($"refs/remotes/{remote}/{name}", name, remote, "0123456789abcdef0123456789abcdef01234567", "subject", null, false);

        var main = Local("main", current: true);
        var acctLogin = Local("feature/account/login");
        var acctLogout = Local("feature/account/logout");
        var payLogin = Local("feature/payment/login");
        var locals = new[] { main, acctLogin, acctLogout, payLogin };
        var remoteSlash = Remote("team/fork", "feature/account/login");
        var remotes = new[] { remoteSlash };

        var expansion = new Dictionary<string, bool>(StringComparer.Ordinal);
        var initial = BranchTree.BuildRows(locals, expansion, grouped: true);
        check(initial.Select(r => r.Title).SequenceEqual(["main", "feature"])
              && initial[1].IsFolder
              && initial[1].Folder!.Count == 3
              && !initial[1].Folder!.Expanded
              && initial[1].DisplayPath == "feature/",
            "BranchTree groups local directories, strips refs/heads prefix, and collapses non-current folders");

        expansion[initial[1].Id] = true;
        var nested = BranchTree.BuildRows(locals, expansion, grouped: true);
        check(nested.Select(r => r.Title).SequenceEqual(["main", "feature", "account", "payment"]),
            "BranchTree expands nested subdirectories on demand");

        expansion[nested[2].Id] = true;
        expansion[nested[3].Id] = true;
        var expanded = BranchTree.BuildRows(locals, expansion, grouped: true);
        var logins = expanded.Where(r => r.Title == "login").ToArray();
        check(logins.Length == 2
              && logins.Select(r => r.Id).Distinct().Count() == 2
              && logins.All(r => r.Depth == 2),
            "BranchTree keeps distinct full-ref IDs for duplicate leaf names across folders");

        var remoteRows = BranchTree.BuildRows(remotes, expansion, grouped: true);
        check(remoteRows.Length == 1
              && remoteRows[0].Title == "team/fork"
              && remoteRows[0].DisplayPath == "team/fork/",
            "BranchTree treats slash-containing remote names as a single top-level folder");
        expansion[remoteRows[0].Id] = true;
        check(BranchTree.BuildRows(remotes, expansion, grouped: true).Select(r => r.Title).SequenceEqual(["team/fork", "feature"]),
            "BranchTree expands slash-containing remote folders");

        var flat = BranchTree.BuildRows(locals, expansion, grouped: false);
        check(flat.Select(r => r.Title).SequenceEqual(locals.Select(b => b.Label))
              && flat.All(r => !r.IsFolder && r.Depth == 0),
            "BranchTree returns flat rows when grouping is disabled or searching");

        var many = Enumerable.Range(1, 255).Select(i => Local($"zz{i:D3}")).ToArray();
        BranchRef[] longList = [main, acctLogin, acctLogout, .. many];
        var (visible, more) = BranchTree.SwitcherSection(longList, expansion, grouped: false);
        var up = BranchTree.StepHighlight(visible, null, -1);
        check(visible.Length == 250 && more == 8 && up == "refs/heads/zz247"
              && BranchTree.SubmitTarget(visible, "", up)?.Branch?.Name == "zz247"
              && BranchTree.SubmitTarget(visible, "", many[^1].FullRef) == null,
            "switcher limits Up and Enter to rendered branches");
        var (grouped, hidden) = BranchTree.SwitcherSection(longList, new Dictionary<string, bool>(), grouped: true);
        check(grouped.Length == 250 && hidden == 7 && BranchTree.StepHighlight(grouped, null, -1) == "refs/heads/zz249",
            "switcher limits navigation after grouping and excludes hidden folders");
        var (remoteSection, remoteMore) = BranchTree.SwitcherSection(
            many.Select(b => Remote("origin", b.Name)).ToArray(), expansion, grouped: false);
        check(remoteMore == 5 && BranchTree.StepHighlight([.. visible, .. remoteSection], visible[^1].Id, 1) == remoteSection[0].Id
              && BranchTree.StepHighlight(remoteSection, null, -1) == "refs/remotes/origin/zz250",
            "switcher applies independent local and remote limits and crosses between visible sections");
        var match = BranchSearch.Filter(new BranchCatalog([], longList, []), "zz255");
        var (searched, left) = BranchTree.SwitcherSection(match.Local, expansion, grouped: false);
        check(left == 0 && BranchTree.SubmitTarget(searched, "zz255", null)?.Branch == many[^1],
            "filtering can reveal a branch beyond the initial switcher limit");

        // Navigation over mixed folder/branch rows
        check(BranchTree.StepHighlight(initial, null, 1) == initial[0].Id
              && BranchTree.StepHighlight(initial, initial[0].Id, 1) == initial[1].Id
              && BranchTree.SubmitTarget(initial, "", initial[1].Id)?.IsFolder == true,
            "BranchTree supports keyboard highlight and submit on folder rows");

        // RevealCurrentBranch clears collapsed ancestor keys only
        expansion[initial[1].Id] = false;
        expansion["refs/heads/feature/payment/"] = false;
        var previousCatalog = new BranchCatalog(["team/fork"], locals, remotes);
        var switchedLocals = locals.Select(b => b with { Current = b.FullRef == payLogin.FullRef }).ToArray();
        var nextCatalog = new BranchCatalog(["team/fork"], switchedLocals, remotes);
        BranchTree.RevealCurrentBranch(expansion, previousCatalog, nextCatalog);
        var revealed = BranchTree.BuildRows(switchedLocals, expansion, grouped: true);
        check(revealed.Any(r => r.Id == payLogin.FullRef)
              && expansion.ContainsKey(remoteRows[0].Id),
            "RevealCurrentBranch expands ancestors of the new current branch without clearing unrelated folders");
    }

    private static void TestRejectedPushPorcelainParser(Action<bool, string> check)
    {
        const string fromRef = "refs/heads/develop";
        string? Parse(string status, string to = "refs/heads/team/dev") =>
            RejectedPush.ParseRejectedBranch($"!\t{fromRef}:{to}\t{status}\n", fromRef);

        check(Parse("[rejected] (fetch first)") == "team/dev"
              && Parse("[rejected] (non-fast-forward)") == "team/dev",
            "RejectedPush parses single divergent branch rejections");
        check(Parse("[rejected] (stale info)") == null
              && Parse("[remote rejected] (pre-receive hook declined)") == null
              && Parse("[rejected] (fetch first)", "refs/tags/v1") == null
              && RejectedPush.ParseRejectedBranch("Authentication failed", fromRef) == null,
            "RejectedPush ignores non-divergent, tag, hook, and auth failures");
        check(RejectedPush.ParseRejectedBranch(
                  $"!\t{fromRef}:refs/heads/a\t[rejected] (fetch first)\n!\t{fromRef}:refs/heads/b\t[rejected] (fetch first)\n",
                  fromRef) == null,
            "RejectedPush ignores multi-ref rejection output");
    }

    private static void TestInterfaceLayoutModelAndPersistence(string root, Action<bool, string> check)
    {
        var dir = Path.Combine(root, ".git", "windows-parity-layout");
        Directory.CreateDirectory(dir);

        foreach (var json in new[] { "{}", """{"Layout":{"Preset":"future"},"Theme":"Dark"}""" })
        {
            var decoded = JsonSerializer.Deserialize<WorkspaceState>(json) ?? new();
            decoded.Layout.Normalize();
            check(decoded.Layout.Preset == InterfaceLayout.StandardPreset
                  && InterfaceLayout.AllMetrics.All(m => decoded.Layout.Get(m) == 100)
                  && Math.Abs(decoded.Layout.Title(16) - 16) < 0.001
                  && Math.Abs(decoded.Layout.Body(12) - 12) < 0.001
                  && Math.Abs(decoded.Layout.DetailGap(2.5) - 2.5) < 0.001
                  && Math.Abs(decoded.Layout.HistoryRowHeight - 36) < 0.001
                  && Math.Abs(decoded.Layout.CodeRowHeight - 22) < 0.001,
                "default and unknown layout presets preserve existing Windows measurements");
        }

        var layout = new InterfaceLayout();
        string[] orderedPresets =
        [
            InterfaceLayout.SmallPreset,
            InterfaceLayout.MediumPreset,
            InterfaceLayout.StandardPreset,
            InterfaceLayout.LargePreset
        ];
        foreach (var metric in InterfaceLayout.AllMetrics)
        {
            var values = orderedPresets.Select(p =>
            {
                layout.SelectPreset(p);
                return layout.Get(metric);
            }).ToArray();
            check(values.SequenceEqual(values.OrderBy(v => v)) && values.Distinct().Count() == 4,
                $"layout presets strictly increase for {metric}");
        }

        var fromSmall = new InterfaceLayout();
        fromSmall.SelectPreset(InterfaceLayout.SmallPreset);
        var baseline = fromSmall.Clone();
        fromSmall.SelectPreset(InterfaceLayout.CustomPreset);
        check(InterfaceLayout.AllMetrics.All(m => fromSmall.Get(m) == baseline.Get(m)),
            "entering custom copies the current preset values");
        fromSmall.Set(LayoutMetric.Body, 109);
        fromSmall.SelectPreset(InterfaceLayout.LargePreset);
        fromSmall.SelectPreset(InterfaceLayout.CustomPreset);
        check(fromSmall.Get(LayoutMetric.Body) == 109
              && fromSmall.Get(LayoutMetric.RowGap) == baseline.Get(LayoutMetric.RowGap),
            "custom edits survive switching to another preset and back");

        var compact = new InterfaceLayout();
        compact.Set(LayoutMetric.Subject, 85);
        compact.Set(LayoutMetric.HistoryGap, 50);
        check(compact.SubjectSize < 12.5
              && compact.HistoryRowHeight < 36
              && Math.Abs(compact.Detail(11) - 11) < 0.001
              && Math.Abs(compact.Body(12) - 12) < 0.001
              && Math.Abs(compact.Row(6) - 6) < 0.001
              && Math.Abs(compact.CodeRowHeight - 22) < 0.001,
            "commit subject and history spacing adjust independently of other metrics");

        var malformed = JsonSerializer.Deserialize<InterfaceLayout>(
            """{"Preset":"custom","Custom":{"subject":999,"historyGap":-5,"code":800,"codeGap":0,"unknown":123}}""")!;
        malformed.Normalize();
        check(malformed.Get(LayoutMetric.Subject) == 125
              && malformed.Get(LayoutMetric.HistoryGap) == 40
              && malformed.Get(LayoutMetric.Detail) == 100
              && !malformed.Custom.ContainsKey("unknown")
              && malformed.HistoryRowHeight >= malformed.SubjectSize * 1.5
              && malformed.CodeRowHeight >= malformed.CodeSize * 1.35,
            "malformed layout scales are clamped and keep rows tall enough for large text");

        var stateFile = Path.Combine(dir, "workspace-layout.json");
        var state = new WorkspaceState();
        state.Layout.Set(LayoutMetric.Detail, 90);
        state.Layout.Set(LayoutMetric.DetailGap, 58);
        state.Layout.SelectPreset(InterfaceLayout.MediumPreset);
        state.Save(stateFile);
        var restored = WorkspaceState.Load(stateFile);
        check(restored.Layout.Preset == InterfaceLayout.MediumPreset,
            "persisted layout restores active preset");
        restored.Layout.SelectPreset(InterfaceLayout.CustomPreset);
        check(restored.Layout.Get(LayoutMetric.Detail) == 90
              && restored.Layout.Get(LayoutMetric.DetailGap) == 58,
            "persisted layout restores custom values after switching presets");

        foreach (var preset in InterfaceLayout.Presets)
        {
            var zh = InterfaceLayout.PresetTitle(preset, zh: true);
            var en = InterfaceLayout.PresetTitle(preset, zh: false);
            check(!string.IsNullOrEmpty(zh) && !string.IsNullOrEmpty(en) && zh != en,
                $"layout preset {preset} is localized");
        }
        foreach (var metric in InterfaceLayout.AllMetrics)
        {
            var zh = InterfaceLayout.MetricTitle(metric, zh: true);
            var en = InterfaceLayout.MetricTitle(metric, zh: false);
            check(!string.IsNullOrEmpty(zh) && !string.IsNullOrEmpty(en) && zh != en,
                $"layout metric {metric} is localized");
        }
    }
}
