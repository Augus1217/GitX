using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitX", "workspace.json");
    private static WorkspaceState State = new();
    private static bool initialized;
    private readonly List<Project> tabs = [];
    private readonly List<Project> recent = [];
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly List<(string Title, MenuFlyout Flyout)> collectedMenus = [];
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool indexOnlyRefresh;
    private bool checkingIndex;
    private CancellationTokenSource? workspaceRefresh;
    private readonly WorkspaceRefreshQueue refreshQueue = new();
    private Project ActiveProject => State.Remember(repo!.Root);

    private void InitializeWorkspace()
    {
        if (!initialized)
        {
            try { State = WorkspaceState.Load(SettingsFile); }
            catch (Exception ex)
            {
                if (File.Exists(SettingsFile)) File.Copy(SettingsFile, SettingsFile + "." + Guid.NewGuid() + ".bak");
                ToolTipService.SetToolTip(RepoName, ex.Message);
            }
            initialized = true;
        }
        GitXPalette.ConfigureRepoAccent(State.RepoAccentMode, State.FixedRepoAccentIndex);
        GitXPalette.ConfigureLayout(State.Layout);
        if (Enum.TryParse<ElementTheme>(State.Theme, out var theme)) Shell.RequestedTheme = theme;
        Shell.Loaded += StartupUpdate;
        Shortcut(VirtualKey.K, Library);
        Shortcut(VirtualKey.Tab, () => recent.Count < 2 ? Task.CompletedTask : Switch(recent[1].Root));
        Shortcut(VirtualKey.W, () => repo == null ? Task.CompletedTask : CloseTab(ActiveProject));
        Shortcut(VirtualKey.N, () => NewWindow());
        debounce.Tick += async (_, _) =>
        {
            if (busy || stageTask != null || workspaceRefresh != null) return;
            debounce.Stop();
            if (State.AutoRefresh) await RefreshWorkspace(manual: false, indexOnly: indexOnlyRefresh);
        };
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
                ScheduleMemoryTrim();
            else if (repo != null && State.AutoRefresh)
                QueueRefresh();
        };
    }

    private void Shortcut(VirtualKey key, Func<Task> action)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Control };
        shortcut.Invoked += async (_, e) => { e.Handled = true; await Execute(action); };
        Shell.KeyboardAccelerators.Add(shortcut);
    }

    private void SaveDraft()
    {
        if (repo != null) ActiveProject.Draft = Message.Text;
    }

    private void Save()
    {
        try { State.Save(SettingsFile); }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }

    private void BuildToolbar()
    {
        collectedMenus.Clear();

        var addMenu = new MenuFlyout();
        Entry(addMenu, T("打开本地仓库  Ctrl+O", "Open repository  Ctrl+O"), async () =>
        {
            if (await Folder() is string f) await Switch(f);
        });
        Entry(addMenu, T("克隆仓库…", "Clone repository…"), () => CreateRepository(true));
        Entry(addMenu, T("新建仓库…", "Initialize repository…"), () => CreateRepository(false));
        Entry(addMenu, T("扫描目录…", "Scan folder…"), Scan);
        Entry(addMenu, T("导入 Sourcetree 书签…", "Import Sourcetree…"), Import);
        Entry(addMenu, T("新建分组…", "New group…"), () => CreateGroupDialog());
        addMenu.Items.Add(new MenuFlyoutSeparator());
        Entry(addMenu, T("新建窗口  Ctrl+N", "New window  Ctrl+N"), () => NewWindow());
        AddRepoBtn.Flyout = addMenu;

        var pullMenu = new MenuFlyout();
        Entry(pullMenu, T("拉取 (Pull)", "Pull"), () => repo == null ? Task.CompletedTask : Pull(false));
        Entry(pullMenu, T("拉取并变基 (Rebase)", "Pull with rebase"), () => repo == null ? Task.CompletedTask : Pull(true));
        PullButton.Flyout = pullMenu;

        var pushMenu = new MenuFlyout();
        Entry(pushMenu, T("推送当前分支…", "Push current branch…"), () => repo == null ? Task.CompletedTask : Push());
        Entry(pushMenu, T("获取所有已打开仓库", "Fetch all open projects"), async () =>
        {
            var failures = new List<string>();
            foreach (var p in tabs)
            {
                try { await (await Repository.Open(p.Root, lifetime.Token)).Fetch(lifetime.Token); }
                catch (DubiousOwnershipException) { failures.Add(p.Name + "  " + T("需要信任目录（请点击仓库打开并信任）", "Trust required (open repository to trust)")); }
                catch (Exception ex) { failures.Add(p.Name + "  " + ex.Message); }
            }
            if (repo != null) await Load(repo);
            if (failures.Count > 0) Notice.Text = string.Join("\n", failures);
        });
        Entry(pushMenu, T("添加远程仓库…", "Add remote…"), () => repo == null ? Task.CompletedTask : AddRemoteDialog());
        PushButton.Flyout = pushMenu;

        if (repo != null) AddTools();

        MenuFlyout? FindMenu(params string[] names) =>
            collectedMenus.FirstOrDefault(m => names.Contains(m.Title)).Flyout;

        ChangesToolsBtn.Flyout = FindMenu("变更", "Changes");
        CommitActionsBtn.Flyout = FindMenu("提交操作", "Commit");

        var more = new MenuFlyout();
        if (repo != null)
        {
            foreach (var (title, flyout) in collectedMenus)
            {
                if (title is "变更" or "Changes" or "提交操作" or "Commit" or "同步" or "Sync") continue;
                var sub = new MenuFlyoutSubItem { Text = title };
                foreach (var item in flyout.Items.ToArray())
                {
                    flyout.Items.Remove(item);
                    sub.Items.Add(item);
                }
                if (sub.Items.Count > 0) more.Items.Add(sub);
            }
            more.Items.Add(new MenuFlyoutSeparator());
            Entry(more, T("仓库设置（名称、分组与 AI 隐私）…", "Repository settings…"), EditProject);
            Entry(more, T("在新窗口打开", "Open in new window"), () => NewWindow(repo.Root));
            AddExternalAppMenuItems(more, repo.Root);
            more.Items.Add(new MenuFlyoutSeparator());
        }
        UpdateMenu(more);
        Entry(more, T("外观与语言", "Appearance and language"), Appearance);
        MoreToolsButton.Flyout = more;
    }

    private void AddTools()
    {
        if (repo != null) { GitMenus(); ChangesMenu(); IntegrationMenus(); InspectionMenu(); CompareMenu(); }
        StatisticsMenu();
    }

    private MenuFlyout Menu(string title)
    {
        var menu = new MenuFlyout();
        collectedMenus.Add((title, menu));
        return menu;
    }

    private void Entry(MenuFlyout menu, string title, Func<Task> action) =>
        AddMenuItem(menu, title, () => Execute(action));

    private static void AddMenuItem(MenuFlyout menu, string title, Func<Task> onClick)
    {
        var item = new MenuFlyoutItem { Text = title };
        item.Click += async (_, _) => await onClick();
        menu.Items.Add(item);
    }

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private static StackPanel Form(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 310 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static ComboBox Choices(string label, IEnumerable<string> choices, int index = 0)
    {
        var box = new ComboBox { Header = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var choice in choices) box.Items.Add(choice);
        if (box.Items.Count > 0) box.SelectedIndex = Math.Clamp(index, 0, box.Items.Count - 1);
        return box;
    }

    private void CopyTextToClipboard(string text, string? notice = null)
    {
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
        Notice.Text = notice ?? T($"已复制：{text}", $"Copied: {text}");
    }

    private async Task<bool> Ask(string title, UIElement body, string? accept = null, XamlRoot? xamlRoot = null)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot ?? Shell.XamlRoot, RequestedTheme = Shell.RequestedTheme, Title = title,
            Content = new ScrollViewer { Content = body, MaxHeight = Math.Clamp(Shell.ActualHeight - 210, 160, 560) },
            PrimaryButtonText = accept ?? T("确定", "OK"), CloseButtonText = T("取消", "Cancel")
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task<string?> Folder()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private Task Appearance() => OpenSettings();

    private static string FormatDubiousOwnershipNotice(DubiousOwnershipException ex)
    {
        var displayPath = GitSafeDirectory.FormatDisplayPath(ex.RepositoryPath);
        return T($"Git 检测到目录所有权不一致，需要信任后才能打开：{displayPath}",
            $"Git blocked access due to dubious ownership. Open the repository to trust it: {displayPath}");
    }

    private async Task<bool> ConfirmTrustRepositoryDialogAsync(DubiousOwnershipException ex)
    {
        if (Shell.XamlRoot == null) return false;
        var dark = IsDark;
        var displayPath = GitSafeDirectory.FormatDisplayPath(ex.RepositoryPath);
        var commandPreview = $"git config --global --add safe.directory \"{ex.SafeDirectoryEntry}\"";

        var dialog = new ContentDialog
        {
            PrimaryButtonText = T("信任并打开", "Trust and Open"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        ConfigureSheetDialog(dialog, 520);

        var subtitle = ex.IsWslPath
            ? T("Git for Windows 访问 WSL 文件系统时，Linux 文件所有者与当前 Windows 账号不同，需确认信任后才能打开。",
                "When Git for Windows accesses WSL paths, the Linux file owner differs from your Windows account. Confirm trust to open this repository.")
            : T("Git 检测到该目录的所有者与当前系统账号不一致，为避免执行不安全的仓库配置，需要确认信任后才能打开。",
                "Git detected that this directory is owned by a different account. Confirm trust to allow Git operations here.");

        var pathText = new TextBlock
        {
            Text = displayPath,
            FontFamily = GitXPalette.MonoFont,
            FontSize = 12,
            Foreground = GitXPalette.TextPrimary(dark),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var commandText = new TextBlock
        {
            Text = commandPreview,
            FontFamily = GitXPalette.MonoFont,
            FontSize = 11.5,
            Foreground = GitXPalette.TextSecondary(dark),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var warningBanner = SheetWarningBanner(out var warningText);
        SetSheetWarning(warningBanner, warningText,
            T("仅在你信任该仓库来源及目录内容时继续操作。此配置会写入当前用户的全局 Git 配置。",
                "Proceed only if you trust this repository and its contents. This writes to your global Git configuration."));

        var root = new StackPanel { Spacing = 12, MinWidth = 480 };
        root.Children.Add(SheetHeader(
            T("需要信任此仓库目录", "Trust This Repository Directory?"),
            subtitle,
            "\uE72E",
            Color.FromArgb(255, 0xD9, 0x77, 0x06)));
        root.Children.Add(SheetCard(
            SheetFieldRow(T("仓库目录", "Repository Directory"), pathText),
            SheetFieldRow(T("将写入的 Git 安全配置", "Git Configuration to Add"), commandText)));
        root.Children.Add(warningBanner);
        dialog.Content = root;

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task<Repository?> OpenRepositoryWithTrustPromptAsync(string root)
    {
        try
        {
            return await Repository.Open(root, lifetime.Token);
        }
        catch (DubiousOwnershipException ex)
        {
            if (Shell.XamlRoot == null)
            {
                Notice.Text = FormatDubiousOwnershipNotice(ex);
                return null;
            }
            if (!await ConfirmTrustRepositoryDialogAsync(ex))
            {
                Notice.Text = T("已取消打开未信任的仓库目录。", "Cancelled opening untrusted repository directory.");
                return null;
            }
            await GitSafeDirectory.TrustDirectoryAsync(ex.SafeDirectoryEntry, lifetime.Token);
            var opened = await Repository.Open(root, lifetime.Token);
            var displayPath = GitSafeDirectory.FormatDisplayPath(ex.RepositoryPath);
            Notice.Text = T($"已将目录加入 Git 安全列表：{displayPath}",
                $"Added directory to Git safe.directory: {displayPath}");
            return opened;
        }
    }

    private async Task Switch(string root)
    {
        if (await OpenRepositoryWithTrustPromptAsync(root) is not { } opened) return;
        await Load(opened);
    }

    private static readonly HashSet<MainWindow> ExtraWindows = [];
    private async Task NewWindow(string? root = null)
    {
        var window = new MainWindow(restoreSession: false);
        ExtraWindows.Add(window);
        window.Closed += (_, _) => ExtraWindows.Remove(window);
        window.Activate();
        if (root != null) await window.Execute(() => window.Switch(root));
    }

    private void ActivateTab(string root)
    {
        var project = State.Remember(root);
        if (!tabs.Contains(project)) tabs.Add(project);
        recent.Remove(project);
        recent.Insert(0, project);
        DrawTabs();
        RenderSidebar();
        BuildToolbar();
        Save();
    }

    private void ApplyRepoTabBarVisibility()
    {
        // The native drag area stays available even when the tab strip is hidden.
        bool compact = !State.ShowRepoTabBar;
        TabStripBackground.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        MainColumn.Padding = new Thickness(8, compact ? 0 : 10, 14, 8);
        double headerInset = compact ? 5 : 10;
        RepoHeaderCard.Padding = new Thickness(14, headerInset, 14, headerInset);
        RepoHeaderRows.Spacing = compact ? 6 : 8;

        DrawTabs();
        UpdateTabsScrollMaxWidth();
    }

    private void DrawTabs()
    {
        bool show = State.ShouldShowRepoTabBar(tabs.Count);
        TabsScroll.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Tabs.Children.Clear();
        if (!show) return;
        var dark = IsDark;
        var duplicateNames = DuplicateProjectNames();
        foreach (var p in tabs.OrderByDescending(x => x.Pinned))
        {
            bool active = topMode == "workspace" && repo != null
                && string.Equals(p.Root, repo.Root, StringComparison.OrdinalIgnoreCase);
            var label = duplicateNames.Contains(p.Name) && ParentFolderName(p.Root) is { Length: > 0 } parent
                ? $"{parent}/{p.Name}"
                : p.Name;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(GitXPalette.CreateRepoAvatar(p.Name, 18));
            row.Children.Add(new TextBlock
            {
                Text = (p.Pinned ? "◆ " : "") + label,
                FontSize = 12,
                FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = active ? GitXPalette.TextPrimary(dark) : GitXPalette.TextSecondary(dark),
                MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            var closeBtn = new Button
            {
                Content = "×", FontSize = 12, Padding = new Thickness(4, 0, 4, 1),
                Background = GitXPalette.TransparentBrush, BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5), Foreground = GitXPalette.TextSecondary(dark),
                VerticalAlignment = VerticalAlignment.Center
            };
            closeBtn.Click += async (_, _) => await Execute(() => CloseTab(p));
            row.Children.Add(closeBtn);

            var button = new Button
            {
                Content = row,
                Padding = new Thickness(8, 4, 4, 4),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(active ? 1 : 0),
                BorderBrush = active ? GitXPalette.CardBorderBrush(dark) : null,
                Background = active ? GitXPalette.CardBrush(dark) : GitXPalette.TransparentBrush
            };
            ToolTipService.SetToolTip(button, p.Root);
            button.Click += async (_, _) => await Execute(() => Switch(p.Root));
            button.ContextFlyout = LazyMenu(menu =>
            {
                Entry(menu, p.Pinned ? T("取消固定", "Unpin") : T("固定", "Pin"), () =>
                {
                    p.Pinned = !p.Pinned;
                    DrawTabs();
                    RenderSidebar();
                    Save();
                    return Task.CompletedTask;
                });
                Entry(menu, T("在新窗口打开", "Open in new window"), () => NewWindow(p.Root));
                AddExternalAppMenuItems(menu, p.Root);
                Entry(menu, T("关闭标签", "Close tab"), () => CloseTab(p));
            });
            Tabs.Children.Add(button);
        }
    }

    private async Task CloseTab(Project p)
    {
        if (repo != null && string.Equals(p.Root, repo.Root, StringComparison.OrdinalIgnoreCase))
        {
            SaveDraft();
            if (recent.Count > 1) await Switch(recent[1].Root);
            else
            {
                StopWatching();
                ResetMergeInsights();
                branchSnapshot = null;
                branchFolderExpansion.Clear();
                preview?.Cancel();
                commitPreview?.Cancel();
                pinnedCompareBase = null;
                repo = null;
                snapshot = null;
                commits = [];
                History.ItemsSource = Lines.ItemsSource = CommitDiffLines.ItemsSource = null;
                selectedChange = null;
                changeRows.Clear();
                ChangesListHost.Children.Clear();
                BranchDrawerHost.Children.Clear();
                CommitFilesList.Items.Clear();
                selectedCommitHash = null;
                RepoPath.Text = "";
                Title = "GitX";
                SetTopMode(State.DefaultNonWorkspaceTopMode());
                Localize();
                ScheduleMemoryTrim();
            }
        }
        tabs.Remove(p);
        recent.Remove(p);
        DrawTabs();
        RenderSidebar();
        Save();
    }

    private Task EditProject() => EditProjectDialog(ActiveProject);

    private async Task EditProjectDialog(Project p)
    {
        bool zh = Assistant.IsChineseLanguage(State.Language);
        var alias = new TextBox { Header = T("名称", "Name"), Text = p.Name, CornerRadius = new CornerRadius(8) };
        var groups = AllGroupNames();
        var groupItems = new[] { T("未分组", "Ungrouped") }.Concat(groups).ToArray();
        int selectedIdx = p.Group.Length == 0
            ? 0
            : groups.FindIndex(g => string.Equals(g, p.Group, StringComparison.OrdinalIgnoreCase)) + 1;
        var groupCombo = Choices(T("分组", "Group"), groupItems, Math.Max(0, selectedIdx));
        var newGroup = new TextBox
        {
            Header = T("或新建分组（可选）", "Or new group (optional)"),
            PlaceholderText = T("留空则使用上方选择", "Leave blank to use selection above"),
            CornerRadius = new CornerRadius(8)
        };

        // Per-repository AI service profile & privacy exclusions (P2-A-03 / P0-A-04)
        var profileOptions = new List<string> { T("跟随全局配置", "Follow Global Config") };
        foreach (var prof in State.AIProfiles)
            profileOptions.Add($"{prof.Name} ({prof.Model})");
        var currentBound = (p.AIProfileName ?? "").Trim();
        int boundIdx = currentBound.Length == 0
            ? 0
            : State.AIProfiles.FindIndex(prof => string.Equals(prof.Name, currentBound, StringComparison.OrdinalIgnoreCase)) + 1;
        bool boundMissing = currentBound.Length > 0 && boundIdx == 0;
        var aiProfileCombo = Choices(T("仓库 AI 服务配置", "Repository AI Profile"), profileOptions.ToArray(), Math.Max(0, boundIdx));
        if (boundMissing)
        {
            aiProfileCombo.SelectedIndex = -1;
            aiProfileCombo.PlaceholderText = T($"已失效：{currentBound}", $"Missing: {currentBound}");
        }
        var aiMissingNote = boundMissing
            ? new TextBlock
            {
                Text = T($"原绑定配置「{currentBound}」已被删除，请重新选择或显式选择跟随全局。",
                         $"Bound profile \"{currentBound}\" was deleted. Pick another or explicitly select Global."),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xDC, 0x26, 0x26)),
                TextWrapping = TextWrapping.Wrap
            }
            : null;

        var detected = AIPrivacyRules.DetectRootIgnoreFiles(p.Root);
        var detectedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        detectedRow.Children.Add(new TextBlock
        {
            Text = T("仓库忽略文件：", "Repo ignore files:"),
            FontSize = 11,
            Foreground = GitXPalette.TextSecondary(IsDark),
            VerticalAlignment = VerticalAlignment.Center
        });
        foreach (var (fileName, exists) in detected)
        {
            var fg = exists ? Color.FromArgb(255, 0x05, 0x96, 0x69) : GitXPalette.TextSecondary(IsDark).Color;
            var bg = exists ? Color.FromArgb(28, 0x10, 0xB9, 0x81) : GitXPalette.PillBrush(IsDark).Color;
            detectedRow.Children.Add(GitXPalette.CreatePillBadge(exists ? $"{fileName} ✓" : fileName, fg, bg, 10.5));
        }

        var aiExcludeBox = new TextBox
        {
            Header = T("本仓库额外 AI 排除规则（每行一条）", "Repository Extra AI Exclusion Rules"),
            Text = p.AIExcludePatterns ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11.5,
            MinHeight = 84,
            MaxHeight = 130,
            CornerRadius = new CornerRadius(8)
        };
        var addPresetBtn = new Button
        {
            Content = T("填入常用敏感规则", "Add Common Patterns"),
            FontSize = 11,
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        addPresetBtn.Click += (_, _) =>
        {
            aiExcludeBox.Text = AIPrivacyPreset.AppendCommonSensitivePatterns(aiExcludeBox.Text);
        };

        var controls = new List<UIElement> { alias, groupCombo, newGroup, aiProfileCombo };
        if (aiMissingNote != null) controls.Add(aiMissingNote);
        controls.Add(detectedRow);
        controls.Add(aiExcludeBox);
        controls.Add(addPresetBtn);

        if (!await Ask(T("仓库设置", "Repository settings"), Form(controls.ToArray()))) return;
        p.Alias = alias.Text.Trim();
        var typedGroup = newGroup.Text.Trim();
        if (typedGroup.Length > 0)
        {
            p.Group = typedGroup;
            State.AddGroup(typedGroup);
        }
        else
        {
            p.Group = groupCombo.SelectedIndex > 0 ? groups[groupCombo.SelectedIndex - 1] : "";
        }
        if (aiProfileCombo.SelectedIndex == 0)
            p.AIProfileName = "";
        else if (aiProfileCombo.SelectedIndex > 0)
            p.AIProfileName = State.AIProfiles[aiProfileCombo.SelectedIndex - 1].Name;
        p.AIExcludePatterns = aiExcludeBox.Text ?? "";
        _ = zh;

        if (repo != null && string.Equals(repo.Root, p.Root, StringComparison.OrdinalIgnoreCase))
        {
            RepoName.Text = p.Name;
            RepoAvatar.Content = GitXPalette.CreateRepoAvatar(p.Name, 36);
        }
        DrawTabs();
        RenderSidebar();
        if (topMode == "dashboard") RenderDashboard();
        Save();
    }

    private async Task Library()
    {
        var dark = IsDark;
        var query = new TextBox { PlaceholderText = T("搜索仓库、分组、路径", "Search repositories, groups and paths"), CornerRadius = new CornerRadius(8) };
        var list = new ListView { Height = 300, MinWidth = 420 };
        void FilterLibrary()
        {
            list.Items.Clear();
            var q = query.Text.Trim();
            foreach (var p in State.Projects.OrderByDescending(x => x.Pinned).ThenBy(x => x.Group).ThenBy(x => x.Name))
            {
                repoSummaries.TryGetValue(p.Root, out var s);
                var branch = s is { Available: true } ? s.Branch : "";
                if (q.Length > 0
                    && !p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !p.Group.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !p.Root.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !branch.Contains(q, StringComparison.OrdinalIgnoreCase))
                    continue;

                var row = new Grid { ColumnSpacing = 9 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(GitXPalette.CreateRepoAvatar(p.Name, 24));
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                titleLine.Children.Add(new TextBlock
                {
                    Text = (p.Pinned ? "◆ " : "") + p.Name,
                    FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GitXPalette.TextPrimary(dark),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (p.Group.Length > 0)
                    titleLine.Children.Add(GitXPalette.CreatePillBadge(p.Group,
                        GitXPalette.AccentBrush(dark).Color, GitXPalette.AccentSoftBrush(dark).Color, 9.5));
                if (branch.Length > 0)
                    titleLine.Children.Add(GitXPalette.CreatePillBadge(branch,
                        GitXPalette.TextSecondary(dark).Color, GitXPalette.PillBrush(dark).Color, 9.5));
                info.Children.Add(titleLine);
                info.Children.Add(new TextBlock
                {
                    Text = p.Root, FontSize = 11,
                    Foreground = GitXPalette.TextSecondary(dark),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(info, 1);
                row.Children.Add(info);

                list.Items.Add(new ListViewItem
                {
                    Content = row, Tag = p,
                    Padding = new Thickness(8, 6, 8, 6),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                });
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        query.TextChanged += (_, _) => FilterLibrary();
        FilterLibrary();
        if (await Ask(T("快速切换仓库", "Quick switcher"), Form(query, list), T("打开", "Open"))
            && list.SelectedItem is ListViewItem { Tag: Project p }) await Switch(p.Root);
    }

    private void StopWatching()
    {
        debounce.Stop();
        workspaceRefresh?.Cancel();
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
    }

    private void QueueRefresh() => QueueRefresh(indexOnly: false);

    private void QueueRefresh(bool indexOnly)
    {
        if (lifetime.IsCancellationRequested || !State.AutoRefresh) return;
        // A working-tree event or activation always wins over an index-only notification.
        indexOnlyRefresh = indexOnly && (!debounce.IsEnabled || indexOnlyRefresh);
        debounce.Stop();
        debounce.Start();
    }

    // Either the foreground command or the cancelled read can finish first.
    private void ResumeManualRefresh()
    {
        if (refreshQueue.TakePending(repo, busy || stageTask != null)) _ = RefreshWorkspace();
    }

    private async Task RefreshWorkspace(bool manual = true, bool indexOnly = false)
    {
        if (repo == null || topMode != "workspace" || lifetime.IsCancellationRequested) return;
        if (!refreshQueue.TryStart(repo, manual, busy || stageTask != null)) return;
        if (manual) debounce.Stop();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        workspaceRefresh = request;
        var owner = repo;
        try
        {
            // An index notification can arrive after our own write has been read back.
            // Check the actual status without discarding concurrent external updates.
            Snapshot? status = null;
            if (indexOnly)
            {
                checkingIndex = true;
                try { status = await owner.Status(request.Token); }
                finally { checkingIndex = false; }
                request.Token.ThrowIfCancellationRequested();
                if (repo != owner || WorkspaceRefresh.SameStatus(snapshot, status)) return;
            }
            await Load(owner, request.Token, status);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) Notice.Text = ex.Message; }
        finally
        {
            workspaceRefresh = null;
            refreshQueue.Finish();
            ResumeManualRefresh();
        }
    }

    private async Task Watch(Repository candidate)
    {
        StopWatching();
        if (!State.AutoRefresh) return;
        try
        {
            var queue = DispatcherQueue;
            var paths = await candidate.WatchPaths(lifetime.Token);
            var gitDirs = paths.Select(p => p == candidate.Root ? Path.Combine(p, ".git") : p)
                .Where(Directory.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var indexes = gitDirs.Select(dir => Path.Combine(dir, "index")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                var watcher = new FileSystemWatcher(path) { IncludeSubdirectories = true };
                watchers.Add(watcher);
                void Changed(object sender, FileSystemEventArgs args)
                {
                    // A checkbox write reads the index back. Windows also reports the parent
                    // directory's timestamp when Git replaces index.lock with index.
                    bool indexOnly = indexes.Contains(args.FullPath);
                    if (indexOnly && writingIndex) return;
                    if (args.ChangeType == WatcherChangeTypes.Changed && gitDirs.Contains(args.FullPath)) return;
                    var file = args.FullPath.Replace('\\', '/');
                    if (file.EndsWith(".lock") || file.Contains("/.git/objects/") || file.Contains("/.git/logs/")
                        || file.EndsWith("/.git/objects") || file.EndsWith("/.git/logs")) return;
                    queue.TryEnqueue(() => QueueRefresh(indexOnly));
                }
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Changed += Changed;
                watcher.Renamed += Changed;
                watcher.Error += (_, _) => queue.TryEnqueue(QueueRefresh);
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception ex) { Notice.Text = T("自动刷新不可用。", "Auto-refresh unavailable. ") + ex.Message; }
    }
}
