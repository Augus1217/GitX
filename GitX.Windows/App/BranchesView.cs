using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Windows.UI;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private readonly HashSet<string> collapsedBranchSections = new(StringComparer.OrdinalIgnoreCase) { "remotes", "tags" };
    private bool groupBranchesByDirectory = true;
    private readonly Dictionary<string, bool> branchFolderExpansion = new(StringComparer.Ordinal);

    private Button BuildBranchGroupingButton(Action onToggle)
    {
        var dark = IsDark;
        var hint = groupBranchesByDirectory
            ? T("平铺显示分支", "Show flat branch list")
            : T("按目录分组", "Group branches by directory");
        var btn = new Button
        {
            Content = new FontIcon
            {
                Glyph = groupBranchesByDirectory ? "\uE8B7" : "\uE8FD",
                FontSize = 11,
                Foreground = GitXPalette.TextSecondary(dark)
            },
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(7),
            Background = GitXPalette.PillBrush(dark),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(btn, hint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, hint);
        btn.Click += (_, _) => onToggle();
        return btn;
    }

    private Button BuildBranchFolderRow(BranchTreeRow row, bool highlighted, Action onToggle, Thickness? padding = null)
    {
        var dark = IsDark;
        var folder = row.Folder!;
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new FontIcon
        {
            Glyph = folder.Expanded ? "\uE70D" : "\uE76C",
            FontSize = 9,
            Foreground = GitXPalette.TextSecondary(dark),
            Width = 10,
            VerticalAlignment = VerticalAlignment.Center
        });
        content.Children.Add(new FontIcon
        {
            Glyph = folder.Expanded ? "\uE838" : "\uE8B7",
            FontSize = 11.5,
            Foreground = folder.ContainsCurrent
                ? GitXPalette.GetBrush(Color.FromArgb(255, 0x10, 0xB9, 0x81))
                : GitXPalette.TextSecondary(dark),
            VerticalAlignment = VerticalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = row.Title,
            FontSize = UI.Body(12),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GitXPalette.TextPrimary(dark),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = folder.Count.ToString(),
            FontSize = UI.Detail(10.5),
            Foreground = GitXPalette.TextSecondary(dark),
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = padding ?? new Thickness(8, Math.Max(2, UI.Row(4)), 8, Math.Max(2, UI.Row(4))),
            Margin = new Thickness(Math.Min(row.Depth, 6) * 13, 0, 0, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(highlighted ? 1 : 0),
            BorderBrush = highlighted ? GitXPalette.BorderBrush(dark) : null,
            Background = highlighted ? GitXPalette.PillBrush(dark) : GitXPalette.TransparentBrush
        };
        ToolTipService.SetToolTip(btn, row.DisplayPath);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(
            btn, folder.Expanded ? T("已展开", "Expanded") : T("已折叠", "Collapsed"));
        btn.Click += (_, _) => onToggle();
        return btn;
    }

    private void ToggleBranchFolder(string folderPath)
    {
        var currentVal = branchFolderExpansion.TryGetValue(folderPath, out var saved) && saved;
        branchFolderExpansion[folderPath] = !currentVal;
        if (repo != null && branchSnapshot != null && branchDrawerVisible)
            DrawBranchDrawer(repo, branchSnapshot);
        if (workspaceTab == "branches")
            DrawBranchesView();
    }

    private void ToggleBranchGrouping()
    {
        groupBranchesByDirectory = !groupBranchesByDirectory;
        if (repo != null && branchSnapshot != null && branchDrawerVisible)
            DrawBranchDrawer(repo, branchSnapshot);
        if (workspaceTab == "branches")
            DrawBranchesView();
    }

    private async Task ActivateRemote(string label)
    {
        var current = repo!;
        var catalog = await current.Branches(lifetime.Token);
        var source = catalog.Tracking.FirstOrDefault(b => b.Label == label);
        if (source == null) throw new InvalidOperationException(T("分支已失效，请刷新。", "Branch unavailable. Refresh and retry."));
        var local = catalog.AutomaticLocal(source);
        if (local == null) await NewBranchDialog(remoteLabel: label);
        else if (local.Current) Notice.Text = T($"已在跟踪分支 {local.Name}", $"Already on {local.Name}");
        else await ActivateLocal(local.Name);
    }

    private async Task DeleteLocalBranchAsync(Repository currentRepo, string name)
    {
        try
        {
            await currentRepo.DeleteBranchAsync(name, force: false, lifetime.Token);
            await Load(currentRepo);
            return;
        }
        catch (UnmergedBranchDeleteException) { }

        var dark = IsDark;
        var dialog = new ContentDialog
        {
            PrimaryButtonText = T("强制删除", "Force Delete"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        ConfigureSheetDialog(dialog, 460);

        var body = new StackPanel { Spacing = 12, MinWidth = 400 };
        body.Children.Add(SheetHeader(
            T("分支尚未完全合并", "Branch Not Fully Merged"),
            name,
            "\uE74D",
            Color.FromArgb(255, 0xEF, 0x44, 0x44)));
        body.Children.Add(new TextBlock
        {
            Text = T(
                $"强制删除本地分支「{name}」可能导致未合并的提交丢失。远程分支不受影响。",
                $"If you force delete the local branch “{name}”, you may lose unmerged commits. Remote branches are unaffected."),
            FontSize = 12.5,
            Foreground = GitXPalette.TextPrimary(dark),
            TextWrapping = TextWrapping.Wrap
        });
        dialog.Content = body;

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await RunGit(() => currentRepo.DeleteBranchAsync(name, force: true, lifetime.Token));
    }

    private async Task ActivateLocal(string name)
    {
        var current = repo!;
        var trees = await current.Worktrees(lifetime.Token);
        var occupied = trees.FirstOrDefault(t => t.Occupies(name));
        if (occupied != null) await Switch(occupied.Path);
        else await RunWithDetachedHeadGuardAsync(name, "refs/heads/" + name, () => RunGit(() => current.Action("switch", name)));
    }

    private void PopulateLocalBranchMenu(MenuFlyout m, Repository currentRepo, string name, bool current, Worktree[] trees)
    {
        var occupiedTree = trees.FirstOrDefault(t => t.Occupies(name));
        if (!current)
        {
            if (occupiedTree != null)
                Entry(m, T("跳转到工作树", "Jump to Worktree"), () => Switch(occupiedTree.Path));
            else
                Entry(m, T("切换到此分支", "Switch to branch"), () => ActivateLocal(name));
        }
        Entry(m, T("基于此分支新建工作树…", "New Worktree from Branch…"), () => NewTree(name));
        if (!current)
        {
            Entry(m, T("合并到当前分支", "Merge into current"), () => RunGit(() => currentRepo.Action("merge", name)));
            Entry(m, T("变基当前分支到此分支", "Rebase current onto this"), () => RebaseOntoBranchAsync(name));
            Entry(m, T("交互式变基到此分支…", "Interactive rebase onto this…"), () => OpenInteractiveRebaseDialog(name, name));
        }
        var compareSub = new MenuFlyoutSubItem { Text = T("版本对比", "Compare") };
        void AddCompareItem(string title, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = title };
            item.Click += async (_, _) => await Execute(action);
            compareSub.Items.Add(item);
        }
        AddCompareItem(T("与当前工作区对比", "Compare vs working tree"), () =>
            ShowCompareResult(new CompareEndpoint("branch", name, name),
                CompareEndpoint.WorkingTree(T("当前工作区", "Working tree")), false));
        if (!current)
        {
            var currentBranch = snapshot?.Branch ?? "HEAD";
            AddCompareItem(T("与当前分支对比 (A...B)", "Compare with current (A...B)"), () =>
                ShowCompareResult(new CompareEndpoint("branch", currentBranch, currentBranch),
                    new CompareEndpoint("branch", name, name), true));
            AddCompareItem(T("与当前分支直接对比 (A..B)", "Direct compare with current (A..B)"), () =>
                ShowCompareResult(new CompareEndpoint("branch", currentBranch, currentBranch),
                    new CompareEndpoint("branch", name, name), false));
        }
        m.Items.Add(compareSub);
        Entry(m, T("复制分支名", "Copy Branch Name"), () =>
        {
            CopyTextToClipboard(name);
            return Task.CompletedTask;
        });
        if (!current)
        {
            m.Items.Add(new MenuFlyoutSeparator());
            Entry(m, T("删除分支", "Delete branch"), () => DeleteLocalBranchAsync(currentRepo, name));
        }
    }

    private void PopulateWorktreeMenu(MenuFlyout m, Repository currentRepo, Worktree tree, bool current)
    {
        if (!current)
            Entry(m, T("在当前窗口打开", "Open in Current Window"), () => Switch(tree.Path));
        Entry(m, T("在新窗口打开", "Open in New Window"), () => NewWindow(tree.Path));
        m.Items.Add(new MenuFlyoutSeparator());
        Entry(m, T("在资源管理器中打开", "Show in Explorer"), () => { OpenInExplorer(tree.Path, false); return Task.CompletedTask; });
        AddExternalAppMenuItems(m, tree.Path);
        Entry(m, T("复制路径", "Copy Path"), () =>
        {
            CopyTextToClipboard(tree.Path);
            return Task.CompletedTask;
        });
        if (!tree.Main)
        {
            m.Items.Add(new MenuFlyoutSeparator());
            Entry(m, tree.Locked ? T("解锁工作树", "Unlock Worktree") : T("锁定工作树…", "Lock Worktree…"),
                () => RunGit(() => currentRepo.ManageTree(tree, tree.Locked ? "unlock" : "lock")));
            Entry(m, T("移除工作树…", "Remove Worktree…"), async () =>
            {
                if (await Ask(T("确认移除整个工作树目录？", "Remove the worktree directory?"), Note(tree.Path)))
                    await RunGit(() => currentRepo.ManageTree(tree, "remove"));
            });
        }
    }

    private void PopulateRemoteMenu(MenuFlyout menu, string label)
    {
        Entry(menu, T("切换或跟踪", "Switch or track"), () => ActivateRemote(label));
        Entry(menu, T("基于远程分支新建并跟踪…", "New tracking branch…"), () => NewBranchDialog(remoteLabel: label));
        Entry(menu, T("检出远程分支（分离 HEAD）", "Checkout remote (detached HEAD)"),
            () => RunWithDetachedHeadGuardAsync(label, "refs/remotes/" + label, () => RunGit(() => repo!.Action("detach", label))));
        Entry(menu, T("与当前分支对比", "Compare with current"), () =>
            ShowCompareResult(new CompareEndpoint("branch", snapshot?.Branch ?? "HEAD", snapshot?.Branch ?? "HEAD"),
                new CompareEndpoint("remote", label, label), true));
    }

    private BranchSnapshot? branchSnapshot;
    private int branchRequest;

    private async Task<BranchSnapshot?> RefreshBranchViews()
    {
        var (data, error) = await RefreshBranchViews(null);
        if (error != null) Notice.Text = error;
        return data;
    }

    private async Task<(BranchSnapshot? Data, string? Error)> RefreshBranchViews(CancellationToken? refreshToken)
    {
        var currentRepo = repo;
        if (currentRepo == null || (!branchDrawerVisible && workspaceTab != "branches")) return default;
        var token = refreshToken ?? lifetime.Token;
        if (token.IsCancellationRequested) return default;
        int request = ++branchRequest;
        bool IsCurrent() => !token.IsCancellationRequested && repo == currentRepo
            && request == branchRequest && topMode == "workspace";
        BranchSnapshot data;
        try
        {
            data = await currentRepo.ReadBranchSnapshot(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return default; }
        catch (Exception ex)
        {
            return IsCurrent() ? (null, ex.Message) : default;
        }
        if (!IsCurrent()) return default;
        bool unchanged = refreshToken.HasValue && data.HasSameContent(branchSnapshot);
        BranchTree.RevealCurrentBranch(branchFolderExpansion, cachedBranchCatalog, data.Catalog);
        cachedBranchCatalog = data.Catalog;
        cachedWorktrees = data.Trees;
        branchSnapshot = data;
        // Replace each panel synchronously, only after all reads have succeeded.
        if (branchDrawerVisible && (!unchanged || BranchDrawerHost.Children.Count == 0))
            DrawBranchDrawer(currentRepo, data);
        if (workspaceTab == "branches" && (!unchanged || BranchesHost.Children.Count == 0))
            DrawBranchesView();
        return (data, null);
    }

    private void DrawBranchDrawer(Repository currentRepo, BranchSnapshot data)
    {
        var dark = IsDark;
        var (catalog, tags, stashes, trees) = data;
        var locals = catalog.Local;
        var remotes = catalog.Tracking;
        var visibleLocals = BranchMergeFilter.VisibleLocalBranches(locals, trees, mergeByBranch, State.MergeDisplay, revealHiddenMergedBranches);
        BranchDrawerHost.Children.Clear();

        void Section(string key, string title, string glyph, Color tint, int count, Action<StackPanel> populate, Func<Task>? plusAction = null, UIElement? extraAction = null)
        {
            bool collapsed = collapsedBranchSections.Contains(key);
            var chevron = new FontIcon
            {
                Glyph = collapsed ? "\uE76C" : "\uE70D", FontSize = 9,
                Foreground = GitXPalette.TextSecondary(dark), VerticalAlignment = VerticalAlignment.Center
            };
            var icon = new FontIcon
            {
                Glyph = glyph, FontSize = 11.5,
                Foreground = GitXPalette.GetBrush(tint), VerticalAlignment = VerticalAlignment.Center
            };
            var headRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            headRow.Children.Add(chevron);
            headRow.Children.Add(icon);
            headRow.Children.Add(new TextBlock
            {
                Text = title, FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = GitXPalette.TextPrimary(dark), VerticalAlignment = VerticalAlignment.Center
            });
            headRow.Children.Add(new Border
            {
                Background = GitXPalette.PillBrush(dark), CornerRadius = new CornerRadius(7),
                Padding = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = count.ToString(), FontSize = 10, Foreground = GitXPalette.TextSecondary(dark) }
            });

            var itemsPanel = new StackPanel
            {
                Spacing = 2,
                Margin = new Thickness(4, 2, 0, 4),
                Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible
            };
            if (!collapsed) populate(itemsPanel);

            var toggleBtn = new Button
            {
                Content = headRow, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(4, 4, 4, 4), CornerRadius = new CornerRadius(7),
                Background = GitXPalette.TransparentBrush, BorderThickness = new Thickness(0)
            };
            toggleBtn.Click += (_, _) =>
            {
                if (!collapsedBranchSections.Add(key)) collapsedBranchSections.Remove(key);
                bool nowCollapsed = collapsedBranchSections.Contains(key);
                if (nowCollapsed)
                {
                    itemsPanel.Visibility = Visibility.Collapsed;
                    itemsPanel.Children.Clear();
                    ScheduleMemoryTrim();
                }
                else
                {
                    if (itemsPanel.Children.Count == 0) populate(itemsPanel);
                    itemsPanel.Visibility = Visibility.Visible;
                }
                chevron.Glyph = nowCollapsed ? "\uE76C" : "\uE70D";
            };

            var head = new Grid { ColumnSpacing = 4 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(toggleBtn);
            if (extraAction is FrameworkElement extraFe)
            {
                Grid.SetColumn(extraFe, 1);
                head.Children.Add(extraFe);
            }
            if (plusAction != null)
            {
                var plus = new Button
                {
                    Content = "+", Padding = new Thickness(6, 0, 6, 1), FontSize = 12,
                    Background = GitXPalette.PillBrush(dark), BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center
                };
                plus.Click += async (_, _) => await Execute(plusAction);
                Grid.SetColumn(plus, 2);
                head.Children.Add(plus);
            }
            BranchDrawerHost.Children.Add(head);
            BranchDrawerHost.Children.Add(itemsPanel);
        }

        Button DrawerItem(string text, bool active, Func<Task> action, Color? dot = null, Action<MenuFlyout>? buildMenu = null, bool doubleTap = false, FrameworkElement? trailing = null, int depth = 0, string? tooltip = null)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (dot != null)
                row.Children.Add(new Border
                {
                    Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 3, 0),
                    Background = GitXPalette.GetBrush(dot.Value), VerticalAlignment = VerticalAlignment.Center
                });
            var label = new TextBlock
            {
                Text = text, FontSize = UI.Body(12),
                FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = active ? GitXPalette.ChangeBrush('A', dark) : GitXPalette.TextPrimary(dark),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            if (trailing != null)
            {
                Grid.SetColumn(trailing, 2);
                row.Children.Add(trailing);
            }
            var btn = new Button
            {
                Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, Math.Max(2, UI.Row(4)), 8, Math.Max(2, UI.Row(4))),
                Margin = new Thickness(Math.Min(depth, 6) * 13, 0, 0, 0),
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(0),
                Background = active ? GitXPalette.ChangeSoftBrush('A', dark) : GitXPalette.TransparentBrush,
                ContextFlyout = buildMenu != null ? LazyMenu(buildMenu) : null
            };
            var tipText = tooltip ?? text;
            if (doubleTap)
            {
                btn.IsDoubleTapEnabled = true;
                btn.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(async (_, e) =>
                {
                    e.Handled = true;
                    await Execute(action);
                }), true);
                btn.KeyDown += async (_, e) =>
                {
                    if (e.Key != Windows.System.VirtualKey.Enter) return;
                    e.Handled = true;
                    await Execute(action);
                };
                ToolTipService.SetToolTip(btn, T($"双击切换或跟踪 {tipText}", $"Double-click to switch or track {tipText}"));
            }
            else
            {
                ToolTipService.SetToolTip(btn, tipText);
                btn.Click += async (_, _) => await Execute(action);
            }
            return btn;
        }

        Section("local", T("本地分支", "Local"), "\uE8B7", GitXPalette.ChangeColor('A', dark), visibleLocals.Length, panel =>
        {
            var localRows = BranchTree.BuildRows(visibleLocals, branchFolderExpansion, groupBranchesByDirectory);
            foreach (var treeRow in localRows.Take(300))
            {
                if (treeRow.Folder is { } folder)
                {
                    var folderPath = folder.Path;
                    panel.Children.Add(BuildBranchFolderRow(treeRow, highlighted: false, () =>
                    {
                        branchFolderExpansion[folderPath] = !folder.Expanded;
                        DrawBranchDrawer(currentRepo, data);
                        if (workspaceTab == "branches") DrawBranchesView();
                    }));
                    continue;
                }
                var b = treeRow.Branch!;
                bool current = b.Current;
                var name = b.Name;
                var occupied = !current && trees.Any(t => t.Occupies(name));
                FrameworkElement? mergeBadge = State.MergeDisplay.Enabled && BranchMergeFilter.InfoForBranch(b, mergeByBranch) is { } info
                    ? BuildMergeBadge(info, MergeBadgeStyle.Compact, name)
                    : null;
                FrameworkElement? trailing = mergeBadge;
                if (occupied)
                {
                    var wtIcon = new FontIcon
                    {
                        Glyph = "\uE8DA", FontSize = 10.5,
                        Foreground = GitXPalette.AccentBrush(dark),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    ToolTipService.SetToolTip(wtIcon, T("已关联工作树", "Checked out in a worktree"));
                    if (mergeBadge != null)
                    {
                        var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                        pair.Children.Add(mergeBadge);
                        pair.Children.Add(wtIcon);
                        trailing = pair;
                    }
                    else trailing = wtIcon;
                }
                panel.Children.Add(DrawerItem(treeRow.Title, current, () =>
                    current ? Task.CompletedTask : ActivateLocal(name),
                    current ? GitXPalette.ChangeColor('A', dark) : null,
                    m => PopulateLocalBranchMenu(m, currentRepo, name, current, trees),
                    trailing: trailing, depth: treeRow.Depth, tooltip: name));
            }
        }, () => CreateRef(T("新建分支", "New branch"), "create"), BuildBranchGroupingButton(ToggleBranchGrouping));

        Section("worktrees", T("工作树", "Worktrees"), "\uE8DA", GitXPalette.AccentBrush(dark).Color, trees.Length, panel =>
        {
            foreach (var t in trees)
            {
                bool current = string.Equals(t.Path, currentRepo.Root, StringComparison.OrdinalIgnoreCase);
                var label = (t.Locked ? "🔒 " : "") + t.Branch;
                var tree = t;
                panel.Children.Add(DrawerItem(label, current, () => Switch(tree.Path),
                    GitXPalette.AccentBrush(dark).Color,
                    m => PopulateWorktreeMenu(m, currentRepo, tree, current),
                    tooltip: tree.Path));
            }
        }, NewTree);

        Section("stashes", T("已贮藏", "Stashes"), "\uE7B8", Color.FromArgb(255, 0x8A, 0x63, 0xF2), stashes.Length, panel =>
        {
            if (stashes.Length == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = T("暂无贮藏", "No stashes"), FontSize = 11,
                    Foreground = GitXPalette.TextSecondary(dark), Margin = new Thickness(8, 0, 0, 2)
                });
                return;
            }
            foreach (var s in stashes.Take(200))
            {
                var stash = s;
                panel.Children.Add(DrawerItem(stash, false, () => RunGit(() => currentRepo.Action("apply", stash)), null, m =>
                {
                    Entry(m, T("应用贮藏 (Apply)", "Apply"), () => RunGit(() => currentRepo.Action("apply", stash)));
                    Entry(m, T("弹出贮藏 (Pop)", "Pop"), () => RunGit(() => currentRepo.Action("pop", stash)));
                    m.Items.Add(new MenuFlyoutSeparator());
                    Entry(m, T("丢弃贮藏 (Drop)", "Drop"), () => RunGit(() => currentRepo.Action("drop", stash)));
                }));
            }
        }, () => CreateRef(T("贮藏全部（含未跟踪）", "Stash all including untracked"), "stash"));

        Section("remotes", T("远程分支", "Remotes"), "\uE753", Color.FromArgb(255, 0x06, 0xB6, 0xD4), remotes.Length, panel =>
        {
            var remoteRows = BranchTree.BuildRows(remotes, branchFolderExpansion, groupBranchesByDirectory);
            foreach (var treeRow in remoteRows.Take(300))
            {
                if (treeRow.Folder is { } folder)
                {
                    var folderPath = folder.Path;
                    panel.Children.Add(BuildBranchFolderRow(treeRow, highlighted: false, () =>
                    {
                        branchFolderExpansion[folderPath] = !folder.Expanded;
                        DrawBranchDrawer(currentRepo, data);
                        if (workspaceTab == "branches") DrawBranchesView();
                    }));
                    continue;
                }
                var r = treeRow.Branch!;
                var remoteRef = r.Label;
                FrameworkElement? mergeBadge = State.MergeDisplay.Enabled && BranchMergeFilter.InfoForBranch(r, mergeByBranch) is { } info
                    ? BuildMergeBadge(info, MergeBadgeStyle.Compact)
                    : null;
                panel.Children.Add(DrawerItem(treeRow.Title, false, () => ActivateRemote(remoteRef), null,
                    m => PopulateRemoteMenu(m, remoteRef), doubleTap: true, trailing: mergeBadge, depth: treeRow.Depth, tooltip: remoteRef));
            }
        });

        Section("tags", T("标签", "Tags"), "\uE8EC", Color.FromArgb(255, 0xF5, 0x9E, 0x0B), tags.Length, panel =>
        {
            if (tags.Length == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = T("暂无标签", "No tags"), FontSize = 11,
                    Foreground = GitXPalette.TextSecondary(dark), Margin = new Thickness(8, 0, 0, 2)
                });
                return;
            }
            foreach (var tag in tags.Take(200))
            {
                var tagName = tag;
                panel.Children.Add(DrawerItem(tagName, false, () => OpenComparePicker(), null, m =>
                {
                    Entry(m, T("推送至 origin", "Push to origin"), () => RunGit(() => currentRepo.Action("publish", tagName)));
                    Entry(m, T("与当前工作区对比", "Compare vs working tree"), () =>
                        ShowCompareResult(new CompareEndpoint("tag", tagName, tagName),
                            CompareEndpoint.WorkingTree(T("当前工作区", "Working tree")), false));
                    m.Items.Add(new MenuFlyoutSeparator());
                    Entry(m, T("删除本地标签", "Delete local tag"), () => RunGit(() => currentRepo.Action("untag", tagName)));
                }));
            }
        }, () => CreateRef(T("新建标签", "New tag"), "tag"));
    }

    private void DrawBranchesView()
    {
        if (repo == null || branchSnapshot == null || topMode != "workspace" || workspaceTab != "branches") return;
        var (catalog, tags, stashes, trees) = branchSnapshot;
        BranchesHost.Children.Clear();
        var dark = IsDark;
        var locals = catalog.Local;
        var remotes = catalog.Tracking;
        var visibleLocals = BranchMergeFilter.VisibleLocalBranches(locals, trees, mergeByBranch, State.MergeDisplay, revealHiddenMergedBranches);

        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var segBorder = new Border { Background = GitXPalette.PillBrush(dark), CornerRadius = new CornerRadius(10), Padding = new Thickness(3) };
        var seg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        void AddSeg(string key, string label)
        {
            bool active = branchSubTab == key;
            var b = new Button
            {
                Content = label, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12, BorderThickness = new Thickness(0),
                Background = active ? GitXPalette.CardBrush(dark) : GitXPalette.TransparentBrush,
                Foreground = active ? GitXPalette.TextPrimary(dark) : GitXPalette.TextSecondary(dark)
            };
            b.Click += (_, _) => { branchSubTab = key; DrawBranchesView(); };
            seg.Children.Add(b);
        }
        AddSeg("local", T($"分支 ({visibleLocals.Length})", $"Branches ({visibleLocals.Length})"));
        AddSeg("stash", T($"贮藏 ({stashes.Length})", $"Stashes ({stashes.Length})"));
        AddSeg("tag", T($"标签 ({tags.Length})", $"Tags ({tags.Length})"));
        AddSeg("worktree", T($"工作树 ({trees.Length})", $"Worktrees ({trees.Length})"));
        AddSeg("remote", T($"远端 ({remotes.Length})", $"Remotes ({remotes.Length})"));
        segBorder.Child = seg;
        topBar.Children.Add(segBorder);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (branchSubTab is "local" or "remote")
            rightActions.Children.Add(BuildBranchGroupingButton(ToggleBranchGrouping));
        var compareBtn = new Button { Content = T("对比分支", "Compare"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), FontSize = 12 };
        compareBtn.Click += async (_, _) => await Execute(OpenComparePicker);
        var createBtn = new Button
        {
            Content = branchSubTab == "stash" ? T("+ 新建贮藏", "+ New stash")
                : branchSubTab == "tag" ? T("+ 新建标签", "+ New tag")
                : branchSubTab == "worktree" ? T("+ 新建工作树", "+ New worktree")
                : T("+ 新建分支", "+ New branch"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 5), FontSize = 12
        };
        createBtn.Click += async (_, _) => await Execute(() => branchSubTab switch
        {
            "stash" => CreateRef(T("贮藏全部（含未跟踪）", "Stash all"), "stash"),
            "tag" => CreateRef(T("新建标签", "New tag"), "tag"),
            "worktree" => NewTree(),
            _ => CreateRef(T("新建分支", "New branch"), "create")
        });
        rightActions.Children.Add(compareBtn);
        rightActions.Children.Add(createBtn);
        Grid.SetColumn(rightActions, 2);
        topBar.Children.Add(rightActions);
        BranchesHost.Children.Add(topBar);

        var card = new Border
        {
            Background = GitXPalette.CardBrush(dark), BorderBrush = GitXPalette.CardBorderBrush(dark),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(14)
        };
        AttachCardShadow(card, 14f);
        var listPanel = new StackPanel { Spacing = Math.Max(2, UI.Row(8)) };

        StackPanel AddRow(string title, string subtitle, string? badge, FrameworkElement? extraBadge, int depth = 0, string? tooltip = null, params (string Label, Func<Task> Action, bool Danger)[] actions)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, Math.Max(4, UI.Row(10)), 12, Math.Max(4, UI.Row(10))) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { Spacing = UI.DetailGap(2) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var titleText = new TextBlock { Text = title, FontSize = UI.Body(13), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = GitXPalette.TextPrimary(dark), TextTrimming = TextTrimming.CharacterEllipsis };
            if (!string.IsNullOrEmpty(tooltip)) ToolTipService.SetToolTip(titleText, tooltip);
            titleRow.Children.Add(titleText);
            if (badge != null)
                titleRow.Children.Add(GitXPalette.CreatePillBadge(badge, GitXPalette.ChangeColor('A', dark), GitXPalette.ChangeSoftBrush('A', dark).Color, 10.5));
            if (extraBadge != null)
                titleRow.Children.Add(extraBadge);
            info.Children.Add(titleRow);
            if (subtitle.Length > 0)
                info.Children.Add(new TextBlock { Text = subtitle, FontSize = UI.Detail(11.5), Foreground = GitXPalette.TextSecondary(dark), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(info);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (lbl, act, danger) in actions)
            {
                var b = new Button
                {
                    Content = lbl, CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5,
                    Foreground = danger ? GitXPalette.GetBrush(Color.FromArgb(255, 0xEF, 0x44, 0x44)) : GitXPalette.TextPrimary(dark),
                    Background = danger ? GitXPalette.ChangeSoftBrush('U', dark) : GitXPalette.PillBrush(dark),
                    BorderThickness = new Thickness(0)
                };
                b.Click += async (_, _) => await Execute(act);
                btns.Children.Add(b);
            }
            Grid.SetColumn(btns, 1);
            row.Children.Add(btns);

            listPanel.Children.Add(new Border
            {
                Background = GitXPalette.PillBrush(dark),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(Math.Min(depth, 6) * 13, 0, 0, 0),
                Child = row
            });
            return info;
        }

        switch (branchSubTab)
        {
            case "local":
                if (State.MergeDisplay.Enabled)
                {
                    var mergeHeader = new Grid { ColumnSpacing = 10, Margin = new Thickness(2, 0, 2, 4) };
                    mergeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    mergeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    mergeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    mergeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    mergeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    mergeHeader.Children.Add(new TextBlock
                    {
                        Text = T($"本地分支 ({visibleLocals.Length})", $"Local Branches ({visibleLocals.Length})"),
                        FontSize = 12.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = GitXPalette.TextPrimary(dark),
                        VerticalAlignment = VerticalAlignment.Center
                    });

                    if (State.MergeDisplay.HideMerged)
                    {
                        var revealBtn = new Button
                        {
                            Content = revealHiddenMergedBranches ? T("隐藏已合并", "Hide Merged") : T("显示全部", "Show All"),
                            FontSize = 11.5,
                            Padding = new Thickness(8, 2, 8, 2),
                            CornerRadius = new CornerRadius(6),
                            Background = GitXPalette.TransparentBrush,
                            Foreground = GitXPalette.AccentBrush(dark),
                            BorderThickness = new Thickness(0),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        revealBtn.Click += (_, _) =>
                        {
                            revealHiddenMergedBranches = !revealHiddenMergedBranches;
                            RefreshMergeInsightViews();
                        };
                        Grid.SetColumn(revealBtn, 1);
                        mergeHeader.Children.Add(revealBtn);
                    }

                    if (mergeInsightsLoading)
                    {
                        var ring = new ProgressRing { IsActive = true, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
                        Grid.SetColumn(ring, 3);
                        mergeHeader.Children.Add(ring);
                    }
                    else if (mergeInsightsOffline)
                    {
                        var offlineNote = new TextBlock
                        {
                            Text = T("PR 查询失败，仅使用本地记录", "PR lookup failed · local records only"),
                            FontSize = 11,
                            Foreground = GitXPalette.TextSecondary(dark),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(offlineNote, 3);
                        mergeHeader.Children.Add(offlineNote);
                    }

                    var refreshMergeBtn = new Button
                    {
                        Content = T("刷新合并状态", "Refresh Merge Status"),
                        IsEnabled = !mergeInsightsLoading,
                        FontSize = 11.5,
                        Padding = new Thickness(10, 4, 10, 4),
                        CornerRadius = new CornerRadius(7),
                        Background = GitXPalette.PillBrush(dark),
                        BorderThickness = new Thickness(0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    refreshMergeBtn.Click += async (_, _) =>
                    {
                        if (repo != null) await LoadMergeInsightsAsync(repo, forceRefresh: true);
                    };
                    Grid.SetColumn(refreshMergeBtn, 4);
                    mergeHeader.Children.Add(refreshMergeBtn);

                    listPanel.Children.Add(mergeHeader);
                }

                var localRows = BranchTree.BuildRows(visibleLocals, branchFolderExpansion, groupBranchesByDirectory);
                foreach (var treeRow in localRows)
                {
                    if (treeRow.Folder is { } folder)
                    {
                        var folderPath = folder.Path;
                        listPanel.Children.Add(BuildBranchFolderRow(treeRow, highlighted: false, () =>
                        {
                            branchFolderExpansion[folderPath] = !folder.Expanded;
                            DrawBranchesView();
                            if (branchDrawerVisible && repo != null && branchSnapshot != null)
                                DrawBranchDrawer(repo, branchSnapshot);
                        }, padding: new Thickness(10, Math.Max(4, UI.Row(7)), 10, Math.Max(4, UI.Row(7)))));
                        continue;
                    }
                    var local = treeRow.Branch!;
                    var b = local.Name;
                    var upstream = local.UpstreamLabel;
                    var subtitle = upstream == null ? T("未设置上游", "No upstream") : $"↑ {upstream}";
                    FrameworkElement? extraBadge = State.MergeDisplay.Enabled && BranchMergeFilter.InfoForBranch(local, mergeByBranch) is { } info
                        ? BuildMergeBadge(info, MergeBadgeStyle.Branch, b)
                        : null;
                    StackPanel localInfoPanel;
                    if (local.Current)
                        localInfoPanel = AddRow(treeRow.Title, subtitle, T("当前", "Current"), extraBadge, treeRow.Depth, b);
                    else
                        localInfoPanel = AddRow(treeRow.Title, subtitle, null, extraBadge, treeRow.Depth, b,
                            (trees.Any(t => t.Occupies(b)) ? T("前往工作树", "Open worktree") : T("切换", "Switch"), () => ActivateLocal(b), false),
                            (T("合并到当前", "Merge"), () => RunGit(() => repo.Action("merge", b)), false),
                            (T("变基到此", "Rebase"), () => RebaseOntoBranchAsync(b), false),
                            (T("交互变基…", "Rebase -i…"), () => OpenInteractiveRebaseDialog(b, b), false),
                            (T("删除", "Delete"), () => DeleteLocalBranchAsync(repo, b), true));
                    localInfoPanel.Background = GitXPalette.TransparentBrush;
                    localInfoPanel.ContextFlyout = LazyMenu(m => PopulateLocalBranchMenu(m, repo, b, local.Current, trees));
                }
                break;
            case "stash":
                if (stashes.Length == 0)
                    listPanel.Children.Add(new TextBlock { Text = T("暂无贮藏记录", "No stashes"), Foreground = GitXPalette.TextSecondary(dark), Margin = new Thickness(8) });
                foreach (var s in stashes)
                    AddRow(s.Split(' ')[0], s, null, null, 0, null,
                        (T("应用", "Apply"), () => RunGit(() => repo.Action("apply", s)), false),
                        (T("弹出", "Pop"), () => RunGit(() => repo.Action("pop", s)), false),
                        (T("丢弃", "Drop"), () => RunGit(() => repo.Action("drop", s)), true));
                break;
            case "tag":
                if (tags.Length == 0)
                    listPanel.Children.Add(new TextBlock { Text = T("暂无标签", "No tags"), Foreground = GitXPalette.TextSecondary(dark), Margin = new Thickness(8) });
                foreach (var t in tags)
                    AddRow(t, T("Git 标签", "Tag"), null, null, 0, null,
                        (T("推送至 origin", "Push"), () => RunGit(() => repo.Action("publish", t)), false),
                        (T("删除", "Delete"), () => RunGit(() => repo.Action("untag", t)), true));
                break;
            case "worktree":
                foreach (var w in trees)
                {
                    var isCurrent = string.Equals(w.Path, repo.Root, StringComparison.OrdinalIgnoreCase);
                    var acts = new List<(string, Func<Task>, bool)>();
                    if (!isCurrent) acts.Add((T("打开", "Open"), () => Switch(w.Path), false));
                    if (!w.Main)
                    {
                        acts.Add((w.Locked ? T("解锁", "Unlock") : T("锁定", "Lock"),
                            () => RunGit(() => repo.ManageTree(w, w.Locked ? "unlock" : "lock")), false));
                        acts.Add((T("移除", "Remove"), async () =>
                        {
                            if (await Ask(T("确认移除工作树目录？", "Remove worktree directory?"), Note(w.Path)))
                                await RunGit(() => repo.ManageTree(w, "remove"));
                        }, true));
                    }
                    var wtInfoPanel = AddRow(w.Branch, w.Path, w.Main ? T("主工作树", "Main") : w.Locked ? T("已锁定", "Locked") : null, null, 0, null, acts.ToArray());
                    wtInfoPanel.Background = GitXPalette.TransparentBrush;
                    wtInfoPanel.ContextFlyout = LazyMenu(m => PopulateWorktreeMenu(m, repo, w, isCurrent));
                }
                break;
            case "remote":
                if (remotes.Length == 0)
                    listPanel.Children.Add(new TextBlock { Text = T("暂无远程分支", "No remote branches"), Foreground = GitXPalette.TextSecondary(dark), Margin = new Thickness(8) });
                var remoteRows = BranchTree.BuildRows(remotes, branchFolderExpansion, groupBranchesByDirectory);
                foreach (var treeRow in remoteRows)
                {
                    if (treeRow.Folder is { } folder)
                    {
                        var folderPath = folder.Path;
                        listPanel.Children.Add(BuildBranchFolderRow(treeRow, highlighted: false, () =>
                        {
                            branchFolderExpansion[folderPath] = !folder.Expanded;
                            DrawBranchesView();
                            if (branchDrawerVisible && repo != null && branchSnapshot != null)
                                DrawBranchDrawer(repo, branchSnapshot);
                        }, padding: new Thickness(10, Math.Max(4, UI.Row(7)), 10, Math.Max(4, UI.Row(7)))));
                        continue;
                    }
                    var r = treeRow.Branch!;
                    FrameworkElement? extraBadge = State.MergeDisplay.Enabled && BranchMergeFilter.InfoForBranch(r, mergeByBranch) is { } info
                        ? BuildMergeBadge(info, MergeBadgeStyle.Branch)
                        : null;
                    var infoPanel = AddRow(treeRow.Title, $"{r.Hash[..8]}  {r.Subject}", null, extraBadge, treeRow.Depth, r.Label,
                        (T("切换或跟踪", "Switch or track"), () => ActivateRemote(r.Label), false));
                    infoPanel.Background = GitXPalette.TransparentBrush;
                    infoPanel.ContextFlyout = LazyMenu(m => PopulateRemoteMenu(m, r.Label));
                    infoPanel.DoubleTapped += async (_, _) => await Execute(() => ActivateRemote(r.Label));
                }
                break;
        }
        card.Child = listPanel;
        BranchesHost.Children.Add(card);
    }
}
