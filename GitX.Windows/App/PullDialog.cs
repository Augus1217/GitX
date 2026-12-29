using GitX.Client;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private async Task ChoosePullSourceDialog(BranchPull choice)
    {
        var current = repo!;
        var token = lifetime.Token;
        var dark = IsDark;
        var catalog = await current.Branches(token);
        var remoteNames = choice.Remotes.Select(r => r.Name).ToArray();
        string selectedRemote = choice.PreferredRemote(catalog.Tracking);
        string? selectedRef = null;
        bool rebase = choice.Rebase;
        bool track = false;
        bool showPublishConfirm = false;
        bool working = false;
        bool closed = false;
        bool refresh = false;
        bool openChanges = false;
        string? errorMessage = null;

        var dialog = new ContentDialog
        {
            PrimaryButtonText = T("拉取", "Pull"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };
        ConfigureSheetDialog(dialog, 520);

        var branchBadge = GitXPalette.CreatePillBadge(
            choice.Local.Name,
            GitXPalette.AccentBrush(dark).Color,
            GitXPalette.AccentSoftBrush(dark).Color,
            10.5);

        var remoteCombo = Choices("", remoteNames, Math.Max(0, Array.IndexOf(remoteNames, selectedRemote)));
        remoteCombo.Header = null;

        var fetchBtn = new Button
        {
            Content = T("刷新分支", "Fetch branches"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 6, 11, 6),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        var remoteRow = new Grid { ColumnSpacing = 8 };
        remoteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        remoteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        remoteRow.Children.Add(remoteCombo);
        Grid.SetColumn(fetchBtn, 1);
        remoteRow.Children.Add(fetchBtn);

        var searchBox = new TextBox
        {
            PlaceholderText = T("搜索远程分支…", "Search remote branches…"),
            CornerRadius = new CornerRadius(8),
            FontSize = 12
        };
        var branchPicker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = T("选择远程分支", "Select remote branch")
        };

        // Inline publish prompt when no same-name remote branch exists (avoids nested ContentDialog on WinUI 3).
        var noMatchRow = new Grid { ColumnSpacing = 8, Visibility = Visibility.Collapsed };
        noMatchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        noMatchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        noMatchRow.Children.Add(new TextBlock
        {
            Text = T("未找到同名远程分支", "No matching remote branch name"),
            FontSize = 11.5,
            Foreground = GitXPalette.TextSecondary(dark),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var publishBtn = new Button
        {
            Content = T("发布当前分支…", "Publish current branch…"),
            FontSize = 11.5,
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(8),
            Background = GitXPalette.AccentSoftBrush(dark),
            Foreground = GitXPalette.AccentBrush(dark),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(publishBtn, 1);
        noMatchRow.Children.Add(publishBtn);

        var publishConfirmText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = GitXPalette.TextPrimary(dark),
            TextWrapping = TextWrapping.Wrap
        };
        var cancelPublishBtn = new Button
        {
            Content = T("取消", "Cancel"),
            FontSize = 11.5,
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(8)
        };
        var confirmPublishBtn = new Button
        {
            Content = T("发布并跟踪", "Publish and Track"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            FontSize = 11.5,
            Padding = new Thickness(12, 4, 12, 4),
            CornerRadius = new CornerRadius(8)
        };
        var publishConfirmActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancelPublishBtn, confirmPublishBtn }
        };
        var publishConfirmCard = new Border
        {
            Visibility = Visibility.Collapsed,
            Background = GitXPalette.AccentSoftBrush(dark),
            BorderBrush = GitXPalette.CardBorderBrush(dark),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = T("发布当前分支？", "Publish current branch?"),
                        FontSize = 12.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = GitXPalette.TextPrimary(dark)
                    },
                    publishConfirmText,
                    publishConfirmActions
                }
            }
        };

        var methodHost = new Border();
        var trackToggle = new ToggleSwitch { IsOn = false };

        var sourceCard = SheetCard(
            SheetFieldRow(T("远程仓库", "Remote"), remoteRow),
            SheetFieldRow(T("远程分支", "Remote Branch"), new StackPanel { Spacing = 6, Children = { searchBox, branchPicker, noMatchRow, publishConfirmCard } }));

        var optionsCard = SheetCard(
            SheetFieldRow(T("拉取方式", "Pull Method"), methodHost),
            SheetSwitchRow(
                T("拉取成功后设为上游分支", "Set as upstream after a successful pull"),
                T("默认仅本次拉取，不改变现有跟踪关系", "Pull once by default without changing tracking"),
                trackToggle));

        var warning = SheetWarningBanner(out var warningText);
        warningText.MaxLines = 4;
        SetSheetWarning(warning, warningText, null);
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };

        var bodyStack = Form(
            Note(T("当前分支未设置上游，请选择要拉取的远程分支。", "This branch has no upstream. Choose a remote branch to pull from.")),
            sourceCard,
            optionsCard);
        var scroller = new ScrollViewer
        {
            MaxHeight = Math.Clamp(Shell.ActualHeight - 330, 180, 440),
            Content = bodyStack
        };

        dialog.Content = Form(
            SheetHeader(T("选择拉取来源", "Choose Pull Source"), "", "\uE896", GitXPalette.AccentBrush(dark).Color, branchBadge),
            scroller,
            warning,
            progress);

        BranchRef[] sources = [];
        BranchRef[] filtered = [];
        bool syncingPicker = false;

        BranchRef? CurrentSelection()
        {
            if (selectedRef != null)
                return sources.FirstOrDefault(b => b.FullRef == selectedRef);
            return sources.FirstOrDefault(b => b.Name == choice.Local.Name);
        }

        void UpdateMethodControl()
        {
            methodHost.Child = SheetSegmentedControl(
                [("merge", T("合并 (Merge)", "Merge")), ("rebase", T("变基 (Rebase)", "Rebase"))],
                rebase ? "rebase" : "merge",
                key =>
                {
                    rebase = key == "rebase";
                    UpdateMethodControl();
                },
                fullWidth: true);
        }

        void UpdateWarning()
        {
            SetSheetWarning(warning, warningText, errorMessage);
            ToolTipService.SetToolTip(warningText, errorMessage);
        }

        void RefreshBranchList()
        {
            sources = catalog.Tracking.Where(b => b.Remote == selectedRemote).ToArray();
            var sameName = sources.FirstOrDefault(b => b.Name == choice.Local.Name);
            var active = CurrentSelection();
            var query = searchBox.Text.Trim();
            filtered = sources.Where(b =>
                query.Length == 0
                || b.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || b.Hash.Contains(query, StringComparison.OrdinalIgnoreCase)
                || b.Subject.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

            syncingPicker = true;
            try
            {
                branchPicker.ItemsSource = filtered
                    .Select(b => $"{b.Name}   {b.Hash[..Math.Min(8, b.Hash.Length)]}  {b.Subject}")
                    .ToArray();
                branchPicker.SelectedIndex = active == null ? -1 : Array.FindIndex(filtered, b => b.FullRef == active.FullRef);
                branchPicker.PlaceholderText = filtered.Length == 0
                    ? T("没有匹配结果", "No matches")
                    : T("选择远程分支", "Select remote branch");
            }
            finally { syncingPicker = false; }

            noMatchRow.Visibility = sameName == null ? Visibility.Visible : Visibility.Collapsed;
            if (sameName != null) showPublishConfirm = false;
            var target = $"{selectedRemote}/{choice.Local.Name}";
            publishConfirmText.Text = T(
                $"将当前提交推送到新分支 {target}，并设为上游。",
                $"Push the current commit to a new branch {target} and set it as upstream.");
            publishConfirmCard.Visibility = showPublishConfirm && sameName == null ? Visibility.Visible : Visibility.Collapsed;
            fetchBtn.IsEnabled = !working && !string.IsNullOrEmpty(selectedRemote);
            dialog.IsPrimaryButtonEnabled = !working && active != null;
            UpdateWarning();
        }

        async Task RunDialogAction(Func<Task> action, bool closeOnSuccess)
        {
            if (working || closed) return;
            working = true;
            errorMessage = null;
            dialog.IsPrimaryButtonEnabled = scroller.IsEnabled = false;
            progress.Visibility = Visibility.Visible;
            UpdateWarning();

            bool succeeded = false;
            try
            {
                await action();
                succeeded = true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                try
                {
                    var live = await current.Status(token);
                    if (live.Changes.Any(c => c.Conflict))
                    {
                        refresh = true;
                        openChanges = true;
                        working = false;
                        dialog.Hide();
                        return;
                    }
                }
                catch { }
            }
            finally
            {
                working = false;
                scroller.IsEnabled = true;
                progress.Visibility = Visibility.Collapsed;
            }

            if (closed) return;
            if (succeeded && closeOnSuccess)
            {
                refresh = true;
                dialog.Hide();
                return;
            }
            RefreshBranchList();
        }

        remoteCombo.SelectionChanged += (_, _) =>
        {
            if (remoteCombo.SelectedItem is not string nextRemote || nextRemote == selectedRemote) return;
            selectedRemote = nextRemote;
            selectedRef = null;
            track = false;
            trackToggle.IsOn = false;
            showPublishConfirm = false;
            errorMessage = null;
            RefreshBranchList();
        };
        searchBox.TextChanged += (_, _) => RefreshBranchList();
        branchPicker.SelectionChanged += (_, _) =>
        {
            if (syncingPicker) return;
            var picked = branchPicker.SelectedIndex >= 0 && branchPicker.SelectedIndex < filtered.Length
                ? filtered[branchPicker.SelectedIndex]
                : null;
            selectedRef = picked?.FullRef;
            track = false;
            trackToggle.IsOn = false;
            errorMessage = null;
            RefreshBranchList();
        };
        trackToggle.Toggled += (_, _) => track = trackToggle.IsOn;
        fetchBtn.Click += async (_, _) =>
        {
            var dest = selectedRemote;
            if (string.IsNullOrEmpty(dest)) return;
            await RunDialogAction(async () =>
            {
                await current.FetchBranches(dest, token);
                catalog = await current.Branches(token);
                refresh = true;
            }, closeOnSuccess: false);
        };
        publishBtn.Click += (_, _) =>
        {
            showPublishConfirm = true;
            RefreshBranchList();
        };
        cancelPublishBtn.Click += (_, _) =>
        {
            showPublishConfirm = false;
            RefreshBranchList();
        };
        confirmPublishBtn.Click += async (_, _) =>
        {
            var dest = selectedRemote;
            await RunDialogAction(
                () => current.SyncUntrackedBranch(choice, dest, BranchPullAction.ForPublish(), token),
                closeOnSuccess: true);
        };
        dialog.Closing += (_, args) => args.Cancel = working;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (working || CurrentSelection() is not { } targetBranch) return;
            var dest = selectedRemote;
            var useRebase = rebase;
            var shouldTrack = track;
            await RunDialogAction(
                () => current.SyncUntrackedBranch(choice, dest, BranchPullAction.ForPull(targetBranch, useRebase, shouldTrack), token),
                closeOnSuccess: true);
        };

        UpdateMethodControl();
        RefreshBranchList();

        try { await dialog.ShowAsync(); }
        finally { closed = true; }

        if (refresh)
        {
            if (openChanges) SetWorkspaceTab("changes", refresh: false);
            await Load(current);
            if (openChanges && errorMessage != null) Notice.Text = errorMessage;
        }
    }
}
