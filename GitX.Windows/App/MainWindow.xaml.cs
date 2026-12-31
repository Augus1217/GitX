using System.Numerics;
using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace GitX.Desktop;

public sealed partial class MainWindow : Window
{
    private Repository? repo;
    private Snapshot? snapshot;
    private bool rebasePausedForEdit;
    private string? workspaceSummary;
    private Commit[] commits = [];
    private CancellationTokenSource? preview;
    private CancellationTokenSource? commitPreview;
    private readonly CancellationTokenSource lifetime = new();

    private bool busy;
    private bool updating;
    private bool sidebarVisible = true;
    private bool branchDrawerVisible = true;
    private bool commitTreeMode;
    private static readonly HashSet<MainWindow> OpenWindows = [];
    private string topMode = "dashboard"; // "dashboard" | "stats" | "workspace" | "empty"
    private string workspaceTab = "history"; // "changes" | "history" | "branches" | "stats"
    private string changesViewMode = "changelists"; // "changelists" | "staging"
    private string branchSubTab = "local"; // "local" | "stash" | "tag" | "worktree" | "remote"
    private Change? selectedChange;
    private string? selectedCommitHash;
    private int historyLimit = 200;
    private readonly DispatcherTimer memoryTrimTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly ThemeShadow cardShadow = new();
    private long lastMemoryTrimTick;
    private bool showingHistory => topMode == "workspace" && workspaceTab == "history";
    private bool IsDark => Shell.RequestedTheme == ElementTheme.Dark
        || (Shell.RequestedTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);

    private static string T(string zh, string en) =>
        Assistant.IsChineseLanguage(State.Language) ? zh : en;

    public MainWindow(bool restoreSession = true)
    {
        InitializeComponent();
        InitializeCardShadows();
        Title = "GitX";
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "GitX.ico");
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        }
        catch { }
        InitializeWorkspace();
        ApplySidebarWidth();
        GitCredentials.UseChinese = () => Assistant.IsChineseLanguage(State.Language);
        try
        {
            int w = Math.Clamp(State.WindowWidth, 900, 3840);
            int h = Math.Clamp(State.WindowHeight, 600, 2160);
            AppWindow.Resize(new SizeInt32(w, h));
            if (State.WindowMaximized && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op)
                op.Maximize();
        }
        catch { }
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarDragArea);
        }
        catch { }
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && MicaController.IsSupported())
                SystemBackdrop = new MicaBackdrop();
        }
        catch { }
        memoryTrimTimer.Tick += (_, _) =>
        {
            memoryTrimTimer.Stop();
            long now = Environment.TickCount64;
            if (now - lastMemoryTrimTick < 10_000) return;
            lastMemoryTrimTick = now;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: true);
        };
        AttachContextMenus();
        InitializeHistoryColumnHandles();
        ApplyTitleBarColors();
        UpdateAmbientCanvas();
        OpenWindows.Add(this);
        topMode = State.DefaultNonWorkspaceTopMode();
        Localize();
        ApplyChromeTypography();
        ApplyGlobalNavLayout();
        if (restoreSession && State.OpenTabs.Count > 0)
        {
            foreach (var tabRoot in State.OpenTabs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Directory.Exists(tabRoot))
                {
                    var proj = State.Remember(tabRoot);
                    if (!tabs.Contains(proj)) tabs.Add(proj);
                }
            }
        }
        ApplyRepoTabBarVisibility();
        var (startupMode, startupRoot) = State.ResolveStartupTarget(
            restoreSession,
            State.ActiveTab,
            tabs.Select(p => p.Root),
            Directory.Exists);
        if (startupMode == "workspace" && !string.IsNullOrWhiteSpace(startupRoot))
        {
            SetTopMode(State.DefaultNonWorkspaceTopMode(), refresh: false);
            _ = Execute(async () =>
            {
                try { await Switch(startupRoot); }
                catch
                {
                    SetTopMode(State.DefaultNonWorkspaceTopMode());
                    throw;
                }
            });
        }
        else
        {
            SetTopMode(startupMode);
        }
        _ = RefreshDashboardDataAsync();
        Closed += (_, _) =>
        {
            OpenWindows.Remove(this);
            CloseOwnedToolWindows();
            lifetime.Cancel();
            mergeInsightsCts?.Cancel();
            memoryTrimTimer.Stop();
            preview?.Cancel();
            commitPreview?.Cancel();
            StopWatching();
            SaveDraft();
            SaveSessionState();
            Save();
        };
    }

    private void SaveSessionState()
    {
        try
        {
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op
                && op.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
            {
                State.WindowMaximized = true;
            }
            else
            {
                State.WindowMaximized = false;
                var size = AppWindow.Size;
                if (size.Width >= 900 && size.Height >= 600)
                {
                    State.WindowWidth = size.Width;
                    State.WindowHeight = size.Height;
                }
            }
        }
        catch { }

        if (ExtraWindows.Count == 0 || !ExtraWindows.Contains(this))
        {
            State.OpenTabs.Clear();
            foreach (var t in tabs) State.OpenTabs.Add(t.Root);
            State.ActiveTab = topMode == "workspace" && repo != null ? repo.Root : "";
        }
    }

    private void ScheduleMemoryTrim()
    {
        if (lifetime.IsCancellationRequested) return;
        memoryTrimTimer.Stop();
        memoryTrimTimer.Start();
    }

    private void ClearChangesVisuals()
    {
        preview?.Cancel();
        preview = null;
        changeRows.Clear();
        ChangesListHost.Children.Clear();
        ClearChangePreview();
    }

    private void ClearChangePreview()
    {
        selectedDiffLineKeys.Clear();
        currentChangeDiffLines = [];
        DiffScroll.ChangeView(0, 0, null, true);
        RenderCurrentChangeDiffSurface();
        ImageDiffHost.Child = null;
        ImageDiffHost.Visibility = Visibility.Collapsed;
        DiffStyleToggle.Visibility = Visibility.Visible;
    }

    private void ClearHistoryVisuals()
    {
        commitPreview?.Cancel();
        commitPreview = null;
        currentCommitDiffLines = [];
        History.ItemsSource = null;
        CommitFilesList.Items.Clear();
        CommitDiffLines.ItemsSource = null;
        CommitSideBySideHost.Children.Clear();
        CommitSideBySideHost.Visibility = Visibility.Collapsed;
        CommitImageDiffHost.Child = null;
        CommitImageDiffHost.Visibility = Visibility.Collapsed;
    }

    private void ClearWorkspaceVisuals()
    {
        ClearChangesVisuals();
        ClearHistoryVisuals();
        BranchesHost.Children.Clear();
        RepoStatsHost.Children.Clear();
    }

    private void TitleBarLayoutChanged(object sender, SizeChangedEventArgs args)
    {
        // Keep the search field in place without overlapping a taller, text-scaled title.
        if (ReferenceEquals(sender, TitleBarGrid) && args.NewSize.Height != args.PreviousSize.Height)
        {
            double inset = Math.Max(0, TabStripBackground.MinHeight - args.NewSize.Height);
            SidebarPanel.Padding = new Thickness(0, inset, 0, 0);
        }
        UpdateTabsScrollMaxWidth();
    }

    private void UpdateTabsScrollMaxWidth()
    {
        double totalW = TitleBarGrid.ActualWidth;
        if (totalW <= 0) return;
        double brandW = TitleBarBrand.ActualWidth > 0 ? TitleBarBrand.ActualWidth : 124;
        double available = totalW - brandW - 96 - 148;
        TabsScroll.MaxWidth = Math.Max(80, available);
    }

    private void AttachCardShadow(UIElement element, float elevation = 16f)
    {
        try
        {
            element.Shadow = cardShadow;
            element.Translation = new Vector3(0, 0, elevation);
        }
        catch { }
    }

    private void InitializeCardShadows()
    {
        try { cardShadow.Receivers.Add(WorkspaceBackdrop); } catch { }
        AttachCardShadow(RepoHeaderCard, 18f);
        AttachCardShadow(BranchDrawer, 16f);
        AttachCardShadow(ChangesFilesCard, 16f);
        AttachCardShadow(ChangesDiffCard, 16f);
        AttachCardShadow(HistoryGraphCard, 16f);
        AttachCardShadow(CommitDetailCard, 16f);
        AttachCardShadow(CommitDiffCard, 16f);
    }

    private void UpdateAmbientCanvas()
    {
        var dark = IsDark;
        SidebarBackdrop.Background = GitXPalette.SidebarGradientBrush(dark);
        Color tint = topMode == "workspace" && repo != null
            ? GitXPalette.RepoBadgeColor(State.Remember(repo.Root).Name)
            : topMode == "stats"
                ? Color.FromArgb(255, 0x39, 0xB8, 0x7A)
                : Color.FromArgb(255, 0x32, 0xB5, 0xAD);
        AmbientGlowPrimary.Background = GitXPalette.AmbientPrimaryGlow(tint, dark);
        AmbientGlowSecondary.Background = GitXPalette.AmbientSecondaryGlow(dark);
    }

    private void ApplyTitleBarColors()
    {
        try
        {
            var tb = AppWindow.TitleBar;
            tb.BackgroundColor = Colors.Transparent;
            tb.InactiveBackgroundColor = Colors.Transparent;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            var fg = IsDark ? Color.FromArgb(255, 0xE5, 0xE7, 0xEB) : Color.FromArgb(255, 0x1F, 0x29, 0x37);
            var muted = IsDark ? Color.FromArgb(255, 0x6B, 0x72, 0x80) : Color.FromArgb(255, 0x9C, 0xA3, 0xAF);
            var hover = IsDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
            tb.ButtonForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = muted;
            tb.ButtonHoverForegroundColor = fg;
            tb.ButtonHoverBackgroundColor = hover;
        }
        catch { }
    }

    private void Localize()
    {
        SidebarFilter.PlaceholderText = T("过滤仓库…", "Filter repositories…");
        GlobalOverviewLabel.Text = T("全局总览", "Overview");
        GlobalStatsLabel.Text = T("数据统计", "Analytics");
        AddRepoBtn.Content = T("+ 添加", "+ Add");
        ToolTipService.SetToolTip(ThemeLightBtn, T("浅色主题", "Light theme"));
        ToolTipService.SetToolTip(ThemeDarkBtn, T("深色主题", "Dark theme"));
        ToolTipService.SetToolTip(ThemeSystemBtn, T("跟随系统", "System theme"));
        ToolTipService.SetToolTip(SettingsBtn, T("设置与更新", "Preferences & Updates"));
        ToolTipService.SetToolTip(ToggleSidebarBtn, T("显示/隐藏侧边栏", "Toggle sidebar"));

        PullButton.Content = T("拉取 ▾", "Pull ▾");
        PushButton.Content = T("推送 ▾", "Push ▾");
        FetchButton.Content = T("抓取", "Fetch");
        StashButton.Content = T("贮藏", "Stash");
        BranchButton.Content = T("+ 分支", "+ Branch");
        CompareQuickButton.Content = T("对比", "Compare");
        ReflogQuickButton.Content = T("恢复", "Reflog");
        ReflogHistoryBtn.Content = T("恢复", "Reflog");
        ToolTipService.SetToolTip(ReflogQuickButton, T("操作历史与恢复 (Reflog)", "Operation History & Recovery (Reflog)"));
        ToolTipService.SetToolTip(ReflogHistoryBtn, T("操作历史与恢复 (Reflog)", "Operation History & Recovery (Reflog)"));
        OpResolveBtn.Content = T("前往解决", "Resolve");
        OpSkipBtn.Content = T("跳过此提交", "Skip Commit");
        UpdateDiffStyleButtons();
        ToolTipService.SetToolTip(RefreshButton, T("刷新 (F5)", "Refresh (F5)"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RefreshButton, T("刷新", "Refresh"));
        ToolTipService.SetToolTip(RepoBranchButton, T("切换或搜索分支", "Switch or search branches"));

        TabBranchesBtn.Content = T("分支贮藏", "Branches");
        TabStatsBtn.Content = T("仓库统计", "Stats");
        ToggleBranchDrawerBtn.Content = T("分支栏", "Refs");
        ToolTipService.SetToolTip(BranchSplitter, T("拖动调整分支栏宽度，双击恢复默认宽度",
            "Drag to resize the branch panel. Double-click to reset."));
        FocusGraphBtn.Content = T("仅提交图", "Graph");
        FocusSplitBtn.Content = T("分栏", "Split");
        FocusDetailsBtn.Content = T("仅详情", "Details");
        BackToSplitBtn.Content = T("返回分栏", "Back to split");
        ToolTipService.SetToolTip(FocusGraphBtn, T("仅显示提交历史图", "Show commit graph only"));
        ToolTipService.SetToolTip(FocusSplitBtn, T("上下分栏显示提交图与详情", "Show commit graph and details"));
        ToolTipService.SetToolTip(FocusDetailsBtn, T("仅显示提交详情与差异", "Show commit details and diff only"));
        ToolTipService.SetToolTip(HistoryVSplitter, T("拖动调整提交图与详情比例，双击恢复默认", "Drag to resize graph and details, double-click to reset"));
        ToolTipService.SetToolTip(HistoryHSplitter, T("拖动调整文件列表宽度，双击恢复默认", "Drag to resize file list width, double-click to reset"));
        ToolTipService.SetToolTip(CompareCommitsBtn, T("与固定基准或工作区对比（也可按住 Ctrl 点击两条提交）", "Compare commits (or Ctrl+Click a second commit)"));
        TabChangelistsBtn.Content = T("变更列表", "Changelists");
        TabStagingBtn.Content = T("暂存区", "Staging");
        ToolTipService.SetToolTip(NewChangelistBtn, T("新建变更列表", "New changelist"));

        Filter.PlaceholderText = T("筛选文件或分组…", "Filter files or lists…");
        HistoryFilter.PlaceholderText = T("搜索提交信息…", "Search commits…");
        ComposerTitle.Text = T("提交说明", "Commit message");
        ClearMessageBtn.Content = T("清空", "Clear");
        AiButton.Content = T("✨ AI 生成", "✨ AI");
        Message.PlaceholderText = T("摘要（如 feat(ui): 优化布局）", "Summary (e.g. feat(ui): refine layout)");
        AmendCheck.Content = "Amend";
        CommitPushCheck.Content = T("提交后推送", "Commit & Push");
        PreviewHistoryBtn.Content = T("历史", "History");
        PreviewBlameBtn.Content = "Blame";

        PinBaseBtn.Content = pinnedCompareBase == null
            ? T("固定基准", "Pin base")
            : T($"基准: {pinnedCompareBase.Ref[..Math.Min(7, pinnedCompareBase.Ref.Length)]}", $"Base: {pinnedCompareBase.Ref[..Math.Min(7, pinnedCompareBase.Ref.Length)]}");
        CompareCommitsBtn.Content = T("对比", "Compare");
        OpenTreeBtn.Content = T("文件树", "File tree");
        CommitActionsBtn.Content = T("提交操作 ▾", "Actions ▾");
        LoadMoreHistoryBtn.Content = T("加载更多 (+200)", "Load more (+200)");
        ColGraph.Text = T("图表", "Graph");
        ColDesc.Text = T("描述与分支", "Description");
        ColHash.Text = T("提交", "Commit");
        ColAuthor.Text = T("作者", "Author");
        ColTime.Text = T("时间", "Time");
        CommitTabChangedBtn.Content = T("本次变更", "Changed");
        CommitTabTreeBtn.Content = T("完整文件树", "File tree");
        UpdateHistoryColumnTooltips();

        if (snapshot == null)
        {
            TabChangesBtn.Content = T("文件状态", "Changes");
            TabHistoryBtn.Content = T("提交历史", "History");
            Notice.Text = T("Ctrl+O 打开仓库   ·   Ctrl+K 快速切换   ·   F5 刷新", "Ctrl+O Open   ·   Ctrl+K Switch   ·   F5 Refresh");
        }

        BuildToolbar();
        RenderSidebar();
        UpdateNavButtonStyles();
        UpdateFilteredCommitNotice();
        if (topMode == "dashboard" && State.ShowGlobalOverview) RenderDashboard();
        else if (topMode == "stats" && State.ShowGlobalStats) _ = LoadStatsInto(StatsHost, true);
        else if (topMode == "empty") RenderEmptyView();
    }

    private void ApplyGlobalNavLayout()
    {
        GlobalNavGrid.Visibility = State.HasAnyGlobalNavEntry ? Visibility.Visible : Visibility.Collapsed;
        GlobalOverviewBtn.Visibility = State.ShowGlobalOverview ? Visibility.Visible : Visibility.Collapsed;
        GlobalStatsBtn.Visibility = State.ShowGlobalStats ? Visibility.Visible : Visibility.Collapsed;
        GlobalOverviewCol.Width = State.ShowGlobalOverview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        GlobalNavSpacerCol.Width = (State.ShowGlobalOverview && State.ShowGlobalStats) ? new GridLength(8) : new GridLength(0);
        GlobalStatsCol.Width = State.ShowGlobalStats ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    private void ApplyGlobalNavVisibility(bool refreshIfChanged = true)
    {
        ApplyGlobalNavLayout();
        var (fallbackMode, fallbackRoot) = State.ResolveVisibilityFallback(
            topMode,
            repo?.Root,
            recent.Select(p => p.Root),
            tabs.Select(p => p.Root),
            Directory.Exists);

        if (fallbackMode == "workspace" && !string.IsNullOrWhiteSpace(fallbackRoot))
        {
            if (repo != null && string.Equals(repo.Root, fallbackRoot, StringComparison.OrdinalIgnoreCase))
            {
                SetTopMode("workspace", refresh: refreshIfChanged);
            }
            else
            {
                SetTopMode(State.DefaultNonWorkspaceTopMode(), refresh: false);
                _ = Execute(async () =>
                {
                    try { await Switch(fallbackRoot); }
                    catch
                    {
                        SetTopMode(State.DefaultNonWorkspaceTopMode());
                        throw;
                    }
                });
            }
        }
        else if (fallbackMode != topMode)
        {
            SetTopMode(fallbackMode, refresh: refreshIfChanged);
        }
        else if (topMode == "dashboard")
        {
            RenderDashboard();
        }
        else if (topMode == "empty")
        {
            RenderEmptyView();
        }
        UpdateNavButtonStyles();
    }

    private void SetTopMode(string mode, bool refresh = true)
    {
        if ((mode == "dashboard" && !State.ShowGlobalOverview) || (mode == "stats" && !State.ShowGlobalStats))
            mode = State.DefaultNonWorkspaceTopMode();
        bool changed = topMode != mode;
        if (changed) statsRequest?.Cancel();
        if (mode != "workspace")
        {
            refreshQueue.Clear();
            workspaceRefresh?.Cancel();
        }
        topMode = mode;
        // The repository card has space above its buttons. Scrollable pages need
        // the full caption height, and a visible tab strip still reserves 46 DIPs.
        TitleBarGrid.MinHeight = mode == "workspace" ? 24 : 32;
        DashboardView.Visibility = mode == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        StatsView.Visibility = mode == "stats" ? Visibility.Visible : Visibility.Collapsed;
        EmptyView.Visibility = mode == "empty" ? Visibility.Visible : Visibility.Collapsed;
        Workspace.Visibility = mode == "workspace" ? Visibility.Visible : Visibility.Collapsed;
        if (mode != "dashboard") DashboardHost.Children.Clear();
        if (mode != "stats") StatsHost.Children.Clear();
        if (mode != "empty") EmptyHost.Children.Clear();
        if (mode != "workspace") ClearWorkspaceVisuals();
        UpdateAmbientCanvas();
        UpdateNavButtonStyles();
        if (changed) ScheduleMemoryTrim();
        if (!refresh) return;
        if (mode == "dashboard") RenderDashboard();
        else if (mode == "stats") _ = Execute(() => LoadStatsInto(StatsHost, true));
        else if (mode == "empty") RenderEmptyView();
        else if (mode == "workspace" && repo != null) SetWorkspaceTab(workspaceTab);
    }

    private void SetWorkspaceTab(string tab, bool refresh = true)
    {
        bool changed = workspaceTab != tab;
        if (changed && workspaceTab == "stats") statsRequest?.Cancel();
        if (workspaceTab == "history" && tab != "history" && History.SelectedItem is LogItem current)
            selectedCommitHash = current.Value.Hash;
        workspaceTab = tab;
        ChangesPane.Visibility = tab == "changes" ? Visibility.Visible : Visibility.Collapsed;
        HistoryPane.Visibility = tab == "history" ? Visibility.Visible : Visibility.Collapsed;
        BranchesPane.Visibility = tab == "branches" ? Visibility.Visible : Visibility.Collapsed;
        RepoStatsPane.Visibility = tab == "stats" ? Visibility.Visible : Visibility.Collapsed;
        if (tab != "changes") ClearChangesVisuals();
        if (tab != "history") ClearHistoryVisuals();
        if (tab != "branches") BranchesHost.Children.Clear();
        if (tab != "stats") RepoStatsHost.Children.Clear();
        UpdateNavButtonStyles();
        if (changed) ScheduleMemoryTrim();
        if (!refresh || repo == null) return;
        if (tab == "history") ApplyHistoryLayout();
        if (tab == "branches") _ = Execute(() => RefreshBranchViews());
        else if (tab == "stats") _ = Execute(() => LoadStatsInto(RepoStatsHost, false));
        else Populate();
    }

    private void UpdateNavButtonStyles()
    {
        var dark = IsDark;
        void StyleSeg(Button btn, bool active, bool primaryPill = false)
        {
            if (active)
            {
                btn.Background = primaryPill ? GitXPalette.AccentBrush(dark) : GitXPalette.CardBrush(dark);
                btn.Foreground = primaryPill
                    ? GitXPalette.WhiteBrush
                    : GitXPalette.TextPrimary(dark);
            }
            else
            {
                btn.Background = GitXPalette.TransparentBrush;
                btn.Foreground = GitXPalette.TextSecondary(dark);
            }
        }

        var overviewActive = topMode == "dashboard";
        GlobalOverviewBtn.Background = overviewActive ? GitXPalette.AccentBrush(dark) : GitXPalette.CardBrush(dark);
        GlobalOverviewBtn.Foreground = overviewActive ? GitXPalette.WhiteBrush : GitXPalette.TextPrimary(dark);
        GlobalOverviewBtn.BorderBrush = overviewActive ? GitXPalette.AccentBrush(dark) : GitXPalette.CardBorderBrush(dark);
        OverviewCountPill.Background = overviewActive
            ? GitXPalette.GetBrush(Color.FromArgb(64, 255, 255, 255))
            : GitXPalette.GetBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
        OverviewCountText.Foreground = overviewActive ? GitXPalette.WhiteBrush : GitXPalette.TextSecondary(dark);

        var statsActive = topMode == "stats";
        GlobalStatsBtn.Background = statsActive ? GitXPalette.ChangeBrush('A', dark) : GitXPalette.CardBrush(dark);
        GlobalStatsBtn.Foreground = statsActive ? GitXPalette.WhiteBrush : GitXPalette.TextPrimary(dark);
        GlobalStatsBtn.BorderBrush = statsActive ? GitXPalette.ChangeBrush('A', dark) : GitXPalette.CardBorderBrush(dark);

        StyleSeg(TabChangesBtn, topMode == "workspace" && workspaceTab == "changes");
        StyleSeg(TabHistoryBtn, topMode == "workspace" && workspaceTab == "history");
        StyleSeg(TabBranchesBtn, topMode == "workspace" && workspaceTab == "branches");
        StyleSeg(TabStatsBtn, topMode == "workspace" && workspaceTab == "stats");

        ToggleBranchDrawerBtn.Background = branchDrawerVisible ? GitXPalette.AccentSoftBrush(dark) : GitXPalette.PillBrush(dark);
        ToggleBranchDrawerBtn.Foreground = branchDrawerVisible ? GitXPalette.AccentBrush(dark) : GitXPalette.TextSecondary(dark);
        HistoryFocusBar.Visibility = topMode == "workspace" && workspaceTab == "history"
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateHistoryFocusStyles();

        StyleSeg(CommitTabChangedBtn, !commitTreeMode);
        StyleSeg(CommitTabTreeBtn, commitTreeMode);
        StyleSeg(TabChangelistsBtn, changesViewMode == "changelists");
        StyleSeg(TabStagingBtn, changesViewMode == "staging");
    }

    private void TabChangelistsClicked(object sender, RoutedEventArgs args)
    {
        changesViewMode = "changelists";
        UpdateNavButtonStyles();
        if (snapshot != null) RenderChangesList();
    }

    private void TabStagingClicked(object sender, RoutedEventArgs args)
    {
        changesViewMode = "staging";
        UpdateNavButtonStyles();
        if (snapshot != null) RenderChangesList();
    }

    private async void NewChangelistClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null) await Execute(() => CreateChangelistDialog());
    }

    private void ToggleSidebarClicked(object sender, RoutedEventArgs args)
    {
        sidebarVisible = !sidebarVisible;
        CancelSidebarDrag();
        ApplySidebarWidth();
        if (topMode == "empty") RenderEmptyView();
    }

    private void ToggleBranchDrawerClicked(object sender, RoutedEventArgs args)
    {
        branchDrawerVisible = !branchDrawerVisible;
        CancelBranchDrag();
        BranchDrawer.Visibility = BranchSplitter.Visibility = branchDrawerVisible ? Visibility.Visible : Visibility.Collapsed;
        ApplyBranchDrawerWidth();
        UpdateNavButtonStyles();
        if (!branchDrawerVisible)
        {
            BranchDrawerHost.Children.Clear();
            ScheduleMemoryTrim();
        }
        else if (repo != null)
        {
            _ = RefreshBranchViews();
        }
    }

    private void GlobalOverviewClicked(object sender, RoutedEventArgs args)
    {
        if (State.ShowGlobalOverview) SetTopMode("dashboard");
    }

    private void GlobalStatsClicked(object sender, RoutedEventArgs args)
    {
        if (State.ShowGlobalStats) SetTopMode("stats");
    }
    private void TabChangesClicked(object sender, RoutedEventArgs args) => SetWorkspaceTab("changes");
    private void TabHistoryClicked(object sender, RoutedEventArgs args) => SetWorkspaceTab("history");
    private void TabBranchesClicked(object sender, RoutedEventArgs args) => SetWorkspaceTab("branches");
    private void TabStatsClicked(object sender, RoutedEventArgs args) => SetWorkspaceTab("stats");

    private void ThemeLightClicked(object sender, RoutedEventArgs args) => ApplyQuickTheme("Light");
    private void ThemeDarkClicked(object sender, RoutedEventArgs args) => ApplyQuickTheme("Dark");
    private void ThemeSystemClicked(object sender, RoutedEventArgs args) => ApplyQuickTheme("Default");

    private void ApplyQuickTheme(string theme)
    {
        State.Theme = theme;
        if (Enum.TryParse<ElementTheme>(theme, out var et)) Shell.RequestedTheme = et;
        Save();
        ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        ApplyTitleBarColors();
        UpdateAmbientCanvas();
        SyncToolWindowThemes();
        Localize();
        ApplyChromeTypography();
        if (tabs.Count > 0) DrawTabs();
        if (topMode != "workspace" || repo == null) return;

        UpdateHistoryColumnLayout();
        // Appearance changes are independent of Git data and must not race a pending read.
        if (snapshot != null) RenderWorkspaceStatus(snapshot, CountChangedFiles(snapshot), appearanceOnly: true);
        if (branchDrawerVisible && branchSnapshot != null) DrawBranchDrawer(repo, branchSnapshot);
        if (workspaceTab == "branches") DrawBranchesView();
        else if (workspaceTab == "stats") _ = LoadStatsInto(RepoStatsHost, false);
        else if (workspaceTab == "history")
        {
            Populate(preserveDetails: true);
            if (!commitTreeMode && CommitFilesList.Items.Count > 0)
            {
                int count = CommitFilesList.Items.Count;
                CommitTabChangedBtn.Content = T($"本次变更 ({count})", $"Changed ({count})");
                foreach (var item in CommitFilesList.Items.OfType<ListViewItem>())
                    if (item.Tag is CompareFile file) item.Content = CommitFileRow(file);
            }
            if (CommitFilesList.SelectedItem != null && currentCommitDiffLines.Length > 0)
                RenderCurrentCommitDiffSurface();
        }
        else
        {
            Populate(preserveDetails: true);
            if (currentChangeDiffLines.Length > 0) RenderCurrentChangeDiffSurface();
        }
    }

    private void ApplyRepoAccentSettings()
    {
        GitXPalette.ConfigureRepoAccent(State.RepoAccentMode, State.FixedRepoAccentIndex);
        UpdateAmbientCanvas();
        RenderSidebar();
        if (tabs.Count > 0) DrawTabs();
        if (repo != null)
            RepoAvatar.Content = GitXPalette.CreateRepoAvatar(State.Remember(repo.Root).Name, 36);
        UpdateHistoryColumnLayout();
        if (topMode == "dashboard") RenderDashboard();
        else if (topMode == "stats") _ = LoadStatsInto(StatsHost, true);
        else if (topMode == "empty") RenderEmptyView();
        else if (topMode == "workspace" && workspaceTab == "stats" && repo != null)
            _ = LoadStatsInto(RepoStatsHost, false);
    }

    private async void SettingsClicked(object sender, RoutedEventArgs args) => await Execute(Appearance);

    private async void OpenClicked(object sender, RoutedEventArgs args)
    {
        await Execute(async () =>
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;
            await Switch(folder.Path);
        });
    }

    private async void RefreshClicked(object sender, RoutedEventArgs args)
    {
        await RefreshWorkspace();
    }

    private async void FetchQuickClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null) await Execute(() => RunGit(() => repo.Fetch(lifetime.Token)));
    }

    private async void StashQuickClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null) await Execute(() => CreateRef(T("贮藏全部（含未跟踪）", "Stash all including untracked"), "stash"));
    }

    private async void NewBranchQuickClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null) await Execute(() => CreateRef(T("新建分支", "New branch"), "create"));
    }

    private async void CompareQuickClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null) await Execute(OpenComparePicker);
    }

    private async void AiClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null) await Execute(GenerateMessage);
    }

    private async void PreviewHistoryClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null && selectedChange != null)
            await Execute(() => OpenFileHistory(selectedChange.Path));
    }

    private async void PreviewBlameClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null && selectedChange != null)
            await Execute(() => OpenBlame(selectedChange.Path));
    }

    private void PinBaseClicked(object sender, RoutedEventArgs args)
    {
        if (History.SelectedItem is not LogItem row)
        {
            Notice.Text = T("请先在提交历史中选择一条记录。", "Select a commit first.");
            return;
        }
        var c = row.Value;
        pinnedCompareBase = new CompareEndpoint("commit", c.Hash, $"{c.ShortHash}  {c.Subject}");
        Localize();
        Notice.Text = T($"已固定对比基准：{c.ShortHash}", $"Pinned compare base: {c.ShortHash}");
    }

    private async void CompareCommitsClicked(object sender, RoutedEventArgs args)
    {
        if (repo == null) return;
        if (pinnedCompareBase != null)
        {
            var target = History.SelectedItem is LogItem row && row.Value.Hash != pinnedCompareBase.Ref
                ? new CompareEndpoint("commit", row.Value.Hash, $"{row.Value.ShortHash}  {row.Value.Subject}")
                : CompareEndpoint.WorkingTree(T("当前工作区", "Working tree"));
            await Execute(() => ShowCompareResult(pinnedCompareBase, target, false));
        }
        else await Execute(OpenComparePicker);
    }

    private async void OpenTreeClicked(object sender, RoutedEventArgs args)
    {
        if (repo == null) return;
        var rev = History.SelectedItem is LogItem row ? row.Value.Hash : "HEAD";
        await Execute(() => OpenHistoricalTree(rev));
    }

    private async void LoadMoreHistoryClicked(object sender, RoutedEventArgs args)
    {
        if (repo == null) return;
        await Execute(async () =>
        {
            historyLimit += 200;
            commits = await repo.History(lifetime.Token, historyLimit);
            TabHistoryBtn.Content = T($"提交历史 ({commits.Length})", $"History ({commits.Length})");
            LoadMoreHistoryBtn.Visibility = commits.Length >= historyLimit ? Visibility.Visible : Visibility.Collapsed;
            Populate();
        });
    }

    private void SetControlsEnabled(bool enabled)
    {
        Tabs.IsHitTestVisible = enabled;
        SidebarGroups.IsHitTestVisible = enabled;
        RefreshButton.IsEnabled = enabled && repo != null;
        RepoBranchButton.IsEnabled = enabled && repo != null;
        PullButton.IsEnabled = PushButton.IsEnabled = FetchButton.IsEnabled = StashButton.IsEnabled = enabled && repo != null;
        BranchButton.IsEnabled = CompareQuickButton.IsEnabled = ReflogQuickButton.IsEnabled = MoreToolsButton.IsEnabled = enabled && repo != null;
        Message.IsEnabled = History.IsEnabled = enabled;
        ChangesListHost.IsHitTestVisible = enabled;
        UpdateActions();
    }

    private void InterruptWorkspaceRefresh()
    {
        if (workspaceRefresh != null)
        {
            refreshQueue.Interrupt();
            // A new checkbox click can interrupt a late index notification.
            // Retry that check without promoting it to a full workspace load.
            QueueRefresh(indexOnly: checkingIndex);
            workspaceRefresh.Cancel();
        }
    }

    private async Task Execute(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        InterruptWorkspaceRefresh();
        SetControlsEnabled(false);
        Spinner.IsActive = true;
        try
        {
            // Commits, tab switches and other commands must observe the queued index writes.
            if (stageTask != null) await stageTask;
            lifetime.Token.ThrowIfCancellationRequested();
            await action();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Notice.Text = ex.Message; }
        finally
        {
            busy = false;
            Spinner.IsActive = false;
            SetControlsEnabled(true);
            ResumeManualRefresh();
        }
    }

    private async Task Load(Repository candidate, CancellationToken? refreshToken = null, Snapshot? knownStatus = null)
    {
        var token = refreshToken ?? lifetime.Token;
        bool refreshing = refreshToken.HasValue;
        bool switching = repo?.Root != candidate.Root;
        if (switching) historyLimit = 200;
        var operationTask = candidate.Operation(token);
        var statusTask = knownStatus == null ? candidate.Status(token) : Task.FromResult(knownStatus);
        var historyTask = candidate.History(token, historyLimit);
        await Task.WhenAll(operationTask, statusTask, historyTask);
        var status = await statusTask;
        var log = await historyTask;
        var nextOperation = await operationTask;
        bool pausedForEdit = nextOperation == "rebase" && !status.Changes.Any(c => c.Conflict)
            && await candidate.IsRebasePausedForEditAsync(token);
        var (branches, branchError) = refreshing ? await RefreshBranchViews(refreshToken) : default;
        token.ThrowIfCancellationRequested();
        if (refreshing && (repo != candidate || topMode != "workspace")) return;
        bool sameHistory = refreshing && WorkspaceRefresh.SameHistory(commits, log);
        bool sameChanges = refreshing && snapshot != null && snapshot.Changes.SequenceEqual(status.Changes);
        operation = nextOperation;
        rebasePausedForEdit = pausedForEdit;
        if (switching)
        {
            stageError = null;
            ResetMergeInsights();
            statsRequest?.Cancel();
            RepoStatsHost.Children.Clear();
            branchSnapshot = null;
            branchFolderExpansion.Clear();
            BranchDrawerHost.Children.Clear();
            BranchesHost.Children.Clear();
            SaveDraft();
            pinnedCompareBase = null;
            selectedCommitHash = null;
            previousSelectedCommitHash = null;
            jumpedCommit = null;
            AmendCheck.IsChecked = false;
            Message.Text = State.Remember(candidate.Root).Draft;
            Filter.Text = "";
            HistoryFilter.Text = "";
        }
        if (switching)
        {
            CancelBranchDrag();
            CancelHistoryColumnDrag();
            graphScrollState.Reset();
            historyColumnLayout.UpdateScrollOffset(0);
        }
        repo = candidate;
        snapshot = status;
        commits = log;
        if (!refreshing)
        {
            ApplyBranchDrawerWidth();
            var displayName = State.Remember(repo.Root).Name;
            Title = $"GitX  —  {displayName}";
            RepoAvatar.Content = GitXPalette.CreateRepoAvatar(displayName, 36);
            RepoName.Text = displayName;
            RepoPath.Text = repo.Root;
        }
        RepoBranchText.Text = status.Branch;
        var total = CountChangedFiles(status);
        var previousSummary = repoSummaries.GetValueOrDefault(repo.Root);
        var summary = new RepoSummary(repo.Root, true, status.Branch, total,
            status.Changes.Count(c => c.Conflict), previousSummary?.Ahead ?? 0, previousSummary?.Behind ?? 0,
            log.FirstOrDefault()?.Subject ?? "",
            log.FirstOrDefault()?.Timestamp ?? 0);
        repoSummaries[repo.Root] = summary;
        RenderWorkspaceStatus(status, total, branchError);
        if (!refreshing)
        {
            SetTopMode("workspace", refresh: false);
            SetWorkspaceTab(workspaceTab, refresh: false);
            ApplyHistoryLayout();
        }
        else UpdateActions();
        if (switching)
        {
            ActivateTab(candidate.Root);
            await Watch(candidate);
        }
        else
        {
            if (!refreshing) DrawTabs();
            if (!refreshing || summary != previousSummary) RenderSidebar();
        }
        if (!refreshing) branches = await RefreshBranchViews();
        if (workspaceTab == "stats")
        {
            if (!sameHistory || repoStatsDirty) await LoadStatsInto(RepoStatsHost, false, refreshToken);
        }
        else if (workspaceTab == "changes" && sameChanges)
        {
            // A second edit to an already modified file need not change its porcelain status.
            if (selectedChange != null) ShowSelection(refreshing: true);
        }
        else if (workspaceTab == "changes" || (workspaceTab == "history" && !sameHistory))
            Populate(preserveDetails: refreshing);
        if (!token.IsCancellationRequested && repo == candidate)
            _ = LoadMergeInsightsAsync(candidate, branches: branches, background: refreshing);
    }

    private static int CountChangedFiles(Snapshot status) => status.Changes.Select(c => c.Path).Distinct().Count();

    private void RenderWorkspaceStatus(Snapshot status, int total, string? branchError = null, bool appearanceOnly = false)
    {
        TabChangesBtn.Content = T($"文件状态 ({total})", $"Changes ({total})");
        TabHistoryBtn.Content = T($"提交历史 ({commits.Length})", $"History ({commits.Length})");
        LoadMoreHistoryBtn.Visibility = commits.Length >= historyLimit ? Visibility.Visible : Visibility.Collapsed;
        var dark = IsDark;
        string summary;
        if (operation != null || status.Changes.Any(c => c.Conflict))
        {
            int conflicts = status.Changes.Count(c => c.Conflict);
            RepoStatusPill.Background = GitXPalette.ChangeSoftBrush(conflicts > 0 ? 'U' : 'M', dark);
            RepoStatusText.Foreground = GitXPalette.ChangeBrush(conflicts > 0 ? 'U' : 'M', dark);
            RepoStatusText.Text = conflicts > 0
                ? $"{operation ?? "conflict"} · {conflicts} " + T("冲突", "conflicts")
                : rebasePausedForEdit
                    ? T("变基 · 编辑暂停中", "Rebase · Edit")
                    : $"{operation}";
            summary = conflicts > 0
                ? operation + T($"   {conflicts} 个冲突 · 可点击顶部横幅或冲突文件解决", $"   {conflicts} conflicts · Resolve from banner or file list")
                : rebasePausedForEdit
                    ? T("变基已停在 Edit 提交处，修改并暂存后点击「继续变基」。", "Rebase paused for Edit. Click Continue Rebase when ready.")
                    : T("冲突已全部解决，请点击顶部横幅继续完成操作。", "All conflicts resolved. Click Continue in the banner.");
        }
        else if (total > 0)
        {
            RepoStatusPill.Background = GitXPalette.GetBrush(Color.FromArgb(dark ? (byte)42 : (byte)28, 0xF0, 0x6A, 0x4E));
            RepoStatusText.Foreground = GitXPalette.GetBrush(dark ? Color.FromArgb(255, 0xFB, 0x92, 0x3C) : Color.FromArgb(255, 0xD9, 0x4E, 0x3B));
            RepoStatusText.Text = T($"{total} 处未提交改动", $"{total} uncommitted");
            summary = T($"{total} 个变更文件   ·   最近 {commits.Length} 条提交", $"{total} changed files   ·   {commits.Length} recent commits");
        }
        else
        {
            RepoStatusPill.Background = GitXPalette.ChangeSoftBrush('A', dark);
            RepoStatusText.Foreground = GitXPalette.ChangeBrush('A', dark);
            RepoStatusText.Text = T("✓ 工作区干净", "✓ Clean");
            summary = T($"工作区干净   ·   最近 {commits.Length} 条提交", $"Clean working tree   ·   {commits.Length} recent commits");
        }
        // A follow-up refresh must not immediately erase an index write error.
        if ((!appearanceOnly || Notice.Text == workspaceSummary) && (stageError == null || Notice.Text != stageError))
            Notice.Text = branchError ?? summary;
        workspaceSummary = summary;
        UpdateOperationBanner(status, rebasePausedForEdit);
    }

    private void FilterChanged(object sender, TextChangedEventArgs args)
    {
        if (snapshot != null) Populate();
    }

    private void HistoryFilterChanged(object sender, TextChangedEventArgs args)
    {
        if (snapshot != null) Populate();
    }

    private void Populate(bool preserveDetails = false)
    {
        if (snapshot == null || topMode != "workspace") return;
        updating = true;
        if (workspaceTab == "changes")
        {
            var previous = selectedChange;
            RenderChangesList();
            updating = false;
            ShowSelection(refreshing: preserveDetails && previous != null && previous == selectedChange);
            return;
        }
        if (workspaceTab == "history")
        {
            var dark = IsDark;
            string histQuery = HistoryFilter.Text.Trim();
            bool HistMatches(string s) => s.Contains(histQuery, StringComparison.OrdinalIgnoreCase);
            var previous = (History.SelectedItem as LogItem)?.Value;
            string? lastCommit = previous?.Hash ?? selectedCommitHash;
            var visibleCommits = commits
                .Where(c => HistMatches(c.Subject) || HistMatches(c.Author) || HistMatches(c.Hash))
                .ToList();
            if (jumpedCommit != null)
            {
                if (histQuery.Length == 0 && commits.Any(c => c.Hash == jumpedCommit.Hash))
                {
                    jumpedCommit = null;
                }
                else if (!visibleCommits.Any(c => c.Hash == jumpedCommit.Hash))
                {
                    var pinnedCommit = new Commit(jumpedCommit.Hash, jumpedCommit.ShortHash, jumpedCommit.Subject,
                        jumpedCommit.Author, jumpedCommit.Timestamp, 0, jumpedCommit.Color, [], [], [], jumpedCommit.Refs);
                    visibleCommits.Insert(0, pinnedCommit);
                }
            }

            mergeLayout = State.MergeDisplay.Enabled
                ? VirtualMergeLayout.Build(visibleCommits, mergeByBranch.Values,
                    showLines: State.MergeDisplay.Lines && histQuery.Length == 0)
                : VirtualMergeLayout.Empty;

            historyLaneCount = histQuery.Length == 0
                ? HistoryTableColumnLayout.LaneCount(commits, mergeLayout.LaneCount)
                : 2;
            double spacing = histQuery.Length == 0 ? HistoryTableColumnLayout.LaneSpacing : 0;
            UpdateHistoryColumnLayout();
            var histRows = visibleCommits.Select(c =>
            {
                bool isPinnedJump = jumpedCommit != null && c.Hash == jumpedCommit.Hash && !commits.Any(orig => orig.Hash == c.Hash);
                var segs = histQuery.Length == 0 ? mergeLayout.Segments.GetValueOrDefault(c.Hash) : null;
                var badge = mergeLayout.Badges.GetValueOrDefault(c.Hash);
                return new LogItem(c, isPinnedJump ? 0 : spacing, historyColumnLayout, currentHistoryColumns.GraphContentWidth, dark, segs, badge,
                    RowHeight: UI.HistoryRowHeight,
                    SubjectFontSize: UI.SubjectSize,
                    AuthorFontSize: UI.Body(12),
                    MetaFontSize: UI.Detail(11.5));
            }).ToArray();
            History.ItemsSource = histRows;
            var selected = histRows.FirstOrDefault(r => r.Value.Hash == lastCommit) ?? histRows.FirstOrDefault();
            History.SelectedItem = selected;
            selectedCommitHash = selected?.Value.Hash;
            updating = false;
            // Commit contents are immutable. Keep the selected file, preview and scroll position.
            if (!preserveDetails || previous == null || previous.Hash != selectedCommitHash)
                ShowSelectedCommitDetails();
            return;
        }
        updating = false;
    }

    private void HistorySelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!updating && snapshot != null)
        {
            var nextHash = (History.SelectedItem as LogItem)?.Value.Hash;
            if (nextHash != selectedCommitHash)
                previousSelectedCommitHash = selectedCommitHash;
            selectedCommitHash = nextHash;
            if (jumpedCommit != null && nextHash != null && nextHash != jumpedCommit.Hash)
                jumpedCommit = null;
            ShowSelectedCommitDetails();
        }
    }

    private async void CommitTabChangedClicked(object sender, RoutedEventArgs args)
    {
        commitTreeMode = false;
        UpdateNavButtonStyles();
        await LoadCommitFilesList();
    }

    private async void CommitTabTreeClicked(object sender, RoutedEventArgs args)
    {
        commitTreeMode = true;
        UpdateNavButtonStyles();
        await LoadCommitFilesList();
    }

    private async void ShowSelectedCommitDetails()
    {
        var commit = (History.SelectedItem as LogItem)?.Value;
        CommitDiffLines.ItemsSource = null;
        CommitDiffScroll.ChangeView(0, 0, null, true);
        if (repo == null || commit == null)
        {
            commitPreview?.Cancel();
            bool filtered = HistoryFilter.Text.Trim().Length > 0;
            CommitDetailSubject.Text = filtered
                ? T("当前筛选无匹配提交", "No matching commits")
                : T("选择一条提交查看详情", "Select a commit");
            CommitDetailMeta.Text = "";
            containingRefsCts?.Cancel();
            CommitContainingRefsBar.Children.Clear();
            CommitContainingRefsBar.Visibility = Visibility.Collapsed;
            CommitTabChangedBtn.Content = T("本次变更", "Changed");
            CommitDiffTitle.Text = T("差异预览", "Diff");
            CommitDiffHint.Text = filtered
                ? T("当前筛选条件没有匹配的提交", "No commits match the active filter")
                : "";
            CommitFilesList.Items.Clear();
            UpdateBackToSplitVisibility();
            return;
        }
        CommitDetailSubject.Text = commit.Subject;
        var dt = commit.Timestamp is >= -62135596800 and <= 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds(commit.Timestamp).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";
        CommitDetailMeta.Text = $"{commit.ShortHash}   {commit.Author}   {dt}";
        UpdateBackToSplitVisibility();
        _ = UpdateCommitContainingRefsBarAsync(commit);
        await LoadCommitFilesList();
    }

    private Grid CommitFileRow(CompareFile f)
    {
        var dark = IsDark;
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, Math.Max(0, UI.Row(2)), 0, Math.Max(0, UI.Row(2))) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var code = f.Status.Length > 0 ? f.Status[0] : 'M';
        var badge = GitXPalette.CreatePillBadge(f.Status, GitXPalette.ChangeColor(code, dark),
            Color.FromArgb(dark ? (byte)42 : (byte)28, GitXPalette.ChangeColor(code, dark).R,
                GitXPalette.ChangeColor(code, dark).G, GitXPalette.ChangeColor(code, dark).B), 10);
        Grid.SetColumn(badge, 0);
        var label = new TextBlock
        {
            Text = f.OldPath != null ? $"{f.OldPath} → {f.Path}" : f.Path,
            FontSize = UI.Body(11.5), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 1);
        var statText = f.IsBinary ? "Bin" : $"+{f.Additions} -{f.Deletions}";
        var stat = new TextBlock
        {
            Text = statText, FontSize = UI.Detail(10.5), FontFamily = GitXPalette.MonoFont,
            Foreground = GitXPalette.TextSecondary(dark), VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(stat, 2);
        row.Children.Add(badge);
        row.Children.Add(label);
        row.Children.Add(stat);
        return row;
    }

    private async Task LoadCommitFilesList()
    {
        var commit = (History.SelectedItem as LogItem)?.Value;
        CommitFilesList.Items.Clear();
        if (repo == null || commit == null) return;
        commitPreview?.Cancel();
        using var req = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        commitPreview = req;
        CommitDiffHint.Text = T("正在载入…", "Loading…");
        UpdateBackToSplitVisibility();
        try
        {
            if (commitTreeMode)
            {
                var tree = await repo.Tree(commit.Hash, req.Token);
                req.Token.ThrowIfCancellationRequested();
                foreach (var entry in tree.Take(500))
                {
                    var size = entry.Size.HasValue ? $" ({FormatBytes(entry.Size.Value)})" : "";
                    CommitFilesList.Items.Add(new ListViewItem
                    {
                        Content = new TextBlock { Text = entry.Path + size, FontSize = UI.Body(11.5), TextTrimming = TextTrimming.CharacterEllipsis },
                        Tag = entry
                    });
                }
                CommitDiffTitle.Text = $"{commit.ShortHash}  ·  " + T($"完整文件树 ({tree.Length})", $"File tree ({tree.Length})");
                CommitDiffHint.Text = T("点击文件查看历史源码或与工作区对比", "Select a file to inspect");
                CommitDiffLines.ItemsSource = null;
                UpdateBackToSplitVisibility();
            }
            else
            {
                var files = await repo.CommitFiles(commit.Hash, req.Token);
                req.Token.ThrowIfCancellationRequested();
                CommitTabChangedBtn.Content = T($"本次变更 ({files.Length})", $"Changed ({files.Length})");
                foreach (var file in files)
                    CommitFilesList.Items.Add(new ListViewItem { Content = CommitFileRow(file), Tag = file });
                if (files.Length > 0) CommitFilesList.SelectedIndex = 0;
                else
                {
                    var fullDiff = await repo.Preview(commit, req.Token);
                    req.Token.ThrowIfCancellationRequested();
                    CommitDiffTitle.Text = commit.ShortHash;
                    CommitDiffHint.Text = fullDiff.Length == 0 ? T("没有可预览的差异", "No diff available") : "";
                    CommitDiffLines.ItemsSource = fullDiff.Select(l => new LineItem(l)).ToArray();
                    UpdateBackToSplitVisibility();
                }
            }
        }
        catch (OperationCanceledException) when (req.IsCancellationRequested) { }
        catch (Exception ex) { if (!req.IsCancellationRequested) { CommitDiffHint.Text = ex.Message; UpdateBackToSplitVisibility(); } }
        finally { if (commitPreview == req) commitPreview = null; }
    }

    private async void CommitFileSelected(object sender, SelectionChangedEventArgs args)
    {
        var commit = (History.SelectedItem as LogItem)?.Value;
        if (repo == null || commit == null || CommitFilesList.SelectedItem is not ListViewItem item) return;
        commitPreview?.Cancel();
        using var req = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        commitPreview = req;
        CommitDiffLines.ItemsSource = null;
        currentCommitDiffLines = [];
        CommitSideBySideHost.Children.Clear();
        CommitSideBySideHost.Visibility = Visibility.Collapsed;
        CommitImageDiffHost.Child = null;
        CommitImageDiffHost.Visibility = Visibility.Collapsed;
        CommitDiffStyleToggle.Visibility = Visibility.Visible;
        CommitDiffScroll.ChangeView(0, 0, null, true);
        CommitDiffHint.Text = T("正在载入…", "Loading…");
        UpdateBackToSplitVisibility();
        try
        {
            if (item.Tag is CompareFile cf)
            {
                CommitDiffTitle.Text = cf.OldPath != null ? $"{cf.OldPath} → {cf.Path}" : cf.Path;
                if (ImageDiffSource.ForCommitFile(commit.Hash, cf.Path, cf.OldPath, cf.Status) is { } imgSrc)
                {
                    CommitDiffStyleToggle.Visibility = Visibility.Collapsed;
                    CommitDiffScroll.Visibility = Visibility.Collapsed;
                    CommitSideBySideHost.Visibility = Visibility.Collapsed;
                    CommitImageDiffHost.Visibility = Visibility.Visible;
                    CommitDiffHint.Text = "";
                    CommitImageDiffHost.Child = await BuildImageDiffPanelAsync(repo, imgSrc, req.Token);
                }
                else
                {
                    var diff = await repo.PreviewCommitFile(commit.Hash, cf.Path, cf.OldPath, req.Token);
                    req.Token.ThrowIfCancellationRequested();
                    currentCommitDiffLines = diff;
                    CommitDiffHint.Text = diff.Length == 0 ? T("没有可预览的差异", "No diff available") : "";
                    RenderCurrentCommitDiffSurface();
                }
                UpdateBackToSplitVisibility();
            }
            else if (item.Tag is TreeEntry te)
            {
                if (ImageDiff.IsSupportedImagePath(te.Path))
                {
                    CommitDiffTitle.Text = te.Path;
                    CommitDiffStyleToggle.Visibility = Visibility.Collapsed;
                    CommitDiffScroll.Visibility = Visibility.Collapsed;
                    CommitSideBySideHost.Visibility = Visibility.Collapsed;
                    CommitImageDiffHost.Visibility = Visibility.Visible;
                    CommitDiffHint.Text = "";
                    var treeImgSrc = new ImageDiffSource(null, te.Path, null, new ImageRevisionRef.Revision(commit.Hash));
                    CommitImageDiffHost.Child = await BuildImageDiffPanelAsync(repo, treeImgSrc, req.Token);
                }
                else
                {
                    var blob = await repo.ReadFileAt(commit.Hash, te.Path, token: req.Token);
                    req.Token.ThrowIfCancellationRequested();
                    CommitDiffTitle.Text = $"{te.Path}  ({FormatBytes(blob.ByteSize)})";
                    if (blob.IsBinary)
                    {
                        CommitDiffHint.Text = T("二进制文件，无法作为文本预览", "Binary file");
                    }
                    else
                    {
                        var lines = blob.Text.Split('\n').Take(2000)
                            .Select((t, i) => new DiffLine("context", t.TrimEnd('\r'), i + 1, i + 1)).ToArray();
                        currentCommitDiffLines = lines;
                        CommitDiffHint.Text = lines.Length == 0 ? T("空文件", "Empty file") : "";
                        RenderCurrentCommitDiffSurface();
                    }
                }
                UpdateBackToSplitVisibility();
            }
        }
        catch (OperationCanceledException) when (req.IsCancellationRequested) { }
        catch (Exception ex) { if (!req.IsCancellationRequested) { CommitDiffHint.Text = ex.Message; UpdateBackToSplitVisibility(); } }
        finally { if (commitPreview == req) commitPreview = null; }
    }

    private async void ShowSelection(bool refreshing = false)
    {
        UpdateActions();
        preview?.Cancel();
        preview = null;
        if (!refreshing) ClearChangePreview();
        var change = selectedChange;
        PreviewTitle.Text = change?.Label ?? T("差异预览", "Diff preview");
        PreviewHistoryBtn.IsEnabled = PreviewBlameBtn.IsEnabled = change != null && !change.Conflict;
        if (repo == null || change == null)
        {
            PreviewHint.Text = T("选择左侧文件以查看差异", "Select a file to view its diff");
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        preview = request;
        if (!refreshing) PreviewHint.Text = T("正在载入…", "Loading…");
        try
        {
            if (ImageDiffSource.ForChange(change) is { } imgSrc)
            {
                DiffStyleToggle.Visibility = Visibility.Collapsed;
                DiffScroll.Visibility = Visibility.Collapsed;
                SideBySideDiffHost.Visibility = Visibility.Collapsed;
                ImageDiffHost.Visibility = Visibility.Visible;
                PreviewHint.Text = "";
                var panel = await BuildImageDiffPanelAsync(repo, imgSrc, request.Token);
                request.Token.ThrowIfCancellationRequested();
                ImageDiffHost.Child = panel;
            }
            else
            {
                var lines = await repo.Preview(change, request.Token);
                request.Token.ThrowIfCancellationRequested();
                PreviewHint.Text = lines.Length == 0 ? T("没有可预览的差异", "No diff available") : "";
                if (refreshing && currentChangeDiffLines.SequenceEqual(lines)
                    && (currentUnifiedChange == change || changesViewMode != "staging"))
                {
                    currentUnifiedChange = change;
                    return;
                }
                selectedDiffLineKeys.Clear();
                currentChangeDiffLines = lines;
                RenderCurrentChangeDiffSurface();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested || preview != request) return;
            ClearChangePreview();
            PreviewHint.Text = ex.Message;
        }
        finally { if (preview == request) preview = null; }
    }

    private async void ReflogQuickClicked(object sender, RoutedEventArgs args)
    {
        if (repo != null) await Execute(OpenReflogDialog);
    }

    private void UpdateOperationBanner(Snapshot status, bool pausedForEdit)
    {
        int conflicts = status.Changes.Count(c => c.Conflict);
        if (operation == null && conflicts == 0)
        {
            OperationBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var dark = IsDark;
        bool hasConflicts = conflicts > 0;
        var tint = hasConflicts
            ? Color.FromArgb(255, 0xEF, 0x44, 0x44)
            : pausedForEdit
                ? Color.FromArgb(255, 0xF5, 0x9E, 0x0B)
                : Color.FromArgb(255, 0x10, 0xB9, 0x81);

        OperationBanner.Background = GitXPalette.GetBrush(Color.FromArgb(dark ? (byte)42 : (byte)26, tint.R, tint.G, tint.B));
        OperationBanner.BorderBrush = GitXPalette.GetBrush(Color.FromArgb(90, tint.R, tint.G, tint.B));
        OperationBannerIcon.Foreground = GitXPalette.GetBrush(tint);
        OperationBannerTitle.Text = operation switch
        {
            "rebase" => T("变基进行中 (Rebase)", "Rebase in Progress"),
            "merge" => T("合并进行中 (Merge)", "Merge in Progress"),
            "cherry-pick" => T("拣选进行中 (Cherry-pick)", "Cherry-pick in Progress"),
            "revert" => T("回退进行中 (Revert)", "Revert in Progress"),
            _ => T("检测到未解决冲突", "Unresolved Conflicts")
        };
        OperationBannerBadge.Background = GitXPalette.GetBrush(tint);
        OperationBannerBadgeText.Foreground = GitXPalette.WhiteBrush;
        OperationBannerBadgeText.Text = hasConflicts
            ? T($"剩余 {conflicts} 个冲突", $"{conflicts} remaining")
            : pausedForEdit
                ? T("编辑暂停中", "Paused for Edit")
                : T("全部已解决", "All resolved");
        OperationBannerDesc.Text = hasConflicts
            ? T("请逐块解决冲突并保存，完成后点击右侧继续按钮。", "Resolve each conflict and save, then click Continue.")
            : pausedForEdit
                ? T("已停在此提交供你编辑文件或修改提交信息，完成后点击「继续变基」。", "Paused at this commit for editing. Click Continue Rebase when done.")
                : T("所有冲突已解决并暂存，可点击右侧按钮完成操作。", "All conflicts staged. Click Continue to finish.");

        OpResolveBtn.Visibility = hasConflicts && workspaceTab != "changes" ? Visibility.Visible : Visibility.Collapsed;
        OpAbortBtn.Visibility = operation != null ? Visibility.Visible : Visibility.Collapsed;
        OpSkipBtn.Visibility = operation == "rebase" ? Visibility.Visible : Visibility.Collapsed;
        OpContinueBtn.Visibility = operation != null ? Visibility.Visible : Visibility.Collapsed;
        OpContinueBtn.IsEnabled = !hasConflicts;
        OpAbortBtn.Content = operation switch
        {
            "rebase" => T("中止变基", "Abort Rebase"),
            "merge" => T("中止合并", "Abort Merge"),
            "cherry-pick" => T("中止拣选", "Abort Cherry-pick"),
            "revert" => T("中止回退", "Abort Revert"),
            _ => T("中止", "Abort")
        };
        OpContinueBtn.Content = operation switch
        {
            "rebase" => T("继续变基", "Continue Rebase"),
            "merge" => T("完成合并", "Complete Merge"),
            "cherry-pick" => T("继续拣选", "Continue Cherry-pick"),
            "revert" => T("继续回退", "Continue Revert"),
            _ => T("继续", "Continue")
        };
        OperationBanner.Visibility = Visibility.Visible;
    }

    private void OpResolveClicked(object sender, RoutedEventArgs args)
    {
        if (snapshot == null) return;
        SetWorkspaceTab("changes");
        var firstConflict = snapshot.Changes.FirstOrDefault(c => c.Conflict);
        if (firstConflict != null) { selectedChange = firstConflict; Populate(); }
    }

    private async void OpAbortClicked(object sender, RoutedEventArgs args) => await Execute(() => Finish(true));
    private async void OpContinueClicked(object sender, RoutedEventArgs args) => await Execute(() => Finish(false));

    private async void OpSkipClicked(object sender, RoutedEventArgs args)
    {
        if (repo == null || operation is not string op) return;
        if (!await Ask(T("确认跳过当前变基提交？", "Skip current rebase commit?"),
            Note(T("跳过将丢弃该提交引入的修改并继续处理后续提交。", "Skipping discards this commit's changes and continues.")),
            T("跳过此提交", "Skip Commit"))) return;
        await Execute(() => RunGit(() => repo.SkipOperationAsync(op, lifetime.Token)));
    }

    private void MessageChanged(object sender, TextChangedEventArgs args)
    {
        if (snapshot != null) UpdateActions();
    }

    private void ClearMessageClicked(object sender, RoutedEventArgs args)
    {
        if (repo == null) return;
        Message.Text = "";
        ActiveProject.Draft = "";
        Save();
        UpdateActions();
    }

    private async void AmendCheckChanged(object sender, RoutedEventArgs args)
    {
        if (AmendCheck.IsChecked == true && repo != null && string.IsNullOrWhiteSpace(Message.Text))
        {
            try
            {
                var lastMsg = await repo.LastCommitMessage(lifetime.Token);
                if (AmendCheck.IsChecked == true && string.IsNullOrWhiteSpace(Message.Text) && lastMsg.Length > 0)
                    Message.Text = lastMsg;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
        UpdateActions();
    }

    private void UpdateActions()
    {
        if (snapshot == null) return;
        var change = selectedChange;
        ClearMessageBtn.IsEnabled = !busy && !string.IsNullOrEmpty(Message.Text);
        StageButton.Content = change?.Staged == true ? T("取消暂存", "Unstage") : T("暂存", "Stage");
        StageButton.IsEnabled = change != null && CanStartStage(change);
        AmendCheck.IsEnabled = !busy && !snapshot.Unborn;
        CommitPushCheck.IsEnabled = !busy;
        bool amend = AmendCheck.IsChecked == true && !snapshot.Unborn;
        int count = snapshot.Changes.Count(c => c.Staged);
        bool blocked = snapshot.Changes.Any(c => c.Staged && ActiveProject.IsProtected(c));
        CommitButton.Content = blocked
            ? T("请取消暂存受保护文件", "Unstage protected")
            : amend
                ? T($"修订提交 ({count})", $"Amend ({count})")
                : T($"提交 ({count})", $"Commit ({count})");
        CommitButton.IsEnabled = !blocked && !busy && stageTask == null && (count > 0 || amend) && !string.IsNullOrWhiteSpace(Message.Text)
            && !snapshot.Changes.Any(c => c.Conflict);
        UpdateFilteredCommitNotice();
    }

    private void StageClicked(object sender, RoutedEventArgs args)
    {
        if (selectedChange is { } change && CanStartStage(change))
            QueueStage(change, !change.Staged);
    }

    private async void CommitClicked(object sender, RoutedEventArgs args)
    {
        if (repo == null || snapshot == null) return;
        await Execute(async () =>
        {
            bool amend = AmendCheck.IsChecked == true && !snapshot.Unborn;
            bool pushAfter = CommitPushCheck.IsChecked == true;
            var stagedFiles = snapshot.Changes.Where(c => c.Staged && !c.Conflict).ToArray();
            var filterSnapshot = Filter.Text;
            var filteredReview = CurrentStagedFilteredCommitReview(amend, pushAfter);
            var risks = State.ConfirmPreCommitRisks
                ? await repo.InspectPreCommitRisksAsync(stagedFiles, "staging", snapshot, token: lifetime.Token)
                : PreCommitRiskReport.Empty;
            var commitSnapshot = snapshot;

            bool needConfirmSheet = (State.ConfirmFilteredCommit && filteredReview != null)
                || (State.ConfirmPreCommitRisks && !risks.IsEmpty);
            if (needConfirmSheet)
            {
                var combinedReview = new FilteredCommitReview(
                    stagedFiles,
                    filteredReview?.HiddenPaths ?? [],
                    changesViewMode,
                    snapshot.Branch,
                    snapshot.Head,
                    amend,
                    pushAfter,
                    snapshot.IsDetachedHead,
                    risks);
                var decision = await ConfirmFilteredCommitDialogAsync(combinedReview);
                if (decision == FilteredCommitDecision.ShowAll)
                {
                    ShowAllCommitFiles();
                    return;
                }
                if (decision == FilteredCommitDecision.CreateBranchFirst)
                {
                    await NewBranchDialog();
                    return;
                }
                if (decision != FilteredCommitDecision.Commit) return;

                var liveStatus = await repo.Status(lifetime.Token);
                var liveStaged = liveStatus.Changes.Where(c => c.Staged && !c.Conflict).ToArray();
                var liveHidden = EvaluateStagedFilteredCommitReview(liveStatus, filterSnapshot, amend, pushAfter)?.HiddenPaths ?? [];
                var liveReview = new FilteredCommitReview(
                    liveStaged,
                    liveHidden,
                    changesViewMode,
                    liveStatus.Branch,
                    liveStatus.Head,
                    amend,
                    pushAfter,
                    liveStatus.IsDetachedHead);
                if (!combinedReview.ScopeMatches(liveReview))
                {
                    await Load(repo);
                    Notice.Text = T("待提交的文件范围已变化，请重新检查后再提交。",
                        "Commit scope changed. Review the files again before committing.");
                    return;
                }
                commitSnapshot = liveStatus;
            }
            else
            {
                var stagedLabels = snapshot.Changes.Where(c => c.Staged).Select(c => c.Label).ToArray();
                var notes = new List<string> { Message.Text };
                if (amend && pushAfter)
                    notes.Add(T("ℹ 将修订最近一次提交，并使用 --force-with-lease 安全推送到远端。",
                        "ℹ Will amend the latest commit and push with --force-with-lease."));
                else if (amend)
                    notes.Add(T("ℹ 将修订当前分支最近一次提交（Amend）。", "ℹ Will amend the latest commit on the current branch."));
                else if (pushAfter)
                    notes.Add(T("ℹ 提交成功后将自动推送到远端分支。", "ℹ Will automatically push to remote after committing."));
                if (stagedLabels.Length > 0)
                    notes.Add(string.Join("\n", stagedLabels));

                var title = amend
                    ? (pushAfter ? T("修订提交并推送？", "Amend & Push?") : T("修订最近一次提交？", "Amend last commit?"))
                    : (pushAfter ? T("提交并推送？", "Commit & Push?") : T("提交全部暂存文件？", "Commit all staged files?"));
                var dialog = new ContentDialog
                {
                    XamlRoot = Shell.XamlRoot,
                    RequestedTheme = Shell.RequestedTheme,
                    Title = title,
                    Content = new ScrollViewer
                    {
                        MaxHeight = 260,
                        Content = new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = string.Join("\n\n", notes)
                        }
                    },
                    PrimaryButtonText = amend ? T("修订提交", "Amend") : T("提交", "Commit"),
                    CloseButtonText = T("取消", "Cancel")
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            }
            if (commitSnapshot.Changes.Any(c => c.Staged && ActiveProject.IsProtected(c))) return;
            await repo.CommitStaged(Message.Text, commitSnapshot, amend);
            Message.Text = "";
            AmendCheck.IsChecked = false;
            string? pushNotice = null;
            RejectedPushInfo? rejectedPush = null;
            if (pushAfter)
            {
                var remotes = await repo.Names("remote", lifetime.Token);
                if (remotes.Length == 0)
                    pushNotice = T("已提交，但当前仓库未配置远程仓库，已跳过推送。", "Committed, but no remote is configured.");
                else
                {
                    var plan = await repo.PreparePush(lifetime.Token);
                    if (plan.NeedsChoice)
                        await ChoosePushDestination(plan);
                    else
                    {
                        var remote = remotes.Contains(plan.PushRemote) ? plan.PushRemote
                            : (remotes.Contains("origin") ? "origin" : remotes[0]);
                        try
                        {
                            await repo.Push(plan, PushDestination.Normal, tags: false, lease: amend, remote);
                        }
                        catch (RejectedPushException ex)
                        {
                            rejectedPush = ex.Info;
                        }
                    }
                }
            }
            await Load(repo);
            if (rejectedPush != null) await HandleRejectedPushDialog(repo, rejectedPush);
            else if (pushNotice != null) Notice.Text = pushNotice;
        });
    }
}
