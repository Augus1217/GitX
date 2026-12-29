using GitX.Client;

internal static class GlobalNavVisibilityTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        TestDefaults(check);
        TestLegacyJsonAndRoundTrip(root, check);
        TestRepoTabBarVisibility(root, check);
        TestVisibilityAndDefaultModes(check);
        TestFallbackPriority(check);
        TestStartupTarget(check);
    }

    private static void TestRepoTabBarVisibility(string root, Action<bool, string> check)
    {
        var defaults = new WorkspaceState();
        check(defaults.ShowRepoTabBar, "repo tab bar defaults to visible");

        var dir = Path.Combine(root, ".git", "settings-repo-tab-bar");
        Directory.CreateDirectory(dir);
        var legacyFile = Path.Combine(dir, "legacy.json");
        File.WriteAllText(legacyFile, """{"Theme":"Dark"}""");
        var legacy = WorkspaceState.Load(legacyFile);
        check(legacy.ShowRepoTabBar, "legacy workspace.json missing ShowRepoTabBar defaults to true");

        var roundTripFile = Path.Combine(dir, "roundtrip.json");
        var hidden = new WorkspaceState { ShowRepoTabBar = false };
        hidden.OpenTabs.Add(Path.Combine(root, "alpha"));
        hidden.ActiveTab = Path.Combine(root, "alpha");
        hidden.Save(roundTripFile);
        var reloaded = WorkspaceState.Load(roundTripFile);
        check(!reloaded.ShowRepoTabBar && reloaded.OpenTabs.Count == 1 && reloaded.ActiveTab == hidden.ActiveTab,
            "workspace.json round-trips ShowRepoTabBar=false without clearing tabs");

        check(!hidden.ShouldShowRepoTabBar(0) && !hidden.ShouldShowRepoTabBar(2)
              && !defaults.ShouldShowRepoTabBar(0) && defaults.ShouldShowRepoTabBar(1) && defaults.ShouldShowRepoTabBar(3),
            "ShouldShowRepoTabBar matches setting and open tab count");
    }

    private static void TestDefaults(Action<bool, string> check)
    {
        var state = new WorkspaceState();
        check(state.ShowGlobalOverview && state.ShowGlobalStats && state.HasAnyGlobalNavEntry,
            "global navigation entries default to visible");
    }

    private static void TestLegacyJsonAndRoundTrip(string root, Action<bool, string> check)
    {
        var dir = Path.Combine(root, ".git", "settings-global-nav");
        Directory.CreateDirectory(dir);

        var legacyFile = Path.Combine(dir, "legacy.json");
        File.WriteAllText(legacyFile, "{}");
        var legacy = WorkspaceState.Load(legacyFile);
        check(legacy.ShowGlobalOverview && legacy.ShowGlobalStats,
            "legacy workspace.json missing global nav keys defaults to true");

        var partialFile = Path.Combine(dir, "partial.json");
        File.WriteAllText(partialFile, """{"ShowGlobalOverview":false}""");
        var partial = WorkspaceState.Load(partialFile);
        check(!partial.ShowGlobalOverview && partial.ShowGlobalStats && partial.HasAnyGlobalNavEntry,
            "partial workspace.json preserves false and defaults missing flag to true");

        var roundTripFile = Path.Combine(dir, "roundtrip.json");
        foreach (var (overview, stats) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            var s = new WorkspaceState
            {
                ShowGlobalOverview = overview,
                ShowGlobalStats = stats
            };
            s.Save(roundTripFile);
            var loaded = WorkspaceState.Load(roundTripFile);
            check(loaded.ShowGlobalOverview == overview && loaded.ShowGlobalStats == stats,
                $"workspace.json round-trips ShowGlobalOverview={overview}, ShowGlobalStats={stats}");
        }
    }

    private static void TestVisibilityAndDefaultModes(Action<bool, string> check)
    {
        var both = new WorkspaceState { ShowGlobalOverview = true, ShowGlobalStats = true };
        check(both.IsTopModeVisible("dashboard") && both.IsTopModeVisible("stats")
              && both.IsTopModeVisible("workspace") && both.IsTopModeVisible("empty")
              && both.DefaultNonWorkspaceTopMode() == "dashboard",
            "both entries visible defaults to dashboard");

        var statsOnly = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = true };
        check(!statsOnly.IsTopModeVisible("dashboard") && statsOnly.IsTopModeVisible("stats")
              && statsOnly.DefaultNonWorkspaceTopMode() == "stats",
            "overview hidden defaults non-workspace mode to stats");

        var overviewOnly = new WorkspaceState { ShowGlobalOverview = true, ShowGlobalStats = false };
        check(overviewOnly.IsTopModeVisible("dashboard") && !overviewOnly.IsTopModeVisible("stats")
              && overviewOnly.DefaultNonWorkspaceTopMode() == "dashboard",
            "stats hidden keeps dashboard visible");

        var none = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = false };
        check(!none.IsTopModeVisible("dashboard") && !none.IsTopModeVisible("stats")
              && !none.HasAnyGlobalNavEntry && none.DefaultNonWorkspaceTopMode() == "empty",
            "both hidden defaults non-workspace mode to empty");
    }

    private static void TestFallbackPriority(Action<bool, string> check)
    {
        var repoA = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gitx-nav-a")));
        var repoB = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gitx-nav-b")));
        var repoC = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gitx-nav-c")));
        var repoMissing = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gitx-nav-missing")));
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { repoA, repoB, repoC };
        bool Exists(string p) => existing.Contains(p);

        var state = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = true };
        state.Remember(repoA);
        state.Remember(repoB);
        state.Remember(repoC);

        // Current repo wins when valid
        check(state.ResolveVisibilityFallback("dashboard", repoB, [repoC], [repoA, repoC], Exists)
              == ("workspace", repoB),
            "fallback prioritizes current open repository");

        // Recent open tab wins over open tab list order and catalog order
        check(state.ResolveVisibilityFallback("dashboard", null, [repoMissing, repoC], [repoA, repoC], Exists)
              == ("workspace", repoC),
            "fallback prioritizes most recent valid open tab");

        // Open tab list wins over catalog order when recent is empty
        check(state.ResolveVisibilityFallback("dashboard", null, [], [repoB], Exists)
              == ("workspace", repoB),
            "fallback selects first valid open tab before remembered projects");

        // Remembered project used when no open tabs exist
        check(state.ResolveVisibilityFallback("dashboard", null, [], [], Exists)
              == ("workspace", repoA),
            "fallback selects first valid remembered project when no tabs are open");

        // No valid repos falls back to remaining visible global mode
        var emptyState = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = true };
        check(emptyState.ResolveVisibilityFallback("dashboard", null, [], [], _ => false)
              == ("stats", null),
            "fallback switches to remaining visible stats mode when no repos exist");

        // Both hidden and no valid repos falls back to empty
        emptyState.ShowGlobalStats = false;
        check(emptyState.ResolveVisibilityFallback("stats", null, [], [], _ => false)
              == ("empty", null),
            "fallback switches to empty when both global entries are hidden and no repos exist");

        // Already on workspace stays on workspace
        var bothHidden = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = false };
        check(bothHidden.ResolveVisibilityFallback("workspace", repoB, [], [], Exists)
              == ("workspace", null),
            "hiding global entries leaves workspace mode unchanged");

        // Re-enabling an entry while in empty recovers to default visible mode
        var reenabled = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = true };
        check(reenabled.ResolveVisibilityFallback("empty", null, [], [], _ => false)
              == ("stats", null),
            "re-enabling stats while in empty transitions to stats");
        reenabled.ShowGlobalOverview = true;
        check(reenabled.ResolveVisibilityFallback("empty", null, [], [], _ => false)
              == ("dashboard", null),
            "re-enabling overview while in empty transitions to dashboard");
    }

    private static void TestStartupTarget(Action<bool, string> check)
    {
        var repoTab = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gitx-nav-tab")));
        var repoActive = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gitx-nav-active")));
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { repoTab, repoActive };
        bool Exists(string p) => existing.Contains(p);

        var both = new WorkspaceState { ShowGlobalOverview = true, ShowGlobalStats = true };
        check(both.ResolveStartupTarget(true, repoActive, [repoTab], Exists) == ("workspace", repoActive),
            "startup restores active repository when valid");
        check(both.ResolveStartupTarget(true, "", [repoTab], Exists) == ("dashboard", null),
            "startup defaults to dashboard when overview visible and no active tab");
        check(both.ResolveStartupTarget(false, repoActive, [repoTab], Exists) == ("dashboard", null),
            "startup without restore opens dashboard when visible");

        var statsOnly = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = true };
        check(statsOnly.ResolveStartupTarget(true, "", [repoTab], Exists) == ("workspace", repoTab),
            "startup with hidden overview falls back to restored open tab");
        check(statsOnly.ResolveStartupTarget(true, "", [], Exists) == ("stats", null),
            "startup with hidden overview and no tabs falls back to stats");
        check(statsOnly.ResolveStartupTarget(false, repoActive, [repoTab], Exists) == ("stats", null),
            "startup without restore and hidden overview falls back to stats");

        var none = new WorkspaceState { ShowGlobalOverview = false, ShowGlobalStats = false };
        check(none.ResolveStartupTarget(true, "", [], Exists) == ("empty", null),
            "startup with both hidden and no tabs opens empty view");
        check(none.ResolveStartupTarget(false, repoActive, [repoTab], Exists) == ("empty", null),
            "startup without restore and both hidden opens empty view");
    }
}
