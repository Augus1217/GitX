using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private Change SelectedFile => !showingHistory && selectedChange != null ? selectedChange
        : throw new InvalidOperationException(T("请先选择一个文件", "Select a file in Changes"));

    private static string ListName(string list) => list switch
    {
        "" => T("默认变更", "Default"), Project.Protected => T("不提交", "Do not commit"), _ => list
    };

    private static (string FileName, string Dir) SplitFilePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        var idx = normalized.LastIndexOf('/');
        if (idx < 0) return (normalized, "");
        return (normalized[(idx + 1)..], normalized[..idx]);
    }

    private void ChangesMenu()
    {
        var menu = Menu(T("变更", "Changes"));
        Entry(menu, T("新建更改列表…", "New changelist…"), () => CreateChangelistDialog());
        Entry(menu, T("展开全部分组", "Expand all groups"), () => SetAllChangelistsCollapsed(false));
        Entry(menu, T("折叠全部分组", "Collapse all groups"), () => SetAllChangelistsCollapsed(true));
        menu.Items.Add(new MenuFlyoutSeparator());
        Entry(menu, T("AI 生成提交说明", "AI commit message"), GenerateMessage);
        Entry(menu, T("预览 AI 发送范围与隐私规则…", "Preview AI scope & privacy…"), () => GenerateMessage(forcePreview: true));
        Entry(menu, T("移动到分组…", "Move to list…"), Assign);
        Entry(menu, T("切换不提交保护", "Toggle commit protection"), () =>
        {
            var change = SelectedFile;
            ActiveProject.Assign(change, ActiveProject.IsProtected(change) ? "" : Project.Protected);
            Save();
            Populate();
            return Task.CompletedTask;
        });
        Entry(menu, T("只提交当前组…", "Commit this list only…"), CommitList);
        Entry(menu, T("仅暂存已跟踪文件…", "Stage tracked only…"), StageTrackedAsync);
        Entry(menu, T("暂存或取消暂存代码块", "Stage or unstage hunk"), () => HunkAction(false));
        Entry(menu, T("丢弃未暂存代码块", "Discard unstaged hunk"), () => HunkAction(true));
        Entry(menu, T("回滚文件到暂存区版本", "Restore file from index"), async () =>
        {
            var c = SelectedFile;
            if (c.Staged || c.Conflict || c.Code == '?') throw new InvalidOperationException(T("请选择未暂存的已跟踪文件", "Select an unstaged tracked file"));
            if (await Ask(T("永久丢弃未暂存更改？", "Permanently discard unstaged changes?"), Note(c.Path)))
                await RunGit(() => repo!.Discard(c));
        });
        Entry(menu, T("复制文件补丁", "Copy file patch"), () => Export(false));
        Entry(menu, T("导出当前组补丁", "Export list patch"), () => Export(true));
        Entry(menu, T("在资源管理器中显示", "Show in Explorer"), () =>
        {
            OpenInExplorer(Path.Combine(repo!.Root, SelectedFile.Path), selectFile: true);
            return Task.CompletedTask;
        });
    }

    private readonly Dictionary<Change, Action<Change>> changeRows = [];

    private void SelectChange(Change change)
    {
        if (selectedChange == change) return;
        var previous = selectedChange;
        selectedChange = change;
        if (previous != null) changeRows.GetValueOrDefault(previous)?.Invoke(previous);
        changeRows.GetValueOrDefault(change)?.Invoke(change);
        ShowSelection();
    }

    private void RenderChangesList()
    {
        changeRows.Clear();
        ChangesListHost.Children.Clear();
        if (repo == null || snapshot == null)
        {
            EmptyList.Visibility = Visibility.Collapsed;
            return;
        }
        var dark = IsDark;
        var q = Filter.Text.Trim();
        var filtered = snapshot.Changes
            .Where(c => FilteredCommit.MatchesFilter(c, q, ListName(ActiveProject.GroupOf(c))))
            .ToArray();
        if (selectedChange != null)
        {
            selectedChange = filtered.FirstOrDefault(c => c == selectedChange)
                ?? filtered.FirstOrDefault(c => c.Path == selectedChange.Path && c.Staged == selectedChange.Staged)
                ?? filtered.FirstOrDefault(c => c.Path == selectedChange.Path)
                ?? filtered.FirstOrDefault();
        }
        else
        {
            selectedChange = filtered.FirstOrDefault();
        }

        if (changesViewMode == "staging")
        {
            var hasUnstaged = snapshot.Changes.Any(c => !c.Staged);
            if (filtered.Length == 0 && !hasUnstaged)
            {
                EmptyList.Visibility = Visibility.Visible;
                EmptyList.Text = q.Length > 0 ? T("没有匹配项", "No matches") : T("工作区干净", "Working tree clean");
                UpdateFilteredCommitNotice();
                return;
            }
            EmptyList.Visibility = Visibility.Collapsed;

            var conflicts = filtered.Where(c => c.Conflict).ToArray();
            var staged = filtered.Where(c => !c.Conflict && c.Staged).ToArray();
            var unstaged = filtered.Where(c => !c.Conflict && !c.Staged).ToArray();

            if (conflicts.Length > 0)
                ChangesListHost.Children.Add(BuildChangeGroupCard("__staging_conflicts__",
                    T("冲突文件", "Conflicts"), Color.FromArgb(255, 0xEF, 0x44, 0x44), conflicts,
                    isCustomList: false, isProtected: false, isStagingMode: true, null, null));

            ChangesListHost.Children.Add(BuildChangeGroupCard("__staging_staged__",
                T("已暂存的更改", "Staged Changes"), GitXPalette.ChangeColor('A', dark), staged,
                isCustomList: false, isProtected: false, isStagingMode: true,
                staged.Length > 0 ? T("全部取消", "Unstage all") : null,
                staged.Length > 0 ? StageBatchAction(false, filter: q) : null));

            MenuFlyout? stageMenu = null;
            var stageAll = hasUnstaged ? StageBatchAction(true) : null;
            if (stageAll != null)
            {
                stageMenu = LazyMenu(m =>
                {
                    if (snapshot == null) return;
                    var review = StageTracked.Evaluate(snapshot, ActiveProject, Filter.Text, c => ListName(ActiveProject.GroupOf(c)));
                    var trackedLabel = review.TotalToStageCount > 0
                        ? T($"仅暂存已跟踪文件 ({review.TotalToStageCount})…", $"Stage tracked only ({review.TotalToStageCount})…")
                        : T("仅暂存已跟踪文件…", "Stage tracked only…");
                    Entry(m, trackedLabel, StageTrackedAsync);
                    AddMenuItem(m, T("全部暂存", "Stage all"), stageAll);
                });
            }

            ChangesListHost.Children.Add(BuildChangeGroupCard("__staging_unstaged__",
                T("未暂存的更改", "Unstaged Changes"), GitXPalette.ChangeColor('M', dark), unstaged,
                isCustomList: false, isProtected: false, isStagingMode: true,
                hasUnstaged ? T("全部暂存", "Stage all") : null, stageAll, stageMenu));
            UpdateFilteredCommitNotice();
            return;
        }

        // Changelists mode
        if (q.Length > 0 && filtered.Length == 0)
        {
            EmptyList.Visibility = Visibility.Visible;
            EmptyList.Text = T("没有匹配项", "No matches");
            UpdateFilteredCommitNotice();
            return;
        }
        EmptyList.Visibility = Visibility.Collapsed;

        var orderedGroups = new List<(string Key, bool IsCustom, bool IsProtected)>();
        orderedGroups.Add(("", false, false));
        foreach (var name in ActiveProject.Lists)
            if (name != Project.Protected && name.Length > 0)
                orderedGroups.Add((name, true, false));
        if (filtered.Any(ActiveProject.IsProtected))
            orderedGroups.Add((Project.Protected, false, true));

        foreach (var (key, isCustom, isProtected) in orderedGroups)
        {
            var members = filtered
                .Where(c => ActiveProject.GroupOf(c) == key)
                .OrderByDescending(c => c.Conflict)
                .ThenByDescending(c => c.Staged)
                .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (q.Length > 0 && members.Length == 0) continue;

            var tint = isProtected
                ? Color.FromArgb(255, 0xF5, 0x9E, 0x0B)
                : key.Length == 0
                    ? GitXPalette.AccentBrush(dark).Color
                    : GitXPalette.ChangelistBadgeColor(key);
            ChangesListHost.Children.Add(BuildChangeGroupCard(
                key, ListName(key), tint, members, isCustom, isProtected, isStagingMode: false, null, null));
        }
        UpdateFilteredCommitNotice();
    }

    private Border BuildChangeGroupCard(string key, string title, Color tint, Change[] items,
        bool isCustomList, bool isProtected, bool isStagingMode, string? quickLabel, Func<Task>? quickAction,
        MenuFlyout? quickMenu = null)
    {
        var dark = IsDark;
        bool collapsed = ActiveProject.CollapsedLists.Contains(key);
        var stack = new StackPanel { Spacing = UI.Section(4) };

        var headerGrid = new Grid { ColumnSpacing = 6 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var chevron = new FontIcon
        {
            Glyph = collapsed ? "\uE76C" : "\uE70D", FontSize = 9,
            Foreground = GitXPalette.TextSecondary(dark), VerticalAlignment = VerticalAlignment.Center
        };
        leftRow.Children.Add(chevron);
        leftRow.Children.Add(new Border
        {
            Width = 7, Height = 7, CornerRadius = new CornerRadius(4),
            Background = GitXPalette.GetBrush(tint), VerticalAlignment = VerticalAlignment.Center
        });
        leftRow.Children.Add(new TextBlock
        {
            Text = title, FontSize = UI.Body(12), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GitXPalette.TextPrimary(dark), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        leftRow.Children.Add(GitXPalette.CreatePillBadge(
            T($"{items.Length} 个文件", $"{items.Length}"),
            GitXPalette.TextSecondary(dark).Color, GitXPalette.CardBrush(dark).Color, 10));

        var toggleBtn = new Button
        {
            Content = leftRow, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(4, 3, 4, 3), CornerRadius = new CornerRadius(7),
            Background = GitXPalette.TransparentBrush, BorderThickness = new Thickness(0)
        };

        var itemsHost = new StackPanel
        {
            Spacing = Math.Max(0, UI.Row(2)),
            Margin = new Thickness(0, Math.Max(0, UI.Row(2)), 0, 0),
            Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible
        };

        void PopulateItems()
        {
            if (items.Length == 0)
            {
                itemsHost.Children.Add(new TextBlock
                {
                    Text = isStagingMode
                        ? T("暂无文件", "No files")
                        : T("暂无未提交改动（可在右侧菜单新建或移动分组）", "No changes in this list"),
                    FontSize = 11, Foreground = GitXPalette.TextSecondary(dark),
                    Margin = new Thickness(18, 4, 8, 4), TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                for (int i = 0; i < items.Length; i++)
                    itemsHost.Children.Add(BuildChangeRow(items, i));
            }
        }
        if (!collapsed) PopulateItems();

        toggleBtn.Click += (_, _) =>
        {
            if (!ActiveProject.CollapsedLists.Add(key)) ActiveProject.CollapsedLists.Remove(key);
            bool nowCollapsed = ActiveProject.CollapsedLists.Contains(key);
            if (nowCollapsed)
            {
                foreach (var item in items) changeRows.Remove(item);
                itemsHost.Visibility = Visibility.Collapsed;
                itemsHost.Children.Clear();
            }
            else
            {
                if (itemsHost.Children.Count == 0) PopulateItems();
                itemsHost.Visibility = Visibility.Visible;
            }
            chevron.Glyph = nowCollapsed ? "\uE76C" : "\uE70D";
            Save();
        };

        headerGrid.Children.Add(toggleBtn);

        if (quickLabel != null && quickAction != null)
        {
            var qBtn = new Button
            {
                Content = quickLabel, FontSize = 10.5,
                Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(6),
                Background = GitXPalette.CardBrush(dark), BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            qBtn.Click += async (_, _) => await quickAction();
            Grid.SetColumn(qBtn, 1);
            headerGrid.Children.Add(qBtn);
        }

        if (!isStagingMode)
        {
            var menu = LazyMenu(m => BuildChangelistGroupMenu(m, key, items, isCustomList, isProtected));
            var moreBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE712", FontSize = 11 },
                Padding = new Thickness(6, 3, 6, 3), CornerRadius = new CornerRadius(6),
                Background = GitXPalette.TransparentBrush, BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Flyout = menu
            };
            Grid.SetColumn(moreBtn, 2);
            headerGrid.Children.Add(moreBtn);
            toggleBtn.ContextFlyout = menu;
        }
        else if (quickMenu != null)
        {
            var dropBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE70D", FontSize = 9.5 },
                Padding = new Thickness(6, 3, 6, 3), CornerRadius = new CornerRadius(6),
                Background = GitXPalette.CardBrush(dark), BorderThickness = new Thickness(0),
                Margin = new Thickness(3, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Flyout = quickMenu
            };
            ToolTipService.SetToolTip(dropBtn, T("更多暂存选项", "More staging options"));
            Grid.SetColumn(dropBtn, 2);
            headerGrid.Children.Add(dropBtn);
        }

        stack.Children.Add(headerGrid);
        stack.Children.Add(itemsHost);

        return new Border
        {
            Background = GitXPalette.PillBrush(dark),
            BorderBrush = GitXPalette.CardBorderBrush(dark),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 7, 8, 7),
            Child = stack
        };
    }

    private Button BuildChangeRow(Change[] items, int index)
    {
        var c = items[index];
        var dark = IsDark;
        var (fileName, dir) = SplitFilePath(c.Path);

        var row = new Grid { ColumnSpacing = 7 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stageCheck = new CheckBox
        {
            MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, -2, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        stageCheck.Click += (_, _) => QueueStage(c, stageCheck.IsChecked == true);
        row.Children.Add(stageCheck);

        var badge = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                FontFamily = GitXPalette.MonoFont,
                FontSize = 10.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(badge, 1);
        row.Children.Add(badge);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = UI.DetailGap(1) };
        var name = new TextBlock
        {
            Text = c.Code == 'R' && c.Original != null ? $"{SplitFilePath(c.Original).FileName} → {fileName}" : fileName,
            FontSize = UI.Body(12),
            Foreground = GitXPalette.TextPrimary(dark), TextTrimming = TextTrimming.CharacterEllipsis
        };
        info.Children.Add(name);
        if (dir.Length > 0)
        {
            info.Children.Add(new TextBlock
            {
                Text = dir, FontSize = UI.Detail(10), Foreground = GitXPalette.TextSecondary(dark),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(info, 2);
        row.Children.Add(info);

        var btn = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, Math.Max(2, UI.Row(5)), 6, Math.Max(2, UI.Row(5))), CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1)
        };
        ToolTipService.SetToolTip(btn, c.Label);
        btn.Click += (_, _) => SelectChange(c);
        btn.ContextFlyout = LazyMenu(fileMenu =>
        {
            SelectChange(c);
            BuildFileContextMenu(fileMenu, c);
        });

        Border? pill = null;
        void Bind(Change next)
        {
            bool active = selectedChange == next;
            name.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            btn.BorderBrush = active ? GitXPalette.AccentBrush(dark) : GitXPalette.TransparentBrush;
            btn.Background = active ? GitXPalette.AccentSoftBrush(dark) : GitXPalette.TransparentBrush;
            stageCheck.IsChecked = stageQueue.IsChecked(next);
            stageCheck.IsEnabled = CanStageChange(next);
            if (pill != null && c == next) return;

            // The group menu and the row's event handlers must see the same index entry.
            c = items[index] = next;
            ToolTipService.SetToolTip(stageCheck, c.Staged ? T("取消暂存", "Unstage") : T("暂存", "Stage"));
            badge.Background = GitXPalette.ChangeSoftBrush(c.Code, dark);
            var code = (TextBlock)badge.Child;
            code.Text = c.Code.ToString();
            code.Foreground = GitXPalette.ChangeBrush(c.Code, dark);
            var (label, fg, bg) = c.Conflict
                ? (T("冲突", "Conflict"), Color.FromArgb(255, 0xEF, 0x44, 0x44), Color.FromArgb(30, 0xEF, 0x44, 0x44))
                : c.Staged
                    ? (T("已暂存", "Staged"), GitXPalette.ChangeColor('A', dark), Color.FromArgb(26, 0x10, 0xB9, 0x81))
                    : (c.Code == '?' ? T("未跟踪", "New") : T("未暂存", "Unstaged"),
                        GitXPalette.TextSecondary(dark).Color, GitXPalette.CardBrush(dark).Color);
            if (pill != null) row.Children.Remove(pill);
            pill = GitXPalette.CreatePillBadge(label, fg, bg, 9.5);
            Grid.SetColumn(pill, 3);
            row.Children.Add(pill);
        }
        changeRows[c] = Bind;
        Bind(c);
        return btn;
    }

    private async Task CreateChangelistDialog(Change? moveFile = null)
    {
        var box = new TextBox
        {
            Header = T("变更列表名称", "Changelist name"),
            PlaceholderText = T("例如：接口对接、UI 优化、临时配置", "e.g. API, UI polish, Temp config"),
            CornerRadius = new CornerRadius(8)
        };
        if (!await Ask(moveFile == null ? T("新建更改列表", "New changelist") : T("新建更改列表并移动", "New changelist and move"),
            Form(box), T("创建", "Create"))) return;
        var name = box.Text.Trim();
        if (name.Length == 0 || name == Project.Protected) return;
        ActiveProject.AddList(name);
        if (moveFile != null) ActiveProject.Assign(moveFile, name);
        ActiveProject.CollapsedLists.Remove(name);
        Save();
        RenderChangesList();
    }

    private async Task RenameChangelistDialog(string oldName)
    {
        var box = new TextBox { Header = T("新变更列表名称", "New changelist name"), Text = oldName, CornerRadius = new CornerRadius(8) };
        if (!await Ask(T("重命名变更列表", "Rename changelist"), Form(box), T("保存", "Save"))) return;
        var to = box.Text.Trim();
        if (to.Length == 0 || to == Project.Protected) return;
        ActiveProject.RenameList(oldName, to);
        Save();
        RenderChangesList();
    }

    private async Task DeleteChangelistDialog(string name)
    {
        if (!await Ask(T("删除变更列表？", "Delete changelist?"),
            Note(T($"删除「{name}」后，该分组内的文件将回到「默认变更」，不会丢弃任何本地修改。",
                $"Deleting '{name}' moves its files back to Default without discarding changes.")),
            T("删除", "Delete"))) return;
        ActiveProject.DeleteList(name);
        Save();
        RenderChangesList();
    }

    private Task SetAllChangelistsCollapsed(bool collapsed)
    {
        var keys = new List<string> { "", Project.Protected, "__staging_conflicts__", "__staging_staged__", "__staging_unstaged__" };
        keys.AddRange(ActiveProject.Lists);
        if (collapsed)
        {
            foreach (var k in keys) ActiveProject.CollapsedLists.Add(k);
        }
        else
        {
            ActiveProject.CollapsedLists.Clear();
        }
        Save();
        RenderChangesList();
        return Task.CompletedTask;
    }

    private Func<Task> StageBatchAction(bool targetStaged, string? filter = null, string? group = null)
    {
        var owner = repo;
        bool InScope(Change c) => (group == null || ActiveProject.GroupOf(c) == group)
            && (filter == null || FilteredCommit.MatchesFilter(c, filter, ListName(ActiveProject.GroupOf(c))));

        return () =>
        {
            if (busy || owner == null || repo != owner || snapshot == null) return Task.CompletedTask;
            var before = snapshot;
            var drain = stageTask;
            var pending = drain == null ? [] : before.Changes.Where(c => stageQueue.IsPending(c.Path)).ToArray();
            return Execute(() => Apply(before, pending, drain));
        };

        async Task Apply(Snapshot before, Change[] pending, Task<string?>? drain)
        {
            // Execute has drained the checkbox queue. Resolve the command against its readback.
            if (owner == null || repo != owner || snapshot == null) return;
            if (drain != null && await drain is { } error)
            {
                Notice.Text = stageError = error;
                return;
            }
            if ((filter != null && filter != Filter.Text.Trim())
                || !SameBatchScope(before, snapshot, pending, InScope))
            {
                Notice.Text = stageError = T("文件状态已变化，请核对后重试。", "File status changed. Review the changes and try again.");
                return;
            }

            var targets = snapshot.Changes.Where(c => !c.Conflict && c.Staged != targetStaged && InScope(c)
                && (!targetStaged || !ActiveProject.IsProtected(c))).ToArray();
            if (targetStaged && pending.Length > 0)
            {
                // A restored rename is now two rows. Keep its protection on both paths.
                var blocked = pending.Where(c => c.Code == 'R' && c.Original != null && ActiveProject.IsProtected(c))
                    .SelectMany(c => new[] { c.Path, c.Original! }).ToHashSet(StringComparer.Ordinal);
                if (blocked.Count > 0) targets = targets.Where(c => !blocked.Contains(c.Path)).ToArray();
            }
            if (targets.Length == 0) return;
            try
            {
                stageError = null;
                await RunGit(() => owner.StageBatch(targets, targetStaged, lifetime.Token, requireCurrent: true));
            }
            catch (Exception ex) when (!lifetime.IsCancellationRequested) { stageError = ex.Message; throw; }
        }
    }

    private static bool SameBatchScope(Snapshot before, Snapshot after, Change[] pending, Func<Change, bool> inScope)
    {
        if (ReferenceEquals(before, after)) return true;
        if (before.Head != after.Head || before.Branch != after.Branch) return false;
        var paths = pending.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var c in pending)
        {
            if (c.Code != 'R' || c.Original == null) continue;
            if (CrossesScope(c, after)) return false;
            paths.Add(c.Original);
        }

        // Git can combine a queued add with a staged deletion, or vice versa. The other
        // half must already be in the index. Never cross a filter or group boundary.
        foreach (var c in after.Changes)
        {
            if (c is not { Code: 'R', Original: { } old, Staged: true }
                || (!paths.Contains(old) && !paths.Contains(c.Path))) continue;
            if (CrossesScope(c, before)) return false;
            if (!paths.Contains(old) && !before.Changes.Any(b => b.Path == old && b.Staged && b.Code == 'D')) return false;
            if (!paths.Contains(c.Path) && !before.Changes.Contains(c with { Code = 'A', Original = null })) return false;
            paths.Add(old);
            paths.Add(c.Path);
        }
        return before.Changes.Where(c => !paths.Contains(c.Path))
            .SequenceEqual(after.Changes.Where(c => !paths.Contains(c.Path)));

        bool CrossesScope(Change rename, Snapshot other) => other.Changes.Any(c =>
            (c.Path == rename.Path || c.Path == rename.Original) && inScope(c) != inScope(rename));
    }

    private async Task Assign()
    {
        var c = SelectedFile;
        string[] names = ["", .. ActiveProject.Lists, Project.Protected];
        var lists = Choices(c.Label, names.Select(ListName), Math.Max(0, Array.IndexOf(names, ActiveProject.GroupOf(c))));
        var name = new TextBox { Header = T("或输入新组名", "Or enter a new list name") };
        if (!await Ask(T("分配变更列表", "Assign changelist"), Form(lists, name))) return;
        ActiveProject.Assign(c, name.Text.Trim().Length > 0 ? name.Text.Trim() : names[lists.SelectedIndex]);
        Save();
        Populate();
    }

    private enum FilteredCommitDecision
    {
        Cancel,
        ShowAll,
        CreateBranchFirst,
        Commit
    }

    private FilteredCommitReview? EvaluateStagedFilteredCommitReview(
        Snapshot targetSnapshot, string? filterText, bool amend, bool push) =>
        repo == null
            ? null
            : FilteredCommit.Evaluate(
                targetSnapshot,
                filterText,
                targetSnapshot.Changes.Where(c => c.Staged && !c.Conflict),
                c => ListName(ActiveProject.GroupOf(c)),
                changesViewMode,
                amend,
                push);

    private FilteredCommitReview? CurrentStagedFilteredCommitReview(bool amend, bool push) =>
        snapshot == null
            ? null
            : EvaluateStagedFilteredCommitReview(snapshot, Filter.Text, amend, push);

    private void ShowAllCommitFiles()
    {
        Filter.Text = "";
        UpdateFilteredCommitNotice();
    }

    private void FilteredCommitShowAllClicked(object sender, RoutedEventArgs args) => ShowAllCommitFiles();

    private void UpdateFilteredCommitNotice()
    {
        if (repo == null || snapshot == null)
        {
            FilteredCommitNoticeBanner.Visibility = Visibility.Collapsed;
            return;
        }
        bool amend = AmendCheck.IsChecked == true && !snapshot.Unborn;
        bool pushAfter = CommitPushCheck.IsChecked == true;
        var review = CurrentStagedFilteredCommitReview(amend, pushAfter);
        if (review == null)
        {
            FilteredCommitNoticeBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var dark = IsDark;
        var amber = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);
        FilteredCommitNoticeBanner.Background = GitXPalette.GetBrush(Color.FromArgb(dark ? (byte)42 : (byte)28, amber.R, amber.G, amber.B));
        FilteredCommitNoticeBanner.BorderBrush = GitXPalette.GetBrush(Color.FromArgb(90, amber.R, amber.G, amber.B));
        FilteredCommitNoticeIcon.Foreground = GitXPalette.GetBrush(amber);
        FilteredCommitNoticeText.Foreground = GitXPalette.TextPrimary(dark);
        FilteredCommitNoticeText.Text = T(
            $"待提交的 {review.TotalFileCount} 个文件中，{review.HiddenPaths.Length} 个被筛选隐藏",
            $"Filtered out of view: {review.HiddenPaths.Length} of {review.TotalFileCount} to commit");
        FilteredCommitShowAllBtn.Content = T("查看全部", "Show All");
        FilteredCommitShowAllBtn.Foreground = GitXPalette.AccentBrush(dark);
        FilteredCommitNoticeBanner.Visibility = Visibility.Visible;
    }

    private sealed record ScopeReviewItem(string Path, string? Badge, string? Glyph, Color Tint, string? Detail = null);
    private sealed record ScopeReviewSection(string? Title, Color Tint, ScopeReviewItem[] Items, string? Advice = null);

    private StackPanel BuildFileScopeReviewBody(
        string title,
        string subtitle,
        string headerGlyph,
        Color headerColor,
        ScopeReviewSection[] sections,
        string? warningText = null,
        string? emptyMessage = null,
        string? warningActionText = null,
        Action? onWarningAction = null)
    {
        var dark = IsDark;
        var body = new StackPanel { Spacing = 12, MinWidth = 440 };
        body.Children.Add(SheetHeader(title, subtitle, headerGlyph, headerColor));

        if (!string.IsNullOrEmpty(warningText))
        {
            var warning = SheetWarningBanner(out var warningBlock);
            SetSheetWarning(warning, warningBlock, warningText);
            if (!string.IsNullOrEmpty(warningActionText) && onWarningAction != null)
            {
                var actionBtn = new Button
                {
                    Content = warningActionText,
                    Padding = new Thickness(8, 2, 8, 2),
                    FontSize = 11,
                    CornerRadius = new CornerRadius(6),
                    Background = GitXPalette.TransparentBrush,
                    BorderThickness = new Thickness(0),
                    Foreground = GitXPalette.AccentBrush(dark),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                actionBtn.Click += (_, _) => onWarningAction();
                var stack = new StackPanel { Spacing = 4 };
                if (warning.Child is UIElement existingChild)
                {
                    warning.Child = null;
                    stack.Children.Add(existingChild);
                }
                stack.Children.Add(actionBtn);
                warning.Child = stack;
            }
            body.Children.Add(warning);
        }

        if (sections.Length == 0 && !string.IsNullOrEmpty(emptyMessage))
        {
            body.Children.Add(new Border
            {
                Background = GitXPalette.CardBrush(dark),
                BorderBrush = GitXPalette.BorderBrush(dark),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(14),
                Child = new TextBlock
                {
                    Text = emptyMessage,
                    FontSize = 12,
                    Foreground = GitXPalette.TextSecondary(dark),
                    TextWrapping = TextWrapping.Wrap
                }
            });
            return body;
        }

        var listStack = new StackPanel { Spacing = 10 };
        foreach (var section in sections)
        {
            var secStack = new StackPanel { Spacing = 5 };
            if (!string.IsNullOrEmpty(section.Title))
            {
                var headRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                headRow.Children.Add(new Border
                {
                    Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                    Background = GitXPalette.GetBrush(section.Tint),
                    VerticalAlignment = VerticalAlignment.Center
                });
                headRow.Children.Add(new TextBlock
                {
                    Text = section.Title,
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GitXPalette.GetBrush(section.Tint),
                    VerticalAlignment = VerticalAlignment.Center
                });
                headRow.Children.Add(GitXPalette.CreatePillBadge(
                    section.Items.Length.ToString(),
                    section.Tint,
                    Color.FromArgb(30, section.Tint.R, section.Tint.G, section.Tint.B),
                    10));
                secStack.Children.Add(headRow);
                if (!string.IsNullOrEmpty(section.Advice))
                {
                    secStack.Children.Add(new TextBlock
                    {
                        Text = section.Advice,
                        FontSize = 10.5,
                        Foreground = GitXPalette.TextSecondary(dark),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }

            foreach (var item in section.Items)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                if (!string.IsNullOrEmpty(item.Glyph))
                {
                    var icon = new FontIcon
                    {
                        Glyph = item.Glyph,
                        FontSize = 10.5,
                        Width = 16,
                        Foreground = GitXPalette.GetBrush(item.Tint),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    row.Children.Add(icon);
                    var pathText = new TextBlock
                    {
                        Text = item.Path,
                        FontFamily = GitXPalette.MonoFont,
                        FontSize = 12,
                        Foreground = GitXPalette.TextPrimary(dark),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    };
                    Grid.SetColumn(pathText, 1);
                    row.Children.Add(pathText);
                }
                else if (!string.IsNullOrEmpty(item.Badge))
                {
                    var badge = new Border
                    {
                        MinWidth = 16, Height = 16, CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(item.Badge.Length > 2 ? 4 : 0, 0, item.Badge.Length > 2 ? 4 : 0, 0),
                        Background = GitXPalette.GetBrush(Color.FromArgb(32, item.Tint.R, item.Tint.G, item.Tint.B)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = item.Badge,
                            FontFamily = GitXPalette.MonoFont,
                            FontSize = item.Badge.Length > 2 ? 8.5 : 10,
                            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                            Foreground = GitXPalette.GetBrush(item.Tint),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    row.Children.Add(badge);
                    var pathText = new TextBlock
                    {
                        Text = item.Path,
                        FontFamily = GitXPalette.MonoFont,
                        FontSize = 12,
                        Foreground = GitXPalette.TextPrimary(dark),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    };
                    Grid.SetColumn(pathText, 1);
                    row.Children.Add(pathText);
                }
                else
                {
                    var pathText = new TextBlock
                    {
                        Text = item.Path,
                        FontFamily = GitXPalette.MonoFont,
                        FontSize = 12,
                        Foreground = GitXPalette.TextPrimary(dark),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    };
                    Grid.SetColumnSpan(pathText, 2);
                    row.Children.Add(pathText);
                }
                if (!string.IsNullOrEmpty(item.Detail))
                {
                    var detailText = new TextBlock
                    {
                        Text = item.Detail,
                        FontFamily = GitXPalette.MonoFont,
                        FontSize = 10.5,
                        Foreground = GitXPalette.TextSecondary(dark),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(detailText, 2);
                    row.Children.Add(detailText);
                }
                secStack.Children.Add(row);
            }
            listStack.Children.Add(secStack);
        }

        body.Children.Add(new Border
        {
            Background = GitXPalette.CardBrush(dark),
            BorderBrush = GitXPalette.BorderBrush(dark),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(12),
            Child = new ScrollViewer
            {
                MaxHeight = 260,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listStack
            }
        });
        return body;
    }

    private async Task StageTrackedAsync()
    {
        if (repo == null || snapshot == null) return;
        var current = repo;
        var project = ActiveProject;
        var review = StageTracked.Evaluate(snapshot, project, Filter.Text, c => ListName(project.GroupOf(c)));
        if (!review.HasAnythingToReview)
        {
            Notice.Text = T("没有未暂存的改动", "No unstaged changes");
            return;
        }
        var decision = await ConfirmStageTrackedDialogAsync(review);
        if (decision == FilteredCommitDecision.ShowAll)
        {
            ShowAllCommitFiles();
            return;
        }
        if (decision != FilteredCommitDecision.Commit || !review.CanStage) return;
        await RunGit(async () =>
        {
            if (repo != current)
                throw new InvalidOperationException(T("仓库已切换，请重新确认。", "Repository changed. Review the selection."));
            await current.StageTracked(project, review, lifetime.Token);
        });
        Notice.Text = T(
            $"已暂存 {review.TotalToStageCount} 个已跟踪文件",
            $"Staged {review.TotalToStageCount} tracked file(s)");
    }

    private async Task<FilteredCommitDecision> ConfirmStageTrackedDialogAsync(StageTrackedReview review)
    {
        var dark = IsDark;
        var modColor = Color.FromArgb(255, 0xF0, 0x6A, 0x4E);
        var delColor = Color.FromArgb(255, 0xEF, 0x44, 0x44);
        var amber = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);
        var muted = GitXPalette.TextSecondary(dark).Color;

        var sections = new List<ScopeReviewSection>();
        if (review.ModifiedFiles.Length > 0)
            sections.Add(new ScopeReviewSection(
                T("将暂存 · 修改", "Will Stage · Modified"), modColor,
                review.ModifiedFiles.Select(c => new ScopeReviewItem(c.Path, "M", null, modColor)).ToArray()));
        if (review.DeletedFiles.Length > 0)
            sections.Add(new ScopeReviewSection(
                T("将暂存 · 删除", "Will Stage · Deleted"), delColor,
                review.DeletedFiles.Select(c => new ScopeReviewItem(c.Path, "D", null, delColor)).ToArray()));
        if (review.ProtectedFiles.Length > 0)
            sections.Add(new ScopeReviewSection(
                T("已排除 · 不提交保护", "Excluded · Protected"), amber,
                review.ProtectedFiles.Select(c => new ScopeReviewItem(c.Path, null, "\uE72E", amber)).ToArray()));
        if (review.UntrackedFiles.Length > 0)
            sections.Add(new ScopeReviewSection(
                T("已排除 · 未跟踪文件", "Excluded · Untracked"), muted,
                review.UntrackedFiles.Select(c => new ScopeReviewItem(c.Path, "+", null, muted)).ToArray()));
        if (review.ConflictedFiles.Length > 0)
            sections.Add(new ScopeReviewSection(
                T("已排除 · 冲突文件", "Excluded · Conflicted"), delColor,
                review.ConflictedFiles.Select(c => new ScopeReviewItem(c.Path, "!", null, delColor)).ToArray()));

        var subtitle = review.CanStage
            ? T($"将暂存 {review.TotalToStageCount} 个已跟踪文件（修改 {review.ModifiedFiles.Length}、删除 {review.DeletedFiles.Length}），排除 {review.ExcludedCount} 个文件。",
                $"Will stage {review.TotalToStageCount} tracked file(s) ({review.ModifiedFiles.Length} modified, {review.DeletedFiles.Length} deleted) and exclude {review.ExcludedCount}.")
            : T($"没有可暂存的已跟踪修改或删除，以下 {review.ExcludedCount} 个文件将被跳过。",
                $"No tracked modifications or deletions to stage; {review.ExcludedCount} file(s) will be excluded.");

        var warning = review.HiddenToStagePaths.Length > 0
            ? T($"当前筛选隐藏了其中 {review.HiddenToStagePaths.Length} 个待暂存文件",
                $"Current filter hides {review.HiddenToStagePaths.Length} file(s) to be staged")
            : null;

        var dialog = new ContentDialog
        {
            PrimaryButtonText = review.CanStage
                ? T($"暂存 {review.TotalToStageCount} 个已跟踪文件", $"Stage {review.TotalToStageCount} Tracked")
                : T("无可暂存文件", "Nothing to Stage"),
            IsPrimaryButtonEnabled = review.CanStage,
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (review.HiddenToStagePaths.Length > 0)
            dialog.SecondaryButtonText = T("查看全部文件", "Show All Files");
        ConfigureSheetDialog(dialog, 500);
        dialog.Content = BuildFileScopeReviewBody(
            T("确认仅暂存已跟踪文件", "Review Tracked Staging"),
            subtitle,
            "\uE73E",
            GitXPalette.AccentBrush(dark).Color,
            [.. sections],
            warning,
            T("没有可暂存的已跟踪修改或删除。", "No tracked modifications or deletions to stage."));

        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => FilteredCommitDecision.Commit,
            ContentDialogResult.Secondary => FilteredCommitDecision.ShowAll,
            _ => FilteredCommitDecision.Cancel
        };
    }

    private async Task<FilteredCommitDecision> ConfirmFilteredCommitDialogAsync(FilteredCommitReview review)
    {
        var amber = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);
        var red = Color.FromArgb(255, 0xEF, 0x44, 0x44);
        var count = review.HiddenPaths.Length;
        var total = review.TotalFileCount;
        var risks = review.Risks;
        bool hasHidden = count > 0;
        bool hasRisks = risks is { IsEmpty: false };
        bool chinese = State.Language != "en";

        string actionTitle = review.Amend
            ? (review.Push ? T("修补并推送", "Amend & Push") : T("继续修补", "Amend"))
            : (review.Push ? T("提交并推送", "Commit & Push") : T("继续提交", "Commit"));

        var dialog = new ContentDialog
        {
            PrimaryButtonText = actionTitle,
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (hasHidden)
            dialog.SecondaryButtonText = T("查看全部文件", "Show All Files");
        ConfigureSheetDialog(dialog, 500);

        List<ScopeReviewSection> sections = [];
        if (hasHidden)
        {
            sections.Add(new ScopeReviewSection(
                hasRisks ? T("被筛选隐藏的文件", "Hidden by Filter") : null,
                amber,
                review.HiddenPaths.Select(p => new ScopeReviewItem(p, null, null, amber)).ToArray()));
        }
        if (risks != null)
        {
            if (risks.LargeFiles.Length > 0)
            {
                sections.Add(new ScopeReviewSection(
                    T("超大文件", "Large Files"),
                    red,
                    risks.LargeFiles.Select(f => new ScopeReviewItem(
                        f.Path, null, "\uE7BA", red, PreCommitRiskAnalyzer.FormatByteSize(f.ByteSize))).ToArray(),
                    T("建议移出仓库、加入 .gitignore 或使用 Git LFS。",
                      "Consider removing from repo, ignoring, or tracking with Git LFS.")));
            }
            if (risks.CrlfFiles.Length > 0)
            {
                sections.Add(new ScopeReviewSection(
                    T("CRLF 换行符", "CRLF Line Endings"),
                    amber,
                    risks.CrlfFiles.Select(f => new ScopeReviewItem(f.Path, "CRLF", null, amber)).ToArray(),
                    T("建议统一转换为 LF 或通过 .gitattributes 配置换行规则。",
                      "Consider converting to LF or configuring .gitattributes.")));
            }
            if (risks.IncompatiblePaths.Length > 0)
            {
                sections.Add(new ScopeReviewSection(
                    T("跨平台不兼容文件名", "Cross-Platform Incompatible Paths"),
                    red,
                    risks.IncompatiblePaths.Select(r => new ScopeReviewItem(
                        r.Path, null, "\uE7BA", red,
                        string.Join(" · ", r.Reasons.Select(reason => reason.Format(chinese))))).ToArray(),
                    T("建议重命名，避免在 Windows/macOS 上检出失败或大小写冲突。",
                      "Consider renaming to avoid checkout failures or case collisions across OSes.")));
            }
        }

        string title = (hasHidden, hasRisks) switch
        {
            (true, true) => T("确认提交范围与风险", "Review Commit Scope & Risks"),
            (false, true) => T("提交前风险检查", "Pre-Commit Risk Check"),
            _ => T("确认提交范围", "Review Commit Scope")
        };

        string subtitle = (hasHidden, hasRisks) switch
        {
            (true, true) => T(
                $"本次将提交 {total} 个文件（{count} 个被筛选隐藏），并检测到 {risks!.TotalRiskCount} 项风险。",
                $"Files to commit: {total} ({count} hidden by filter) · {risks!.TotalRiskCount} risk(s) detected."),
            (false, true) => T(
                $"本次将提交 {total} 个文件，检测到以下 {risks!.TotalRiskCount} 项潜在风险，请核对后再提交。",
                $"Files to commit: {total}. Detected {risks!.TotalRiskCount} potential risk(s) below."),
            _ => T(
                $"本次将提交 {total} 个文件，其中以下 {count} 个被筛选隐藏。",
                $"Files to commit: {total}. Hidden by the current filter: {count}.")
        };

        bool createBranchRequested = false;
        string? detachedBanner = risks?.IsDetachedHead == true
            ? T("当前处于分离 HEAD 状态，提交后如果不创建分支可能会难以找回。",
                "You are in detached HEAD state. Create a branch to avoid losing this commit.")
            : null;

        dialog.Content = BuildFileScopeReviewBody(
            title,
            subtitle,
            "\uE7BA",
            amber,
            [.. sections],
            detachedBanner,
            warningActionText: risks?.IsDetachedHead == true ? T("先新建分支…", "New Branch First…") : null,
            onWarningAction: risks?.IsDetachedHead == true
                ? () => { createBranchRequested = true; dialog.Hide(); }
                : null);

        var result = await dialog.ShowAsync();
        if (createBranchRequested) return FilteredCommitDecision.CreateBranchFirst;
        return result switch
        {
            ContentDialogResult.Primary => FilteredCommitDecision.Commit,
            ContentDialogResult.Secondary => FilteredCommitDecision.ShowAll,
            _ => FilteredCommitDecision.Cancel
        };
    }

    private Task CommitList() => CommitSpecificListAsync(ActiveProject.GroupOf(SelectedFile));

    private async Task CommitSpecificListAsync(string list)
    {
        if (list == Project.Protected) throw new InvalidOperationException(ListName(list));
        var shown = snapshot!;
        var project = ActiveProject;
        var current = repo!;
        var files = shown.Changes.Where(c => project.GroupOf(c) == list && !project.IsProtected(c)).ToArray();
        if (files.Length == 0) throw new InvalidOperationException(T("该分组没有可提交文件", "No committable files in this list"));
        var listFilteredReview = FilteredCommit.Evaluate(
            shown, Filter.Text, files, c => ListName(project.GroupOf(c)), "changelists", amend: false, push: false);
        var listRisks = State.ConfirmPreCommitRisks
            ? await current.InspectPreCommitRisksAsync(files, "changelists", shown, token: lifetime.Token)
            : PreCommitRiskReport.Empty;
        bool chinese = State.Language != "en";

        var message = new TextBox
        {
            Header = T("提交说明", "Message"), AcceptsReturn = true,
            Text = project.Drafts.GetValueOrDefault(list, list), MaxHeight = 120
        };
        var pushAfter = PushAfterCommitOption();
        var controls = new List<UIElement> { message };
        if (listRisks.IsDetachedHead)
        {
            var warning = SheetWarningBanner(out var warningText);
            SetSheetWarning(warning, warningText, T(
                "当前处于分离 HEAD 状态，提交后如果不创建分支可能会难以找回。",
                "You are in detached HEAD state. Create a branch to avoid losing this commit."));
            controls.Add(warning);
        }
        if (listRisks.HasFileRisks)
        {
            var lines = new List<string>();
            if (listRisks.LargeFiles.Length > 0)
                lines.Add(T("超大文件：", "Large files: ") + string.Join(", ", listRisks.LargeFiles.Select(f => $"{f.Path} ({PreCommitRiskAnalyzer.FormatByteSize(f.ByteSize)})")));
            if (listRisks.CrlfFiles.Length > 0)
                lines.Add(T("CRLF 换行：", "CRLF line endings: ") + string.Join(", ", listRisks.CrlfFiles.Select(f => f.Path)));
            if (listRisks.IncompatiblePaths.Length > 0)
                lines.Add(T("跨平台不兼容文件名：", "Incompatible paths: ") + string.Join(", ", listRisks.IncompatiblePaths.Select(r => $"{r.Path} ({string.Join(" / ", r.Reasons.Select(reason => reason.Format(chinese)))})")));
            var riskBanner = SheetWarningBanner(out var riskText);
            SetSheetWarning(riskBanner, riskText, string.Join("\n", lines));
            controls.Add(riskBanner);
        }
        if (listFilteredReview != null)
        {
            var warning = SheetWarningBanner(out var warningText);
            SetSheetWarning(warning, warningText, T(
                $"当前筛选隐藏了该组中 {listFilteredReview.HiddenPaths.Length} / {listFilteredReview.TotalFileCount} 个待提交文件：\n"
                + string.Join("\n", listFilteredReview.HiddenPaths),
                $"Current filter hides {listFilteredReview.HiddenPaths.Length} of {listFilteredReview.TotalFileCount} files in this list:\n"
                + string.Join("\n", listFilteredReview.HiddenPaths)));
            controls.Add(warning);
        }
        controls.Add(Note(T("提交以下文件的全部工作区内容，包含未暂存部分。", "Commit full working copies including unstaged edits.")));
        controls.Add(Note(string.Join("\n", files.Select(c => c.Path).Distinct())));
        controls.Add(pushAfter);

        bool accepted;
        bool showAll = false;
        if (listFilteredReview != null && State.ConfirmFilteredCommit)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot,
                RequestedTheme = Shell.RequestedTheme,
                Title = ListName(list),
                Content = new ScrollViewer
                {
                    Content = Form([.. controls]),
                    MaxHeight = Math.Clamp(Shell.ActualHeight - 210, 180, 560)
                },
                PrimaryButtonText = T("只提交此组", "Commit only this list"),
                SecondaryButtonText = T("查看全部文件", "Show All Files"),
                CloseButtonText = T("取消", "Cancel")
            };
            var result = await dialog.ShowAsync();
            accepted = result == ContentDialogResult.Primary;
            showAll = result == ContentDialogResult.Secondary;
        }
        else
        {
            accepted = await Ask(ListName(list), Form([.. controls]), T("只提交此组", "Commit only this list"));
        }
        project.Drafts[list] = message.Text;
        Save();
        if (showAll)
        {
            ShowAllCommitFiles();
            return;
        }
        if (!accepted) return;
        await RunGit(async () =>
        {
            if (repo != current) throw new InvalidOperationException(T("仓库已切换，请重新确认。", "Repository changed. Review the selection."));
            await current.CommitList(project, list, message.Text, shown);
            project.Drafts.Remove(list);
            Save();
        });
        if (pushAfter.IsChecked == true) await Push();
    }

    private async Task HunkAction(bool discard)
    {
        var change = SelectedFile;
        if (change.Staged && discard) throw new InvalidOperationException(T("请先取消暂存", "Unstage first"));
        var hunks = await repo!.Hunks(change);
        if (hunks.Length == 0) { Notice.Text = T("仅支持已修改的 UTF-8 文本", "Select a modified UTF-8 file"); return; }
        var list = Choices(change.Path, hunks.Select(h => h.Header));
        var text = Note(hunks[0].Patch);
        list.SelectionChanged += (_, _) => { if (list.SelectedIndex >= 0) text.Text = hunks[list.SelectedIndex].Patch; };
        string action = discard ? T("永久丢弃此代码块", "Permanently discard hunk")
            : change.Staged ? T("取消暂存此块", "Unstage hunk") : T("暂存此块", "Stage hunk");
        if (await Ask(action, Form(list, text), action)) await RunGit(() => repo.ApplyHunk(change, hunks[list.SelectedIndex], discard));
    }

    private async Task Export(bool group)
    {
        var c = SelectedFile;
        if (group)
        {
            await ExportListPatchAsync(ActiveProject.GroupOf(c));
            return;
        }
        var patch = await repo!.Patch(snapshot!.Changes.Where(f => f.Path == c.Path));
        if (patch.Length == 0) throw new InvalidOperationException(T("没有差异", "No diff"));
        var data = new DataPackage();
        data.SetText(patch);
        Clipboard.SetContent(data);
        Notice.Text = T("已复制补丁", "Patch copied");
    }

    private async Task ExportListPatchAsync(string list)
    {
        var patch = await repo!.Patch(snapshot!.Changes.Where(f => ActiveProject.GroupOf(f) == list));
        if (patch.Length == 0) throw new InvalidOperationException(T("没有差异", "No diff"));
        var picker = new FileSavePicker { SuggestedFileName = "GitX" };
        picker.FileTypeChoices.Add("Unified patch", new List<string> { ".patch" });
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        if (await picker.PickSaveFileAsync() is { } file) await File.WriteAllTextAsync(file.Path, patch);
    }
}
