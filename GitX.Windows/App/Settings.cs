using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private Task OpenSettings()
    {
        if (FindToolWindow("settings") is { } existing)
        {
            existing.Activate();
            return Task.CompletedTask;
        }
        settingsDialogOpen = true;
        string activeTab = "general"; // "general" | "layout" | "ai"
        var layoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        bool layoutDirty = false;

        void FlushLayoutApply()
        {
            layoutTimer.Stop();
            layoutDirty = false;
            Save();
            foreach (var w in OpenWindows.ToArray()) w.ApplyInterfaceLayout();
        }

        void ScheduleLayoutApply()
        {
            layoutDirty = true;
            layoutTimer.Stop();
            layoutTimer.Start();
        }

        layoutTimer.Tick += (_, _) => FlushLayoutApply();
        string gitPath = "";
        string gitVersion = "";
        bool gitLoaded = false;
        bool isCheckingUpdate = false;
        bool isTestingAi = false;
        string? aiTestMessage = null;
        bool aiTestOk = false;
        bool isLoadingModels = false;
        string[] availableModels = [];
        string modelFilter = "";
        string? modelLoadError = null;
        string profileNameDraft = "";
        string? pendingDeleteProfileName = null;
        bool dialogClosed = false;

        // Editable AI draft state preserved across tab/theme/language re-renders.
        string[] presetEndpoints = ["http://localhost:11434/v1", "https://api.openai.com/v1", "https://api.deepseek.com/v1", ""];
        string[] presetModels = ["qwen2.5-coder:7b", "gpt-4o-mini", "deepseek-chat", ""];
        string aiEndpoint = State.Assistant.Endpoint;
        string aiModel = State.Assistant.Model;
        string aiKey = State.Assistant.ApiKey;
        string aiPrompt = State.Assistant.Prompt;
        int aiPresetIndex = Array.IndexOf(presetEndpoints, aiEndpoint);
        if (aiPresetIndex < 0) aiPresetIndex = 3;

        void PersistAiDraft()
        {
            State.Assistant = new Assistant
            {
                Endpoint = aiEndpoint.Trim(),
                Model = aiModel.Trim(),
                ApiKey = aiKey,
                Prompt = aiPrompt
            };
            Save();
        }

        void SyncPromptLanguage()
        {
            State.Assistant.Prompt = aiPrompt;
            State.SyncDefaultPrompt();
            aiPrompt = State.Assistant.Prompt;
            Save();
        }

        static string HostOf(string url) =>
            Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ? uri.Host : url.Trim();

        GitXToolWindow? toolWin = null;
        var shell = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RowSpacing = 12
        };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var tabBarHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var tabBarContainer = new Border
        {
            MaxWidth = 780,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = tabBarHost
        };
        var bodyHost = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 780,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 2, 12, 16)
        };
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = bodyHost
        };
        shell.Children.Add(tabBarContainer);
        Grid.SetRow(scroller, 1);
        shell.Children.Add(scroller);

        Border MakeCard(string title, string glyph, Color tint, IEnumerable<UIElement> rows)
        {
            var dark = IsDark;
            var stack = new StackPanel { Spacing = 10 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            head.Children.Add(new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(dark ? (byte)56 : (byte)32, tint.R, tint.G, tint.B)),
                Child = new FontIcon
                {
                    Glyph = glyph, FontSize = 11.5, Foreground = new SolidColorBrush(tint),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            });
            head.Children.Add(new TextBlock
            {
                Text = title, FontSize = 13.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = GitXPalette.TextPrimary(dark), VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(head);

            bool first = true;
            foreach (var row in rows)
            {
                if (!first)
                {
                    stack.Children.Add(new Border
                    {
                        Height = 1,
                        Background = GitXPalette.BorderBrush(dark)
                    });
                }
                stack.Children.Add(row);
                first = false;
            }

            return new Border
            {
                Background = GitXPalette.CardBrush(dark),
                BorderBrush = GitXPalette.BorderBrush(dark),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 11, 14, 11),
                Child = stack
            };
        }

        Grid SettingRow(string label, string? subtitle, UIElement control)
        {
            var dark = IsDark;
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = label, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = GitXPalette.TextPrimary(dark)
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                info.Children.Add(new TextBlock
                {
                    Text = subtitle, FontSize = 11,
                    Foreground = GitXPalette.TextSecondary(dark), TextWrapping = TextWrapping.Wrap
                });
            }
            grid.Children.Add(info);
            if (control is FrameworkElement fe)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(fe, 1);
            }
            grid.Children.Add(control);
            return grid;
        }

        Border SegmentedControl(IEnumerable<(string Key, string Label)> options, string current, Action<string> onPick)
        {
            var dark = IsDark;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            foreach (var (key, label) in options)
            {
                bool active = key == current;
                var target = key;
                var btn = new Button
                {
                    Content = label,
                    FontSize = 11.5,
                    Padding = new Thickness(11, 4, 11, 4),
                    CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(0),
                    FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    Background = active ? GitXPalette.AccentBrush(dark) : new SolidColorBrush(Colors.Transparent),
                    Foreground = active ? new SolidColorBrush(Colors.White) : GitXPalette.TextSecondary(dark)
                };
                btn.Click += (_, _) => onPick(target);
                panel.Children.Add(btn);
            }
            return new Border
            {
                Background = GitXPalette.PillBrush(dark),
                BorderBrush = GitXPalette.BorderBrush(dark),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(3),
                Child = panel
            };
        }

        void Render()
        {
            if (dialogClosed) return;
            var dark = IsDark;
            toolWin?.SetTitle(T("设置", "Settings"));
            toolWin?.ApplyTheme(Shell.RequestedTheme, dark);

            tabBarHost.Child = SegmentedControl(
                [("general", T("通用", "General")), ("layout", T("字体与间距", "Text & Spacing")), ("ai", T("AI 助手", "AI Assistant"))],
                activeTab,
                key => { activeTab = key; Render(); });

            bodyHost.Children.Clear();
            if (activeTab == "general")
            {
                // Card 1: Appearance & Experience
                var langSeg = SegmentedControl(
                    [("", T("系统", "System")), ("zh", "简体中文"), ("en", "English")],
                    State.Language,
                    val =>
                    {
                        State.Language = val;
                        SyncPromptLanguage();
                        ApplyAppearance();
                        Render();
                    });

                var themeSeg = SegmentedControl(
                    [("Default", T("系统", "System")), ("Light", T("浅色", "Light")), ("Dark", T("深色", "Dark"))],
                    State.Theme,
                    val =>
                    {
                        ApplyQuickTheme(val);
                        Render();
                    });

                var autoRefreshToggle = new ToggleSwitch
                {
                    IsOn = State.AutoRefresh,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                autoRefreshToggle.Toggled += (_, _) =>
                {
                    State.AutoRefresh = autoRefreshToggle.IsOn;
                    Save();
                    if (!State.AutoRefresh) StopWatching();
                    else if (repo != null) _ = Watch(repo);
                };

                var confirmFilteredToggle = new ToggleSwitch
                {
                    IsOn = State.ConfirmFilteredCommit,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                confirmFilteredToggle.Toggled += (_, _) =>
                {
                    State.ConfirmFilteredCommit = confirmFilteredToggle.IsOn;
                    Save();
                };

                var confirmRisksToggle = new ToggleSwitch
                {
                    IsOn = State.ConfirmPreCommitRisks,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                confirmRisksToggle.Toggled += (_, _) =>
                {
                    State.ConfirmPreCommitRisks = confirmRisksToggle.IsOn;
                    Save();
                };

                var repoAccentSection = new StackPanel { Spacing = 8 };
                var repoAccentModeSeg = SegmentedControl(
                    [
                        (RepoAccent.PerRepositoryMode, T("各仓库随机色", "Per Repository")),
                        (RepoAccent.FixedMode, T("统一固定色", "Fixed Color"))
                    ],
                    State.RepoAccentMode,
                    val =>
                    {
                        State.SetRepoAccentMode(val);
                        Save();
                        ApplyRepoAccentSettings();
                        Render();
                    });
                repoAccentSection.Children.Add(SettingRow(
                    T("仓库主题色", "Repository Accent"),
                    T("各仓库随机分配主题色，或所有仓库统一使用固定色", "Assign each repository its own color, or use one fixed color across all repositories"),
                    repoAccentModeSeg));

                if (State.RepoAccentMode == RepoAccent.FixedMode)
                {
                    int currentFixedIndex = RepoAccent.NormalizeIndex(State.FixedRepoAccentIndex);
                    Color currentFixedColor = GitXPalette.AccentColor(currentFixedIndex);
                    bool zh = Assistant.IsChineseLanguage(State.Language);

                    var fixedRow = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 2, 0, 0) };
                    fixedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    fixedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var labelStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                    labelStack.Children.Add(new TextBlock
                    {
                        Text = T("固定主题色", "Fixed Accent"),
                        FontSize = 11.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                        Foreground = GitXPalette.TextSecondary(dark),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    labelStack.Children.Add(GitXPalette.CreatePillBadge(
                        RepoAccent.Name(currentFixedIndex, zh),
                        currentFixedColor,
                        Color.FromArgb(dark ? (byte)46 : (byte)28, currentFixedColor.R, currentFixedColor.G, currentFixedColor.B),
                        10.5));
                    fixedRow.Children.Add(labelStack);

                    var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                    for (int idx = 0; idx < RepoAccent.PaletteCount; idx++)
                    {
                        int targetIdx = idx;
                        bool selected = currentFixedIndex == idx;
                        string colorName = RepoAccent.Name(idx, zh);
                        var swatchBtn = new Button
                        {
                            Width = 24,
                            Height = 24,
                            MinWidth = 0,
                            MinHeight = 0,
                            Padding = new Thickness(0),
                            CornerRadius = new CornerRadius(12),
                            Background = GitXPalette.AccentGradientBrush(idx),
                            BorderThickness = new Thickness(selected ? 2 : 0),
                            BorderBrush = selected ? GitXPalette.WhiteBrush : GitXPalette.TransparentBrush,
                            Content = selected
                                ? new FontIcon
                                {
                                    Glyph = "\uE73E",
                                    FontSize = 10,
                                    Foreground = GitXPalette.WhiteBrush,
                                    HorizontalAlignment = HorizontalAlignment.Center,
                                    VerticalAlignment = VerticalAlignment.Center
                                }
                                : null
                        };
                        ToolTipService.SetToolTip(swatchBtn, colorName);
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatchBtn, colorName);
                        swatchBtn.Click += (_, _) =>
                        {
                            State.SetFixedRepoAccentIndex(targetIdx);
                            Save();
                            ApplyRepoAccentSettings();
                            Render();
                        };
                        swatches.Children.Add(swatchBtn);
                    }
                    Grid.SetColumn(swatches, 1);
                    fixedRow.Children.Add(swatches);
                    repoAccentSection.Children.Add(fixedRow);
                }

                var showOverviewToggle = new ToggleSwitch
                {
                    IsOn = State.ShowGlobalOverview,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                showOverviewToggle.Toggled += (_, _) =>
                {
                    if (State.ShowGlobalOverview == showOverviewToggle.IsOn) return;
                    State.ShowGlobalOverview = showOverviewToggle.IsOn;
                    Save();
                    foreach (var w in OpenWindows.ToArray()) w.ApplyGlobalNavVisibility();
                    if (State.ShowGlobalOverview && dashboardStats == null)
                        _ = RefreshDashboardDataAsync();
                };

                var showStatsToggle = new ToggleSwitch
                {
                    IsOn = State.ShowGlobalStats,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                showStatsToggle.Toggled += (_, _) =>
                {
                    if (State.ShowGlobalStats == showStatsToggle.IsOn) return;
                    State.ShowGlobalStats = showStatsToggle.IsOn;
                    Save();
                    foreach (var w in OpenWindows.ToArray()) w.ApplyGlobalNavVisibility();
                };

                var showRepoTabBarToggle = new ToggleSwitch
                {
                    IsOn = State.ShowRepoTabBar,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                showRepoTabBarToggle.Toggled += (_, _) =>
                {
                    if (State.ShowRepoTabBar == showRepoTabBarToggle.IsOn) return;
                    State.ShowRepoTabBar = showRepoTabBarToggle.IsOn;
                    Save();
                    foreach (var w in OpenWindows.ToArray()) w.ApplyRepoTabBarVisibility();
                };

                bodyHost.Children.Add(MakeCard(
                    T("外观与体验", "Appearance & Experience"), "\uE790",
                    Color.FromArgb(255, 0x4A, 0x8E, 0xF7),
                    [
                        SettingRow(T("界面语言", "Language"), T("实时切换全应用显示语言", "Switch app display language immediately"), langSeg),
                        SettingRow(T("主题模式", "Theme Mode"), T("支持浅色、深色或跟随系统", "Light, dark, or match system appearance"), themeSeg),
                        repoAccentSection,
                        SettingRow(T("显示「全局总览」", "Show Overview"), T("在侧边栏顶部显示全局总览入口", "Show the Overview entry at the top of the sidebar"), showOverviewToggle),
                        SettingRow(T("显示「数据统计」", "Show Analytics"), T("在侧边栏顶部显示跨仓库数据统计入口", "Show the cross-repo Analytics entry at the top of the sidebar"), showStatsToggle),
                        SettingRow(T("显示顶部仓库标签栏", "Show Repository Tab Bar"), T("在窗口顶部显示已打开的仓库标签与快速切换入口", "Show open repository tabs and quick switch pill at the top of the window"), showRepoTabBarToggle),
                        SettingRow(T("自动监听本地文件改动", "Auto-watch Local Changes"), T("通过文件系统监听自动刷新工作区状态", "Automatically refresh workspace status on file changes"), autoRefreshToggle),
                        SettingRow(
                            T("筛选后提交前二次确认", "Confirm commits with filtered files"),
                            T("文件筛选隐藏了部分待提交文件时弹出确认；关闭后仍保留提示条", "Ask before committing when a filter hides files in the commit; the warning banner remains visible"),
                            confirmFilteredToggle),
                        SettingRow(
                            T("提交前检查潜在风险", "Check risks before committing"),
                            T("检查超大文件（≥10 MB）、CRLF 换行、跨平台不兼容文件名与分离 HEAD 状态", "Warns about large files (≥10 MB), CRLF line endings, incompatible filenames, and detached HEAD"),
                            confirmRisksToggle)
                    ]));

                // Card 1b: Commit Graph & Branches (Merged Branch Detection)
                var mergeOpts = State.MergeDisplay;
                ToggleSwitch MakeMergeToggle(bool isOn, bool isEnabled, Func<MergeDisplayOptions, bool, MergeDisplayOptions> update, bool reloadInsights = false)
                {
                    var toggle = new ToggleSwitch
                    {
                        IsOn = isOn,
                        IsEnabled = isEnabled,
                        OnContent = "", OffContent = "", MinWidth = 0
                    };
                    toggle.Toggled += (_, _) =>
                    {
                        State.MergeDisplay = update(State.MergeDisplay, toggle.IsOn);
                        Save();
                        OnMergeDisplayOptionsChanged(reloadInsights);
                        Render();
                    };
                    return toggle;
                }

                bodyHost.Children.Add(MakeCard(
                    T("提交图与分支", "Commit Graph & Branches"), "\uE8B7",
                    Color.FromArgb(255, 0x08, 0x7F, 0x86),
                    [
                        SettingRow(T("智能识别已合并分支", "Detect merged branches"), null,
                            MakeMergeToggle(mergeOpts.Enabled, true, (o, v) => o with { Enabled = v }, reloadInsights: true)),
                        SettingRow(
                            T("查询 GitHub 公开 PR", "Check public GitHub PRs"),
                            T("仅对 github.com 的 origin 查询最近关闭的 100 个 PR。使用仓库名称匿名请求，合并记录缓存在本机。",
                              "For github.com origins, GitX requests the last 100 updated closed PRs by repository name without credentials. Merge records are cached locally."),
                            MakeMergeToggle(mergeOpts.Github, mergeOpts.Enabled, (o, v) => o with { Github = v }, reloadInsights: true)),
                        SettingRow(T("显示虚拟合并虚线", "Show dashed virtual merge links"), null,
                            MakeMergeToggle(mergeOpts.Lines, mergeOpts.Enabled && mergeOpts.Github, (o, v) => o with { Lines = v })),
                        SettingRow(T("显示 PR 编号", "Show PR numbers"), null,
                            MakeMergeToggle(mergeOpts.Numbers, mergeOpts.Enabled && mergeOpts.Github, (o, v) => o with { Numbers = v })),
                        SettingRow(T("显示合并方式", "Show merge method"), null,
                            MakeMergeToggle(mergeOpts.Methods, mergeOpts.Enabled, (o, v) => o with { Methods = v })),
                        SettingRow(T("隐藏已合并的空闲本地分支", "Hide merged local branches not in use"), null,
                            MakeMergeToggle(mergeOpts.HideMerged, mergeOpts.Enabled, (o, v) => o with { HideMerged = v }))
                    ]));

                // Card 2: Git Environment
                UIElement pathValue = !gitLoaded
                    ? new TextBlock { Text = T("检测中…", "Detecting…"), FontSize = 11.5, Foreground = GitXPalette.TextSecondary(dark) }
                    : gitPath.Length == 0
                        ? GitXPalette.CreatePillBadge(T("未检测到", "Not detected"),
                            Color.FromArgb(255, 0xD9, 0x6B, 0x27), Color.FromArgb(32, 0xF5, 0x9E, 0x0B), 11)
                        : new Border
                        {
                            Background = GitXPalette.PillBrush(dark), CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(9, 4, 9, 4),
                            Child = new TextBlock
                            {
                                Text = gitPath, FontFamily = new FontFamily("Consolas"), FontSize = 11,
                                Foreground = GitXPalette.TextPrimary(dark), IsTextSelectionEnabled = true,
                                MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis
                            }
                        };
                UIElement versionValue = new Border
                {
                    Background = GitXPalette.PillBrush(dark), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(9, 4, 9, 4),
                    Child = new TextBlock
                    {
                        Text = !gitLoaded ? T("检测中…", "Detecting…") : (gitVersion.Length > 0 ? gitVersion : T("未知", "Unknown")),
                        FontFamily = new FontFamily("Consolas"), FontSize = 11,
                        Foreground = GitXPalette.TextPrimary(dark), IsTextSelectionEnabled = true
                    }
                };
                bodyHost.Children.Add(MakeCard(
                    T("Git 环境", "Git Environment"), "\uE756",
                    Color.FromArgb(255, 0x39, 0xB8, 0x7A),
                    [
                        SettingRow(T("Git 路径", "Git Path"), null, pathValue),
                        SettingRow(T("Git 版本", "Git Version"), null, versionValue)
                    ]));

                // Card 3: Software Updates
                var verStack = new StackPanel { Spacing = 4 };
                var verTitleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                verTitleLine.Children.Add(new TextBlock
                {
                    Text = T("当前版本", "Current Version"), FontSize = 12.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = GitXPalette.TextPrimary(dark),
                    VerticalAlignment = VerticalAlignment.Center
                });
                verTitleLine.Children.Add(GitXPalette.CreatePillBadge($"v{Installed.ToString(3)}",
                    GitXPalette.TextPrimary(dark).Color, GitXPalette.PillBrush(dark).Color, 11));
                verStack.Children.Add(verTitleLine);

                UIElement statusBadge;
                if (isCheckingUpdate)
                {
                    statusBadge = new TextBlock
                    {
                        Text = T("正在检查最新版本…", "Checking latest release…"),
                        FontSize = 11, Foreground = GitXPalette.TextSecondary(dark)
                    };
                }
                else if (lastUpdateError != null)
                {
                    statusBadge = GitXPalette.CreatePillBadge(lastUpdateError,
                        Color.FromArgb(255, 0xDC, 0x26, 0x26), Color.FromArgb(28, 0xEF, 0x44, 0x44), 10.5);
                }
                else if (lastUpdateResult?.Status == ReleaseCheckStatus.Available && lastUpdateResult.Release is { } avail)
                {
                    statusBadge = GitXPalette.CreatePillBadge(
                        T($"发现新版本 v{avail.Version}", $"Update available: v{avail.Version}"),
                        Color.FromArgb(255, 0xD9, 0x4E, 0x3B), Color.FromArgb(30, 0xF0, 0x6A, 0x4E), 10.5);
                }
                else if (lastUpdateResult?.Status == ReleaseCheckStatus.NoWindowsAsset)
                {
                    statusBadge = GitXPalette.CreatePillBadge(
                        T($"v{lastUpdateResult.LatestVersion} Windows 包未就绪", $"v{lastUpdateResult.LatestVersion} Windows installer pending"),
                        Color.FromArgb(255, 0xD9, 0x6B, 0x27), Color.FromArgb(30, 0xF5, 0x9E, 0x0B), 10.5);
                }
                else if (lastUpdateResult?.Status == ReleaseCheckStatus.UpToDate)
                {
                    statusBadge = GitXPalette.CreatePillBadge(
                        T("✓ 已是最新版本", "✓ Up to date"),
                        Color.FromArgb(255, 0x05, 0x96, 0x69), Color.FromArgb(28, 0x10, 0xB9, 0x81), 10.5);
                }
                else
                {
                    statusBadge = new TextBlock
                    {
                        Text = T("来源：github.com/zcnovice/GitX/releases", "Source: github.com/zcnovice/GitX/releases"),
                        FontSize = 11, Foreground = GitXPalette.TextSecondary(dark)
                    };
                }
                verStack.Children.Add(statusBadge);

                var updateHeader = new Grid { ColumnSpacing = 12 };
                updateHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                updateHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                updateHeader.Children.Add(verStack);

                UIElement updateActions;
                if (lastUpdateResult?.Status == ReleaseCheckStatus.Available && lastUpdateResult.Release is { } readyRelease)
                {
                    var recheckBtn = new Button
                    {
                        Content = isCheckingUpdate ? T("检查中…", "Checking…") : T("重查", "Recheck"),
                        IsEnabled = !isCheckingUpdate,
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 6, 10, 6), FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    recheckBtn.Click += async (_, _) =>
                    {
                        isCheckingUpdate = true;
                        Release.ClearCache();
                        Render();
                        try { await PerformUpdateCheckAsync(); }
                        catch (Exception ex) { lastUpdateError = ex.Message; }
                        finally
                        {
                            isCheckingUpdate = false;
                            Render();
                        }
                    };
                    var viewBtn = new Button
                    {
                        Content = T($"查看更新 v{readyRelease.Version}", $"View v{readyRelease.Version}"),
                        Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 6, 12, 6), FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    viewBtn.Click += async (_, _) =>
                    {
                        var targetRelease = readyRelease;
                        toolWin?.Close();
                        Activate();
                        await CheckUpdate(false, targetRelease);
                    };
                    var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                    actionRow.Children.Add(recheckBtn);
                    actionRow.Children.Add(viewBtn);
                    updateActions = actionRow;
                }
                else
                {
                    var checkBtn = new Button
                    {
                        Content = isCheckingUpdate ? T("检查中…", "Checking…") : T("检查更新", "Check for Updates"),
                        IsEnabled = !isCheckingUpdate,
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 6, 12, 6), FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    checkBtn.Click += async (_, _) =>
                    {
                        isCheckingUpdate = true;
                        Render();
                        try { await PerformUpdateCheckAsync(); }
                        catch (Exception ex) { lastUpdateError = ex.Message; }
                        finally
                        {
                            isCheckingUpdate = false;
                            Render();
                        }
                    };
                    updateActions = checkBtn;
                }
                Grid.SetColumn((FrameworkElement)updateActions, 1);
                updateHeader.Children.Add(updateActions);

                var autoCheckToggle = new ToggleSwitch
                {
                    IsOn = State.CheckUpdates,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                autoCheckToggle.Toggled += (_, _) =>
                {
                    State.CheckUpdates = autoCheckToggle.IsOn;
                    Save();
                };

                var updateRows = new List<UIElement>
                {
                    updateHeader,
                    SettingRow(
                        T("启动时自动检查更新", "Check for Updates on Launch"),
                        T("通过 GitHub Releases API 静默检查新版本", "Silently check GitHub Releases for new versions"),
                        autoCheckToggle)
                };

                if (!string.IsNullOrWhiteSpace(State.SkippedVersion))
                {
                    var clearSkipBtn = new Button
                    {
                        Content = T("清除跳过", "Reset"),
                        FontSize = 11.5, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(8)
                    };
                    clearSkipBtn.Click += (_, _) =>
                    {
                        State.SkippedVersion = "";
                        Save();
                        Render();
                    };
                    updateRows.Add(SettingRow(
                        T($"已跳过版本 v{State.SkippedVersion}", $"Skipped version v{State.SkippedVersion}"),
                        T("清除后将在启动时再次提醒此版本", "Reset to be notified about this version again"),
                        clearSkipBtn));
                }

                var footerRow = new Grid();
                footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var releasesLink = new Button
                {
                    Content = T("在 GitHub Releases 查看所有版本 ↗", "View All Releases on GitHub ↗"),
                    FontSize = 11.5, Padding = new Thickness(0, 2, 0, 2),
                    Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                    Foreground = GitXPalette.AccentBrush(dark)
                };
                releasesLink.Click += (_, _) => OpenExternalUrl(Release.RepositoryUrl + "/releases");
                footerRow.Children.Add(releasesLink);
                if (lastUpdateCheckedAt is { } checkedAt)
                {
                    var tsText = new TextBlock
                    {
                        Text = T($"上次检查：{checkedAt.LocalDateTime:HH:mm:ss}", $"Last checked: {checkedAt.LocalDateTime:HH:mm:ss}"),
                        FontSize = 10.5, Foreground = GitXPalette.TextSecondary(dark),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(tsText, 1);
                    footerRow.Children.Add(tsText);
                }
                updateRows.Add(footerRow);

                bodyHost.Children.Add(MakeCard(
                    T("软件更新", "Software Updates"), "\uE896",
                    Color.FromArgb(255, 0xF0, 0x6A, 0x4E),
                    updateRows));
            }
            else if (activeTab == "layout")
            {
                foreach (var card in BuildInterfaceLayoutSettingsCards(ScheduleLayoutApply, FlushLayoutApply))
                    bodyHost.Children.Add(card);
            }
            else
            {
                // AI Assistant tab: Saved Profiles card
                var currentProfile = State.CurrentAIProfile();
                var profileNames = State.AIProfiles.Select(p => p.Name).ToArray();
                var profileCombo = new ComboBox
                {
                    PlaceholderText = profileNames.Length == 0 ? T("暂无已保存配置", "No saved profiles") : T("选择已保存配置…", "Select saved profile…"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    FontSize = 12, CornerRadius = new CornerRadius(8),
                    IsEnabled = profileNames.Length > 0
                };
                foreach (var pn in profileNames)
                    profileCombo.Items.Add(currentProfile != null && pn == currentProfile.Name ? $"{pn}  ✓" : pn);
                if (currentProfile != null)
                    profileCombo.SelectedIndex = Array.IndexOf(profileNames, currentProfile.Name);
                profileCombo.SelectionChanged += (_, _) =>
                {
                    if (profileCombo.SelectedIndex < 0 || profileCombo.SelectedIndex >= State.AIProfiles.Count) return;
                    var picked = State.AIProfiles[profileCombo.SelectedIndex];
                    if (currentProfile != null && string.Equals(currentProfile.Name, picked.Name, StringComparison.Ordinal)) return;
                    State.SelectAIProfile(picked);
                    aiEndpoint = State.Assistant.Endpoint;
                    aiModel = State.Assistant.Model;
                    aiKey = State.Assistant.ApiKey;
                    aiPresetIndex = Array.IndexOf(presetEndpoints, aiEndpoint);
                    if (aiPresetIndex < 0) aiPresetIndex = 3;
                    profileNameDraft = picked.Name;
                    availableModels = [];
                    modelLoadError = null;
                    aiTestMessage = null;
                    Save();
                    Render();
                };

                var newProfileBtn = new Button
                {
                    Content = T("新建空白", "New Blank"),
                    FontSize = 11.5, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(8)
                };
                newProfileBtn.Click += (_, _) =>
                {
                    aiEndpoint = "";
                    aiModel = "";
                    aiKey = "";
                    aiPresetIndex = 3;
                    profileNameDraft = "";
                    availableModels = [];
                    modelLoadError = null;
                    aiTestMessage = null;
                    PersistAiDraft();
                    Render();
                };

                var affectedOnCurrent = currentProfile != null ? State.ProjectsUsingAIProfile(currentProfile.Name) : [];
                bool confirmingDelete = currentProfile != null
                    && string.Equals(pendingDeleteProfileName, currentProfile.Name, StringComparison.OrdinalIgnoreCase);
                var deleteProfileBtn = new Button
                {
                    Content = confirmingDelete ? T("确认删除", "Confirm Delete") : T("删除", "Delete"),
                    IsEnabled = currentProfile != null,
                    FontSize = 11.5, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(8),
                    Foreground = currentProfile != null ? new SolidColorBrush(Color.FromArgb(255, 0xDC, 0x26, 0x26)) : GitXPalette.TextSecondary(dark)
                };
                deleteProfileBtn.Click += (_, _) =>
                {
                    if (currentProfile == null) return;
                    if (affectedOnCurrent.Length > 0 && !confirmingDelete)
                    {
                        pendingDeleteProfileName = currentProfile.Name;
                        Render();
                        return;
                    }
                    pendingDeleteProfileName = null;
                    State.DeleteAIProfile(currentProfile.Name);
                    aiEndpoint = State.Assistant.Endpoint;
                    aiModel = State.Assistant.Model;
                    aiKey = State.Assistant.ApiKey;
                    aiPresetIndex = 3;
                    profileNameDraft = "";
                    availableModels = [];
                    modelLoadError = null;
                    aiTestMessage = null;
                    Save();
                    Render();
                };

                var profileSelectRow = new Grid { ColumnSpacing = 6 };
                profileSelectRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                profileSelectRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                profileSelectRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                profileSelectRow.Children.Add(profileCombo);
                Grid.SetColumn(newProfileBtn, 1);
                profileSelectRow.Children.Add(newProfileBtn);
                Grid.SetColumn(deleteProfileBtn, 2);
                profileSelectRow.Children.Add(deleteProfileBtn);

                var suggested = State.SuggestedAIProfileName();
                var profileNameBox = new TextBox
                {
                    Text = profileNameDraft,
                    PlaceholderText = suggested.Length > 0 ? T($"配置名称（留空默认：{suggested}）", $"Profile name (default: {suggested})") : T("输入配置名称，例如：工作 OpenAI", "Profile name, e.g. Work OpenAI"),
                    FontSize = 12, CornerRadius = new CornerRadius(8)
                };
                profileNameBox.TextChanged += (_, _) => profileNameDraft = profileNameBox.Text;
                var saveProfileBtn = new Button
                {
                    Content = T("保存配置", "Save Profile"),
                    FontSize = 11.5, Padding = new Thickness(11, 5, 11, 5), CornerRadius = new CornerRadius(8)
                };
                saveProfileBtn.Click += (_, _) =>
                {
                    PersistAiDraft();
                    var targetName = profileNameDraft.Trim().Length > 0 ? profileNameDraft.Trim() : State.SuggestedAIProfileName();
                    if (targetName.Length == 0 || string.IsNullOrWhiteSpace(State.Assistant.Model))
                    {
                        aiTestOk = false;
                        aiTestMessage = T("请先填写有效的 Base URL 和模型名称", "Enter a valid Base URL and model first");
                        Render();
                        return;
                    }
                    State.SaveAIProfile(targetName);
                    profileNameDraft = targetName;
                    Save();
                    aiTestOk = true;
                    aiTestMessage = T($"已保存配置：{targetName}", $"Saved profile: {targetName}");
                    Render();
                };
                var profileSaveRow = new Grid { ColumnSpacing = 6 };
                profileSaveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                profileSaveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                profileSaveRow.Children.Add(profileNameBox);
                Grid.SetColumn(saveProfileBtn, 1);
                profileSaveRow.Children.Add(saveProfileBtn);

                var profileCardRows = new List<UIElement> { profileSelectRow, profileSaveRow };
                if (confirmingDelete && affectedOnCurrent.Length > 0)
                {
                    profileCardRows.Add(new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(24, 0xEF, 0x44, 0x44)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(72, 0xEF, 0x44, 0x44)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 6, 10, 6),
                        Child = new TextBlock
                        {
                            Text = T(
                                $"有 {affectedOnCurrent.Length} 个仓库绑定了此配置；删除后发送会被阻止，需重新选择或恢复跟随全局。再次点击「确认删除」以继续。",
                                $"{affectedOnCurrent.Length} repositories are bound to this profile; AI requests will be blocked until rebound or switched to Global. Click Confirm Delete again to proceed."),
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xDC, 0x26, 0x26)),
                            TextWrapping = TextWrapping.Wrap
                        }
                    });
                }

                bodyHost.Children.Add(MakeCard(
                    T("已保存配置", "Saved Profiles"), "\uE77B",
                    Color.FromArgb(255, 0x3B, 0x82, 0xF6),
                    profileCardRows));

                // Connection & Model card
                var presetSeg = SegmentedControl(
                    [("0", "Ollama"), ("1", "OpenAI"), ("2", "DeepSeek"), ("3", T("自定义", "Custom"))],
                    aiPresetIndex.ToString(),
                    val =>
                    {
                        int next = int.Parse(val);
                        var prevHost = HostOf(aiEndpoint);
                        aiPresetIndex = next;
                        if (next < 3)
                        {
                            aiEndpoint = presetEndpoints[next];
                            aiModel = presetModels[next];
                            if (!string.Equals(prevHost, HostOf(aiEndpoint), StringComparison.OrdinalIgnoreCase))
                            {
                                aiKey = "";
                                availableModels = [];
                                modelLoadError = null;
                            }
                        }
                        aiTestMessage = null;
                        PersistAiDraft();
                        Render();
                    });

                var urlBox = new TextBox
                {
                    Text = aiEndpoint, PlaceholderText = "http://localhost:11434/v1",
                    FontFamily = new FontFamily("Consolas"), FontSize = 12,
                    CornerRadius = new CornerRadius(8), Width = 320
                };
                var keyBox = new PasswordBox
                {
                    Password = aiKey, PlaceholderText = T("Ollama 本地可留空", "Optional for local Ollama"),
                    FontSize = 12, CornerRadius = new CornerRadius(8), Width = 320
                };
                var modelBox = new TextBox
                {
                    Text = aiModel, PlaceholderText = "qwen2.5-coder:7b",
                    FontFamily = new FontFamily("Consolas"), FontSize = 12,
                    CornerRadius = new CornerRadius(8)
                };
                var refreshModelsBtn = new Button
                {
                    Content = isLoadingModels ? T("拉取中…", "Loading…") : T("刷新模型", "Load Models"),
                    IsEnabled = !isLoadingModels,
                    FontSize = 11.5, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(8)
                };
                refreshModelsBtn.Click += async (_, _) =>
                {
                    PersistAiDraft();
                    isLoadingModels = true;
                    modelLoadError = null;
                    Render();
                    try
                    {
                        var fetched = await State.Assistant.ListModels(AssistantHttp, State.Assistant.ApiKey, lifetime.Token);
                        availableModels = fetched;
                        modelLoadError = fetched.Length == 0 ? T("未返回可用模型", "No models returned") : null;
                    }
                    catch (Exception ex)
                    {
                        availableModels = [];
                        modelLoadError = ex.Message;
                    }
                    finally
                    {
                        isLoadingModels = false;
                        Render();
                    }
                };
                var modelInputGrid = new Grid { ColumnSpacing = 6, Width = 320 };
                modelInputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                modelInputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                modelInputGrid.Children.Add(modelBox);
                Grid.SetColumn(refreshModelsBtn, 1);
                modelInputGrid.Children.Add(refreshModelsBtn);

                urlBox.TextChanged += (_, _) =>
                {
                    var oldHost = HostOf(aiEndpoint);
                    aiEndpoint = urlBox.Text;
                    if (!string.Equals(oldHost, HostOf(aiEndpoint), StringComparison.OrdinalIgnoreCase))
                    {
                        aiKey = "";
                        keyBox.Password = "";
                        availableModels = [];
                        modelLoadError = null;
                    }
                    PersistAiDraft();
                };
                modelBox.TextChanged += (_, _) => { aiModel = modelBox.Text; PersistAiDraft(); };
                keyBox.PasswordChanged += (_, _) => { aiKey = keyBox.Password; PersistAiDraft(); };

                var connRows = new List<UIElement>
                {
                    SettingRow(T("服务预设", "Provider Preset"), null, presetSeg),
                    SettingRow("Base URL", null, urlBox),
                    SettingRow("API Key", null, keyBox),
                    SettingRow(T("模型名称", "Model Name"), null, modelInputGrid)
                };

                if (!string.IsNullOrEmpty(modelLoadError))
                {
                    connRows.Add(new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(24, 0xEF, 0x44, 0x44)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(72, 0xEF, 0x44, 0x44)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 6, 10, 6),
                        Child = new TextBlock
                        {
                            Text = modelLoadError, FontSize = 11,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xDC, 0x26, 0x26)),
                            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
                        }
                    });
                }

                if (availableModels.Length > 0)
                {
                    var filterBox = new TextBox
                    {
                        Text = modelFilter,
                        PlaceholderText = T($"筛选 {availableModels.Length} 个模型…", $"Filter {availableModels.Length} models…"),
                        FontSize = 11.5, CornerRadius = new CornerRadius(8)
                    };
                    var modelsHost = new StackPanel { Spacing = 2 };
                    void FillModels()
                    {
                        modelsHost.Children.Clear();
                        var q = filterBox.Text.Trim();
                        var matches = availableModels
                            .Where(m => q.Length == 0 || m.Contains(q, StringComparison.OrdinalIgnoreCase))
                            .Take(80).ToArray();
                        foreach (var m in matches)
                        {
                            var modelId = m;
                            bool active = string.Equals(aiModel, modelId, StringComparison.Ordinal);
                            var pickBtn = new Button
                            {
                                Content = active ? $"{modelId}  ✓" : modelId,
                                HorizontalAlignment = HorizontalAlignment.Stretch,
                                HorizontalContentAlignment = HorizontalAlignment.Left,
                                FontFamily = new FontFamily("Consolas"), FontSize = 11,
                                Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(6),
                                BorderThickness = new Thickness(0),
                                Background = active ? GitXPalette.AccentSoftBrush(dark) : new SolidColorBrush(Colors.Transparent),
                                Foreground = active ? GitXPalette.AccentBrush(dark) : GitXPalette.TextPrimary(dark)
                            };
                            pickBtn.Click += (_, _) =>
                            {
                                aiModel = modelId;
                                modelBox.Text = modelId;
                                PersistAiDraft();
                                FillModels();
                            };
                            modelsHost.Children.Add(pickBtn);
                        }
                        if (matches.Length == 0)
                            modelsHost.Children.Add(new TextBlock
                            {
                                Text = T("无匹配模型", "No matching models"), FontSize = 11,
                                Foreground = GitXPalette.TextSecondary(dark), Margin = new Thickness(8, 4, 8, 4)
                            });
                    }
                    filterBox.TextChanged += (_, _) => { modelFilter = filterBox.Text; FillModels(); };
                    FillModels();
                    connRows.Add(new StackPanel
                    {
                        Spacing = 6,
                        Children =
                        {
                            filterBox,
                            new Border
                            {
                                Background = GitXPalette.PillBrush(dark),
                                BorderBrush = GitXPalette.BorderBrush(dark),
                                BorderThickness = new Thickness(1),
                                CornerRadius = new CornerRadius(8),
                                Padding = new Thickness(4),
                                Child = new ScrollViewer
                                {
                                    MaxHeight = 140,
                                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                                    Content = modelsHost
                                }
                            }
                        }
                    });
                }

                var testRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                var testBtn = new Button
                {
                    Content = isTestingAi ? T("测试中…", "Testing…") : T("测试连接", "Test Connection"),
                    IsEnabled = !isTestingAi,
                    Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                    CornerRadius = new CornerRadius(9), Padding = new Thickness(13, 6, 13, 6), FontSize = 12
                };
                testBtn.Click += async (_, _) =>
                {
                    PersistAiDraft();
                    isTestingAi = true;
                    aiTestMessage = null;
                    Render();
                    try
                    {
                        var reply = await State.Assistant.TestConnection(AssistantHttp, State.Assistant.ApiKey, lifetime.Token);
                        aiTestOk = true;
                        var snippet = reply.Length > 36 ? reply[..36] + "…" : reply;
                        aiTestMessage = T($"✓ 连接成功：{snippet}", $"✓ Connected: {snippet}");
                    }
                    catch (Exception ex)
                    {
                        aiTestOk = false;
                        aiTestMessage = ex.Message;
                    }
                    finally
                    {
                        isTestingAi = false;
                        Render();
                    }
                };
                testRow.Children.Add(testBtn);
                if (!string.IsNullOrEmpty(aiTestMessage))
                {
                    var badge = GitXPalette.CreatePillBadge(aiTestMessage,
                        aiTestOk ? Color.FromArgb(255, 0x05, 0x96, 0x69) : Color.FromArgb(255, 0xDC, 0x26, 0x26),
                        aiTestOk ? Color.FromArgb(28, 0x10, 0xB9, 0x81) : Color.FromArgb(28, 0xEF, 0x44, 0x44),
                        10.5);
                    if (badge.Child is TextBlock tb) { tb.MaxWidth = 340; tb.TextWrapping = TextWrapping.Wrap; }
                    testRow.Children.Add(badge);
                }
                connRows.Add(testRow);

                bodyHost.Children.Add(MakeCard(
                    T("AI 自动生成提交信息", "AI Commit Message Generation"), "\uE945",
                    Color.FromArgb(255, 0x8A, 0x63, 0xF2),
                    connRows));

                var commitLanguage = SegmentedControl(
                    [("", T("跟随界面", "Match app")), ("zh", "简体中文"), ("en", "English")],
                    State.CommitLanguage,
                    val =>
                    {
                        State.CommitLanguage = val;
                        SyncPromptLanguage();
                        Render();
                    });
                var promptHeader = new Grid();
                promptHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                promptHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                promptHeader.Children.Add(new TextBlock
                {
                    Text = T("自定义提交信息生成提示词", "Custom commit message system prompt"),
                    FontSize = 11.5, Foreground = GitXPalette.TextSecondary(dark),
                    VerticalAlignment = VerticalAlignment.Center
                });
                var resetPromptBtn = new Button
                {
                    Content = T("恢复默认", "Reset Default"),
                    FontSize = 11.5, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(8)
                };
                resetPromptBtn.Click += (_, _) =>
                {
                    aiPrompt = Assistant.DefaultPromptForLanguage(State.EffectiveCommitLanguage);
                    PersistAiDraft();
                    Render();
                };
                Grid.SetColumn(resetPromptBtn, 1);
                promptHeader.Children.Add(resetPromptBtn);

                var promptBox = new TextBox
                {
                    Text = aiPrompt,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11.5,
                    MinHeight = 120,
                    MaxHeight = 180,
                    CornerRadius = new CornerRadius(8)
                };
                promptBox.TextChanged += (_, _) => { aiPrompt = promptBox.Text; PersistAiDraft(); };

                bodyHost.Children.Add(MakeCard(
                    T("系统提示词", "System Prompt"), "\uE8A5",
                    Color.FromArgb(255, 0x8A, 0x63, 0xF2),
                    [SettingRow(T("提交信息语言", "Commit language"), null, commitLanguage), promptHeader, promptBox]));

                // Privacy & File Exclusions card (P0-A-04 / G02)
                var confirmPreviewToggle = new ToggleSwitch
                {
                    IsOn = State.ConfirmAISendPreview,
                    OnContent = "", OffContent = "", MinWidth = 0
                };
                confirmPreviewToggle.Toggled += (_, _) =>
                {
                    State.ConfirmAISendPreview = confirmPreviewToggle.IsOn;
                    Save();
                };

                var autoFilesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                autoFilesRow.Children.Add(new TextBlock
                {
                    Text = T("自动读取仓库规则：", "Auto-detected repo files:"),
                    FontSize = 11,
                    Foreground = GitXPalette.TextSecondary(dark),
                    VerticalAlignment = VerticalAlignment.Center
                });
                foreach (var ignoreName in AIPrivacyRules.SupportedIgnoreFileNames)
                {
                    autoFilesRow.Children.Add(GitXPalette.CreatePillBadge(
                        ignoreName,
                        Color.FromArgb(255, 0x8A, 0x63, 0xF2),
                        Color.FromArgb(28, 0x8A, 0x63, 0xF2),
                        10.5));
                }

                var excludeHeader = new Grid { ColumnSpacing = 8 };
                excludeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                excludeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                excludeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                excludeHeader.Children.Add(new TextBlock
                {
                    Text = T("全局额外排除规则", "Global Extra Exclusion Rules"),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    Foreground = GitXPalette.TextPrimary(dark),
                    VerticalAlignment = VerticalAlignment.Center
                });

                var excludeBox = new TextBox
                {
                    Text = State.AIExcludePatterns ?? "",
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11.5,
                    MinHeight = 90,
                    MaxHeight = 140,
                    CornerRadius = new CornerRadius(8)
                };
                excludeBox.TextChanged += (_, _) =>
                {
                    State.AIExcludePatterns = excludeBox.Text;
                    Save();
                };

                var addCommonBtn = new Button
                {
                    Content = T("填入常用敏感规则", "Add Common Patterns"),
                    FontSize = 11,
                    Padding = new Thickness(9, 4, 9, 4),
                    CornerRadius = new CornerRadius(8)
                };
                addCommonBtn.Click += (_, _) =>
                {
                    excludeBox.Text = AIPrivacyPreset.AppendCommonSensitivePatterns(excludeBox.Text);
                };
                Grid.SetColumn(addCommonBtn, 1);
                excludeHeader.Children.Add(addCommonBtn);

                var clearExcludeBtn = new Button
                {
                    Content = T("清空", "Clear"),
                    FontSize = 11,
                    Padding = new Thickness(9, 4, 9, 4),
                    CornerRadius = new CornerRadius(8)
                };
                clearExcludeBtn.Click += (_, _) =>
                {
                    excludeBox.Text = "";
                };
                Grid.SetColumn(clearExcludeBtn, 2);
                excludeHeader.Children.Add(clearExcludeBtn);

                var privacyHint = new TextBlock
                {
                    Text = T(
                        "每行一条 gitignore 风格规则（如 .env、*.key、secrets/）。优先级：全局规则 < 仓库忽略文件 < 仓库专属规则。路径过滤无法识别普通源码中的密钥内容。",
                        "One gitignore-style pattern per line (e.g. .env, *.key, secrets/). Priority: global < repo ignore files < repo rules. Path filtering cannot detect secrets inside source code."),
                    FontSize = 10.5,
                    Foreground = GitXPalette.TextSecondary(dark),
                    TextWrapping = TextWrapping.Wrap
                };

                bodyHost.Children.Add(MakeCard(
                    T("隐私与发送范围控制", "Privacy & File Exclusions"), "\uE72E",
                    Color.FromArgb(255, 0x8A, 0x63, 0xF2),
                    [
                        SettingRow(
                            T("发送给 AI 前核对范围与内容", "Review scope and content before sending"),
                            T("每次请求前确认目标服务、待发文件与实际 Diff。关闭后隐私排除规则仍会生效。", "Confirm target service, files, and diff before each request. Privacy exclusions always stay active."),
                            confirmPreviewToggle),
                        autoFilesRow,
                        excludeHeader,
                        excludeBox,
                        privacyHint
                    ]));
            }
        }

        Render();
        toolWin = CreateToolWindow(
            T("设置", "Settings"),
            "\uE713",
            GitXPalette.AccentColor(1),
            shell,
            width: 780,
            height: 680,
            minWidth: 580,
            minHeight: 460,
            sessionKey: "settings",
            closeOnEscape: true,
            onClosed: () =>
            {
                dialogClosed = true;
                settingsDialogOpen = false;
                if (layoutDirty) FlushLayoutApply();
                else layoutTimer.Stop();
                PersistAiDraft();
            });

        _ = Task.Run(async () =>
        {
            var env = await Repository.GitEnvironment(lifetime.Token);
            DispatcherQueue.TryEnqueue(() =>
            {
                gitPath = env.Path;
                gitVersion = env.Version;
                gitLoaded = true;
                if (!dialogClosed && activeTab == "general") Render();
            });
        });
        return Task.CompletedTask;
    }
}
