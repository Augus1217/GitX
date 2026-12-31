using GitX.Client;

internal static class WindowLayoutAndGeometryTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        TestSidebarWidthNormalizationAndFit(check);
        TestSidebarWidthPersistence(root, check);
        TestToolWindowGeometry(check);
    }

    private static void TestSidebarWidthNormalizationAndFit(Action<bool, string> check)
    {
        check(WorkspaceState.NormalizeSidebarWidth(null) == null, "sidebar null width stays null");
        check(WorkspaceState.NormalizeSidebarWidth(0) == null, "sidebar zero width resets to null");
        check(WorkspaceState.NormalizeSidebarWidth(-50) == null, "sidebar negative width resets to null");
        check(WorkspaceState.NormalizeSidebarWidth(double.NaN) == null, "sidebar NaN width resets to null");
        check(WorkspaceState.NormalizeSidebarWidth(100) == WorkspaceState.MinSidebarWidth, "sidebar width clamps up to minimum");
        check(WorkspaceState.NormalizeSidebarWidth(900) == WorkspaceState.MaxSidebarWidth, "sidebar width clamps down to maximum");
        check(WorkspaceState.NormalizeSidebarWidth(310) == 310, "sidebar valid width preserved");

        check(WorkspaceState.FitSidebarWidth(null, 1280) == WorkspaceState.DefaultSidebarWidth, "sidebar uses default when unsaved");
        check(WorkspaceState.FitSidebarWidth(400, 1280) == 400, "sidebar keeps preferred width when space allows");
        check(WorkspaceState.FitSidebarWidth(400, 800) == 800 - WorkspaceState.SidebarSplitterWidth - WorkspaceState.MinMainWorkspaceWidth,
            "sidebar shrinks to protect minimum workspace width");
        check(WorkspaceState.FitSidebarWidth(400, 500) == WorkspaceState.MinSidebarWidth,
            "sidebar never shrinks below minimum width");
    }

    private static void TestSidebarWidthPersistence(string root, Action<bool, string> check)
    {
        var path = Path.Combine(root, "sidebar-width-workspace.json");
        var state = new WorkspaceState { SidebarWidth = 318 };
        state.Save(path);
        var loaded = WorkspaceState.Load(path);
        check(loaded.SidebarWidth == 318, "sidebar width persists across save and load");

        var legacyPath = Path.Combine(root, "sidebar-width-legacy.json");
        File.WriteAllText(legacyPath, "{}");
        var legacy = WorkspaceState.Load(legacyPath);
        check(legacy.SidebarWidth == null, "legacy workspace.json loads null sidebar width");

        var outOfRangePath = Path.Combine(root, "sidebar-width-oob.json");
        File.WriteAllText(outOfRangePath, "{\"SidebarWidth\":999}");
        var sanitized = WorkspaceState.Load(outOfRangePath);
        check(sanitized.SidebarWidth == WorkspaceState.MaxSidebarWidth, "out-of-range sidebar width clamps on load");
    }

    private static void TestToolWindowGeometry(Action<bool, string> check)
    {
        var normal = ToolWindowGeometry.ComputeInitialBounds(1160, 760, 760, 480, 0, 0, 1920, 1040, cascadeIndex: 0);
        check(normal.Width == 1160 && normal.Height == 760
            && normal.X == (1920 - 1160) / 2
            && normal.Y == (1040 - 760) / 2
            && normal.MinWidth == 760 && normal.MinHeight == 480,
            "tool window centers normally on 1080p work area");

        var cascaded = ToolWindowGeometry.ComputeInitialBounds(1160, 760, 760, 480, 0, 0, 1920, 1040, cascadeIndex: 2);
        check(cascaded.X == normal.X + 56 && cascaded.Y == normal.Y + 56,
            "multiple tool windows cascade diagonally");

        var tight = ToolWindowGeometry.ComputeInitialBounds(1160, 760, 760, 480, 100, 50, 800, 600, cascadeIndex: 5);
        check(tight.Width <= 800 && tight.Height <= 600
            && tight.MinWidth == 760 && tight.MinHeight == 480
            && tight.X >= 100 && tight.X + tight.Width <= 900
            && tight.Y >= 50 && tight.Y + tight.Height <= 650,
            "tool window clamps size and cascaded position within small work area");

        var tiny = ToolWindowGeometry.ComputeInitialBounds(1160, 760, 760, 480, 0, 0, 640, 400, cascadeIndex: 3);
        check(tiny.MinWidth == 640 && tiny.MinHeight == 400 && tiny.Width == 640 && tiny.Height == 400,
            "tool window shrinks minimum bounds when work area is smaller than preferred minimum");
    }
}
