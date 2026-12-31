using GitX.Client;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private async Task OpenInteractiveRebaseDialog(string baseRef, string baseDisplayName, bool isRoot = false)
    {
        if (repo == null) return;
        var currentRepo = repo;
        var sessionKey = $"rebase:{currentRepo.Root}";
        if (FindToolWindow(sessionKey) is { } existing)
        {
            existing.Activate();
            return;
        }
        var repoName = State.Remember(currentRepo.Root).Name;
        var dark = IsDark;

        RebaseSnapshot rebaseSnapshot;
        RebaseCommit[] commits;
        try
        {
            (rebaseSnapshot, commits) = await currentRepo.InteractiveRebaseCommitsAsync(baseRef, isRoot, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
        catch (Exception ex) { Notice.Text = ex.Message; return; }
        var original = commits.Select(c => new RebaseEntry(c)).ToList();
        var entries = commits.Select(c => new RebaseEntry(c)).ToList();

        var root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        root.Children.Add(SheetHeader(
            T("交互式变基 (Interactive Rebase)", "Interactive Rebase"),
            T($"基于 {baseDisplayName}  ·  当前分支 {snapshot?.Branch ?? "HEAD"}", $"Onto {baseDisplayName}  ·  Current {snapshot?.Branch ?? "HEAD"}"),
            "\uE8AB", Color.FromArgb(255, 0x8B, 0x5C, 0xF6)));

        var infoRow = new Grid { ColumnSpacing = 8 };
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        infoRow.Children.Add(new TextBlock
        {
            Text = T("从上到下依次应用；Squash / Fixup 会合并到上方最近的保留提交（自动跳过 Drop）。", "Applies top-to-bottom; Squash/Fixup meld into the previous kept commit."),
            FontSize = 11.5, Foreground = GitXPalette.TextSecondary(dark), VerticalAlignment = VerticalAlignment.Center
        });
        var countsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        Grid.SetColumn(countsPanel, 1);
        infoRow.Children.Add(countsPanel);
        Grid.SetRow(infoRow, 1);
        root.Children.Add(infoRow);

        var listHost = new StackPanel { Spacing = 6 };
        var scroller = new ScrollViewer { Content = listHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroller, 2);
        root.Children.Add(scroller);

        var footer = new StackPanel { Spacing = 8 };
        var warnBanner = SheetWarningBanner(out var warnText);
        var autoStashCheck = new CheckBox
        {
            Content = T("自动贮藏并恢复未提交更改 (--autostash)", "Auto-stash and restore uncommitted changes (--autostash)"),
            IsChecked = snapshot?.Changes.Count > 0,
            FontSize = 12
        };
        var actionBar = new Grid { ColumnSpacing = 8 };
        actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var resetBtn = new Button
        {
            Content = T("重置", "Reset"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6, 12, 6),
            FontSize = 12
        };
        var cancelBtn = new Button
        {
            Content = T("取消", "Cancel"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
            FontSize = 12
        };
        var startBtn = new Button
        {
            Content = T($"开始变基 ({entries.Count})", $"Start Rebase ({entries.Count})"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 6, 16, 6),
            FontSize = 12
        };
        actionBar.Children.Add(resetBtn);
        Grid.SetColumn(cancelBtn, 2);
        Grid.SetColumn(startBtn, 3);
        actionBar.Children.Add(cancelBtn);
        actionBar.Children.Add(startBtn);

        footer.Children.Add(warnBanner);
        footer.Children.Add(autoStashCheck);
        footer.Children.Add(new Border { Height = 1, Background = GitXPalette.BorderBrush(dark) });
        footer.Children.Add(actionBar);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        static (string Label, Color Tint) ActionStyle(RebaseAction a) => a switch
        {
            RebaseAction.Pick => ("Pick", Color.FromArgb(255, 0x10, 0xB9, 0x81)),
            RebaseAction.Reword => ("Reword", Color.FromArgb(255, 0x3B, 0x82, 0xF6)),
            RebaseAction.Edit => ("Edit", Color.FromArgb(255, 0xF5, 0x9E, 0x0B)),
            RebaseAction.Squash => ("Squash", Color.FromArgb(255, 0x8B, 0x5C, 0xF6)),
            RebaseAction.Fixup => ("Fixup", Color.FromArgb(255, 0x06, 0xB6, 0xD4)),
            _ => ("Drop", Color.FromArgb(255, 0xEF, 0x44, 0x44))
        };

        void RefreshValidationAndCounts()
        {
            countsPanel.Children.Clear();
            foreach (var action in Enum.GetValues<RebaseAction>())
            {
                int n = entries.Count(e => e.Action == action);
                if (n <= 0) continue;
                var (lbl, tint) = ActionStyle(action);
                countsPanel.Children.Add(GitXPalette.CreatePillBadge($"{lbl} {n}", tint, Color.FromArgb(dark ? (byte)42 : (byte)26, tint.R, tint.G, tint.B), 10));
            }
            var err = Repository.ValidateRebaseEntries(entries);
            SetSheetWarning(warnBanner, warnText, err);
            startBtn.IsEnabled = entries.Count > 0 && err == null;
            startBtn.Content = T($"开始变基 ({entries.Count})", $"Start Rebase ({entries.Count})");
        }

        void RenderRows()
        {
            listHost.Children.Clear();
            if (entries.Count == 0)
            {
                listHost.Children.Add(new TextBlock
                {
                    Text = T("当前分支与基准之间没有可重放的非合并提交。", "No non-merge commits to replay between the base and HEAD."),
                    Foreground = GitXPalette.TextSecondary(dark),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 80, 0, 0)
                });
                RefreshValidationAndCounts();
                return;
            }

            var actions = Enum.GetValues<RebaseAction>();
            for (int i = 0; i < entries.Count; i++)
            {
                int index = i;
                var entry = entries[index];
                var (label, tint) = ActionStyle(entry.Action);
                bool isDrop = entry.Action == RebaseAction.Drop;

                var cardContent = new StackPanel { Spacing = 8 };
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                row.Children.Add(new TextBlock
                {
                    Text = (index + 1).ToString(), FontFamily = GitXPalette.MonoFont, FontSize = 11,
                    Foreground = GitXPalette.TextSecondary(dark), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                });

                var actionCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(7), FontSize = 11.5 };
                foreach (var a in actions) actionCombo.Items.Add(ActionStyle(a).Label);
                actionCombo.SelectedIndex = Array.IndexOf(actions, entry.Action);
                actionCombo.SelectionChanged += (_, _) =>
                {
                    if (actionCombo.SelectedIndex < 0) return;
                    var next = actions[actionCombo.SelectedIndex];
                    entry.Action = next;
                    if (next == RebaseAction.Reword && entry.CustomMessage == null)
                        entry.CustomMessage = entry.Commit.FullMessage;
                    else if (next is not (RebaseAction.Reword or RebaseAction.Squash))
                        entry.CustomMessage = null;
                    RenderRows();
                };
                Grid.SetColumn(actionCombo, 1);
                row.Children.Add(actionCombo);

                var hashTxt = new TextBlock
                {
                    Text = entry.Commit.ShortHash, FontFamily = GitXPalette.MonoFont, FontSize = 11.5,
                    Foreground = GitXPalette.TextSecondary(dark), VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(hashTxt, 2);
                row.Children.Add(hashTxt);

                var subjectTxt = new TextBlock
                {
                    Text = entry.Commit.Subject, FontSize = 12.5,
                    TextDecorations = isDrop ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None,
                    Foreground = isDrop ? GitXPalette.TextSecondary(dark) : GitXPalette.TextPrimary(dark),
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(subjectTxt, 3);
                row.Children.Add(subjectTxt);

                var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                var upBtn = new Button { Content = "↑", IsEnabled = index > 0, Padding = new Thickness(7, 2, 7, 2), CornerRadius = new CornerRadius(6) };
                var downBtn = new Button { Content = "↓", IsEnabled = index < entries.Count - 1, Padding = new Thickness(7, 2, 7, 2), CornerRadius = new CornerRadius(6) };
                upBtn.Click += (_, _) =>
                {
                    var tmp = entries[index]; entries.RemoveAt(index); entries.Insert(index - 1, tmp); RenderRows();
                };
                downBtn.Click += (_, _) =>
                {
                    var tmp = entries[index]; entries.RemoveAt(index); entries.Insert(index + 1, tmp); RenderRows();
                };
                arrows.Children.Add(upBtn);
                arrows.Children.Add(downBtn);
                Grid.SetColumn(arrows, 4);
                row.Children.Add(arrows);

                cardContent.Children.Add(row);

                if (entry.Action is RebaseAction.Reword or RebaseAction.Squash)
                {
                    var msgBox = new TextBox
                    {
                        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52, MaxHeight = 100,
                        FontFamily = GitXPalette.MonoFont, FontSize = 11.5, CornerRadius = new CornerRadius(8),
                        Header = entry.Action == RebaseAction.Reword
                            ? T("新提交信息（将替换原提交信息）", "New commit message")
                            : T("自定义合并信息（留空则由 Git 自动拼接）", "Optional combined message (blank = Git default)"),
                        Text = entry.CustomMessage ?? (entry.Action == RebaseAction.Reword ? entry.Commit.FullMessage : "")
                    };
                    msgBox.TextChanged += (_, _) =>
                    {
                        entry.CustomMessage = msgBox.Text;
                        RefreshValidationAndCounts();
                    };
                    cardContent.Children.Add(msgBox);
                }

                listHost.Children.Add(new Border
                {
                    Background = GitXPalette.CardBrush(dark),
                    BorderBrush = GitXPalette.GetBrush(Color.FromArgb(65, tint.R, tint.G, tint.B)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 8, 10, 8),
                    Opacity = isDrop ? 0.65 : 1.0,
                    Child = cardContent
                });
            }
            RefreshValidationAndCounts();
        }

        RenderRows();
        GitXToolWindow? toolWin = null;
        resetBtn.Click += (_, _) =>
        {
            entries = original.Select(e => new RebaseEntry(e.Commit)).ToList();
            RenderRows();
        };
        cancelBtn.Click += (_, _) => toolWin?.Close();
        startBtn.Click += async (_, _) =>
        {
            var plan = new RebasePlan(rebaseSnapshot, entries, autoStashCheck.IsChecked == true);
            toolWin?.Close();
            Activate();
            await Execute(async () =>
            {
                var outcome = await currentRepo.RunInteractiveRebaseAsync(plan, lifetime.Token);
                await Load(currentRepo);
                Notice.Text = outcome switch
                {
                    RebaseOutcome.Completed => T("交互式变基已完成", "Interactive rebase completed"),
                    RebaseOutcome.PausedForConflict => T("交互式变基产生冲突，请解决后点击顶部横幅「继续变基」", "Interactive rebase paused with conflicts."),
                    _ => T("已停在 Edit 提交处，修改后点击顶部横幅「继续变基」", "Paused for Edit. Finish editing and click Continue Rebase.")
                };
            });
        };

        toolWin = CreateToolWindow(
            T($"交互式变基 — {repoName}", $"Interactive Rebase — {repoName}"),
            "\uE8AB",
            Color.FromArgb(255, 0x8B, 0x5C, 0xF6),
            root,
            width: 920,
            height: 640,
            minWidth: 720,
            minHeight: 460,
            sessionKey: sessionKey,
            closeOnEscape: false,
            onClosed: () =>
            {
                listHost.Children.Clear();
            });
    }

    private async Task RebaseOntoBranchAsync(string targetBranch)
    {
        if (repo == null) return;
        var currentRepo = repo;
        bool autoStash = snapshot?.Changes.Count > 0;
        await Execute(async () =>
        {
            var outcome = await currentRepo.RebaseOntoAsync(targetBranch, autoStash, lifetime.Token);
            await Load(currentRepo);
            Notice.Text = outcome switch
            {
                RebaseOutcome.Completed => T($"已变基到 {targetBranch}", $"Rebased onto {targetBranch}"),
                RebaseOutcome.PausedForConflict => T("变基产生冲突，请解决后继续变基", "Rebase hit conflicts. Resolve and continue."),
                _ => T("变基已暂停，完成编辑后继续变基", "Rebase paused. Finish editing and continue.")
            };
        });
    }
}
