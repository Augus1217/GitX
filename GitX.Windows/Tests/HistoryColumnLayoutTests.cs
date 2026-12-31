using System.Text.Json;
using GitX.Client;

internal static class HistoryColumnLayoutTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        TestWideGraphLaneCountUncappedDefaultCapped(check);
        TestResolvePreservesSavedWidthsAndProtectsDescription(check);
        TestDragClampingDirectionBoundsAndDescriptionMinimum(check);
        TestGuideXMatchesColumnBoundaries(check);
        TestPerRepositoryPersistenceAndLegacyDecode(root, check);
        TestGraphScrollStateDirectionAndBounds(check);
    }

    private static Commit MakeCommit(int lane, Edge[]? through = null, Edge[]? incoming = null, Edge[]? outgoing = null) =>
        new(
            Guid.NewGuid().ToString("N") + "00000000",
            "abcdef0",
            "commit",
            "Tester",
            1_700_000_000,
            lane,
            0,
            incoming ?? [],
            outgoing ?? [],
            through ?? [],
            []);

    private static void TestWideGraphLaneCountUncappedDefaultCapped(Action<bool, string> check)
    {
        var outgoing = Enumerable.Range(0, 12).Select(i => new Edge(0, i, i % 8)).ToArray();
        var commits = new[] { MakeCommit(0, outgoing: outgoing) };
        int lanes = HistoryTableColumnLayout.LaneCount(commits);
        double contentWidth = HistoryTableColumnLayout.GraphContentWidth(lanes);
        double defaultWidth = HistoryTableColumnLayout.DefaultGraphWidth(lanes);

        check(lanes == 12, "wide graph lane count is uncapped");
        check(defaultWidth == HistoryTableColumnLayout.DefaultAutoMaxLanes * HistoryTableColumnLayout.LaneSpacing + 18.0,
            "default graph column width caps at 8 lanes");
        check(contentWidth > defaultWidth, "graph content width exceeds default capped width for 12 lanes");

        var resolved = HistoryTableColumnLayout.Resolve(
            cardWidth: 1200,
            isCompact: false,
            detailFontSize: 11,
            laneCount: lanes,
            preferences: new HistoryTableColumnPreferences());
        check(resolved.Graph == defaultWidth
              && resolved.GraphContentWidth == contentWidth
              && resolved.MaxGraphScrollOffset == contentWidth - defaultWidth
              && resolved.MaxGraphScrollOffset > 0,
            "resolve exposes positive max graph scroll offset for wide graphs");

        int withVirtual = HistoryTableColumnLayout.LaneCount(commits, virtualMergeLaneCount: 15);
        check(withVirtual == 15, "LaneCount includes virtual merge lane count when larger");
    }

    private static void TestResolvePreservesSavedWidthsAndProtectsDescription(Action<bool, string> check)
    {
        var prefs = new HistoryTableColumnPreferences(Graph: 320, Commit: 120, Author: 200, Date: 140);
        var wide = HistoryTableColumnLayout.Resolve(1200, isCompact: false, detailFontSize: 11, laneCount: 16, prefs);
        double expectedDesc = 1200 - HistoryTableColumnLayout.LeadingPadding - HistoryTableColumnLayout.TrailingPadding - wide.TotalFixedWidth;
        check(wide.Graph == 320
              && wide.Commit == 120
              && wide.Author == 200
              && wide.Date == 140
              && wide.Description == expectedDesc,
            "wide card preserves exact saved column widths");

        var narrow = HistoryTableColumnLayout.Resolve(560, isCompact: true, detailFontSize: 11, laneCount: 16, prefs);
        double minDesc = HistoryTableColumnLayout.MinDescriptionWidth(isCompact: true);
        check(narrow.Description >= minDesc - 2
              && narrow.Graph >= HistoryTableColumnLayout.MinWidth(HistoryTableColumn.Graph)
              && narrow.Commit >= HistoryTableColumnLayout.MinWidth(HistoryTableColumn.Commit)
              && narrow.Author >= HistoryTableColumnLayout.MinWidth(HistoryTableColumn.Author)
              && narrow.Date >= HistoryTableColumnLayout.MinWidth(HistoryTableColumn.Date)
              && narrow.TotalFixedWidth < wide.TotalFixedWidth,
            "narrow card shrinks fixed columns to protect description minimum");

        var restored = HistoryTableColumnLayout.Resolve(1200, isCompact: false, detailFontSize: 11, laneCount: 16, prefs);
        check(restored == wide, "widening restores original saved preferences without mutating them");
    }

    private static void TestDragClampingDirectionBoundsAndDescriptionMinimum(Action<bool, string> check)
    {
        const double cardWidth = 900;
        var current = HistoryTableColumnLayout.Resolve(
            cardWidth,
            isCompact: false,
            detailFontSize: 11,
            laneCount: 14,
            new HistoryTableColumnPreferences(Graph: 160, Commit: 90, Author: 120, Date: 90));

        double widenedGraph = HistoryTableColumnLayout.ClampedDraggedWidth(
            HistoryTableColumn.Graph, current.Graph, 80, current, cardWidth, isCompact: false);
        double narrowedGraph = HistoryTableColumnLayout.ClampedDraggedWidth(
            HistoryTableColumn.Graph, current.Graph, -400, current, cardWidth, isCompact: false);
        check(widenedGraph == 240 && narrowedGraph == HistoryTableColumnLayout.MinWidth(HistoryTableColumn.Graph),
            "graph divider widens rightward and clamps at min width");

        double usable = cardWidth - HistoryTableColumnLayout.LeadingPadding - HistoryTableColumnLayout.TrailingPadding;
        double minDesc = HistoryTableColumnLayout.MinDescriptionWidth(isCompact: false);

        foreach (var col in new[] { HistoryTableColumn.Commit, HistoryTableColumn.Author, HistoryTableColumn.Date })
        {
            double start = current.WidthFor(col);
            double widened = HistoryTableColumnLayout.ClampedDraggedWidth(col, start, -30, current, cardWidth, isCompact: false);
            double narrowed = HistoryTableColumnLayout.ClampedDraggedWidth(col, start, 500, current, cardWidth, isCompact: false);
            double maxed = HistoryTableColumnLayout.ClampedDraggedWidth(col, start, -2000, current, cardWidth, isCompact: false);
            double otherFixed = current.TotalFixedWidth - start;
            check(widened == start + 30
                  && narrowed == HistoryTableColumnLayout.MinWidth(col)
                  && maxed <= HistoryTableColumnLayout.MaxSavedWidth(col)
                  && usable - otherFixed - maxed >= minDesc,
                $"{col} divider widens leftward and enforces min/max/description bounds");
        }

        double maxedGraph = HistoryTableColumnLayout.ClampedDraggedWidth(
            HistoryTableColumn.Graph, current.Graph, 2000, current, cardWidth, isCompact: false);
        double otherForGraph = current.TotalFixedWidth - current.Graph;
        check(maxedGraph <= HistoryTableColumnLayout.MaxSavedWidth(HistoryTableColumn.Graph)
              && usable - otherForGraph - maxedGraph >= minDesc,
            "graph divider cannot exceed max width or squeeze description below minimum");
    }

    private static void TestGuideXMatchesColumnBoundaries(Action<bool, string> check)
    {
        const double cardWidth = 1000;
        var resolved = new ResolvedHistoryColumnWidths(Graph: 150, Description: 428, Commit: 90, Author: 180, Date: 130, GraphContentWidth: 260);
        double rightEdge = cardWidth - HistoryTableColumnLayout.TrailingPadding;
        check(HistoryTableColumnLayout.GuideX(HistoryTableColumn.Graph, resolved, cardWidth) == HistoryTableColumnLayout.LeadingPadding + 150
              && HistoryTableColumnLayout.GuideX(HistoryTableColumn.Date, resolved, cardWidth) == rightEdge - 130
              && HistoryTableColumnLayout.GuideX(HistoryTableColumn.Author, resolved, cardWidth) == rightEdge - 130 - 180
              && HistoryTableColumnLayout.GuideX(HistoryTableColumn.Commit, resolved, cardWidth) == rightEdge - 130 - 180 - 90,
            "GuideX matches each column divider edge exactly");
    }

    private static void TestPerRepositoryPersistenceAndLegacyDecode(string root, Action<bool, string> check)
    {
        var dir = Path.Combine(root, ".git", "history-columns-state");
        Directory.CreateDirectory(dir);
        var stateFile = Path.Combine(dir, "workspace.json");

        var state = new WorkspaceState();
        var repoA = state.Remember(Path.Combine(root, "repo-a"));
        var repoB = state.Remember(Path.Combine(root, "repo-b"));
        repoA.HistoryFocus = "graph";
        repoA.HistoryGraphFraction = 0.68;
        repoA.HistoryFileListWidth = 360;
        repoA.BranchDrawerWidth = 240;
        new HistoryTableColumnPreferences(Graph: 280, Commit: 96, Author: 164, Date: 112).ApplyTo(repoA);
        state.Save(stateFile);

        var reloaded = WorkspaceState.Load(stateFile);
        var loadedA = reloaded.Projects.Single(p => p.Root == repoA.Root);
        var loadedB = reloaded.Projects.Single(p => p.Root == repoB.Root);
        check(loadedA.HistoryGraphColumnWidth == 280
              && loadedA.HistoryCommitColumnWidth == 96
              && loadedA.HistoryAuthorColumnWidth == 164
              && loadedA.HistoryDateColumnWidth == 112
              && loadedB.HistoryGraphColumnWidth == null
              && loadedB.HistoryCommitColumnWidth == null,
            "history column widths persist independently per repository");

        HistoryTableColumnPreferences.FromProject(loadedA).With(HistoryTableColumn.Graph, null).ApplyTo(loadedA);
        reloaded.Save(stateFile);
        var afterReset = WorkspaceState.Load(stateFile).Projects.Single(p => p.Root == repoA.Root);
        check(afterReset.HistoryGraphColumnWidth == null
              && afterReset.HistoryCommitColumnWidth == 96
              && afterReset.HistoryAuthorColumnWidth == 164
              && afterReset.HistoryDateColumnWidth == 112
              && afterReset.HistoryFocus == "graph"
              && afterReset.HistoryGraphFraction == 0.68
              && afterReset.HistoryFileListWidth == 360
              && afterReset.BranchDrawerWidth == 240,
            "resetting one column width preserves all other layout fields");

        var legacy = JsonSerializer.Deserialize<Project>("{\"Root\":\"C:/legacy\",\"HistoryFocus\":\"both\",\"HistoryGraphFraction\":0.6}")!;
        legacy.NormalizeHistoryLayout();
        check(legacy.HistoryGraphColumnWidth == null
              && legacy.HistoryCommitColumnWidth == null
              && legacy.HistoryAuthorColumnWidth == null
              && legacy.HistoryDateColumnWidth == null
              && legacy.HistoryGraphFraction == 0.6,
            "legacy Project JSON without column width keys deserializes cleanly");

        afterReset.HistoryGraphColumnWidth = -10;
        afterReset.HistoryCommitColumnWidth = 0;
        afterReset.HistoryAuthorColumnWidth = 24;
        afterReset.HistoryDateColumnWidth = 999;
        afterReset.NormalizeHistoryLayout();
        check(afterReset.HistoryGraphColumnWidth == null
              && afterReset.HistoryCommitColumnWidth == null
              && afterReset.HistoryAuthorColumnWidth == HistoryTableColumnLayout.MinWidth(HistoryTableColumn.Author)
              && afterReset.HistoryDateColumnWidth == HistoryTableColumnLayout.MaxSavedWidth(HistoryTableColumn.Date)
              && HistoryTableColumnLayout.SanitizeSavedWidth(double.NaN, HistoryTableColumn.Graph) == null
              && HistoryTableColumnLayout.SanitizeSavedWidth(double.PositiveInfinity, HistoryTableColumn.Commit) == null
              && HistoryTableColumnLayout.SanitizeSavedWidth(1200, HistoryTableColumn.Graph) == HistoryTableColumnLayout.MaxSavedWidth(HistoryTableColumn.Graph),
            "invalid and out-of-range column widths are sanitized");
    }

    private static void TestGraphScrollStateDirectionAndBounds(Action<bool, string> check)
    {
        var scroll = new HistoryGraphScrollState();
        check(scroll.Offset == 0, "graph scroll starts at 0");

        scroll.ScrollByDeltaX(-45, maxOffset: 120);
        check(scroll.Offset == 45, "negative deltaX scrolls graph rightward");

        scroll.ScrollByDeltaX(-200, maxOffset: 120);
        check(scroll.Offset == 120, "graph scroll clamps at maxOffset");

        scroll.ScrollBy(-50, maxOffset: 120);
        check(scroll.Offset == 70, "ScrollBy negative offsetDelta scrolls back left");

        scroll.Clamp(maxOffset: 30);
        check(scroll.Offset == 30, "Clamp pulls offset down when column widens");

        scroll.ScrollByDeltaX(-20, maxOffset: 0);
        check(scroll.Offset == 0, "graph scroll resets to 0 when maxOffset is 0");

        scroll.SetOffset(250, maxOffset: 100);
        check(scroll.Offset == 100, "SetOffset clamps upper bound");
        scroll.SetOffset(-20, maxOffset: 100);
        check(scroll.Offset == 0, "SetOffset clamps lower bound");

        scroll.SetOffset(40, maxOffset: 100);
        check(scroll.Reset() && scroll.Offset == 0 && !scroll.Reset(), "Reset returns true only when changing offset");
    }
}
