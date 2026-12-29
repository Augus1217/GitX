using GitX.Client;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private async Task ChoosePushDestination(BranchPush plan)
    {
        var current = repo!;
        var dialog = new ContentDialog
        {
            PrimaryButtonText = T("推送", "Push"), CloseButtonText = T("取消", "Cancel"),
            IsPrimaryButtonEnabled = false
        };
        ConfigureSheetDialog(dialog, 520);
        var upstream = new RadioButton { Content = T($"推送到上游  {plan.UpstreamLabel}", $"Push to upstream  {plan.UpstreamLabel}") };
        var create = new RadioButton { Content = T($"仅新建同名远程分支  {plan.SameNameLabel}", $"Create new branch only  {plan.SameNameLabel}") };
        var tags = new CheckBox { Content = T("包含全部标签", "Include all tags") };
        var lease = new CheckBox { Content = T("带租约强制推送到上游", "Force push to upstream with lease"), IsEnabled = false };
        var warning = SheetWarningBanner(out var message);
        warning.Visibility = Visibility.Collapsed;
        var fields = SheetCard(Form(upstream, create), Form(tags, lease));
        var scroller = new ScrollViewer { Content = fields, MaxHeight = Math.Clamp(Shell.ActualHeight - 360, 140, 340) };
        dialog.Content = Form(SheetHeader(T("选择推送目标", "Choose push destination"),
            $"{plan.Local}  ·  {plan.Tip[..8]}", "\uE898", GitXPalette.AccentBrush(IsDark).Color),
            Note(T("本地和上游分支名称不同。本次推送保留原跟踪关系。", "Local and upstream names differ. This push preserves tracking.")),
            scroller, warning);
        bool sending = false;
        RejectedPushInfo? rejected = null;
        void SelectTarget(bool allowLease)
        {
            lease.IsEnabled = allowLease;
            if (!allowLease) lease.IsChecked = false;
            dialog.IsPrimaryButtonEnabled = true;
            warning.Visibility = Visibility.Collapsed;
        }
        upstream.Checked += (_, _) => SelectTarget(true);
        create.Checked += (_, _) => SelectTarget(false);
        dialog.Closing += (_, args) => args.Cancel = sending;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (sending || !dialog.IsPrimaryButtonEnabled) return;
            var target = upstream.IsChecked == true ? PushDestination.Upstream : PushDestination.CreateSameName;
            sending = true;
            dialog.IsPrimaryButtonEnabled = scroller.IsEnabled = false;
            try
            {
                await current.Push(plan, target, tags.IsChecked == true, lease.IsChecked == true);
                sending = false;
                dialog.Hide();
            }
            catch (RejectedPushException ex)
            {
                rejected = ex.Info;
                sending = false;
                dialog.Hide();
            }
            catch (Exception ex)
            {
                sending = false;
                dialog.IsPrimaryButtonEnabled = scroller.IsEnabled = true;
                SetSheetWarning(warning, message, ex.Message);
            }
        };
        await dialog.ShowAsync();
        await Load(current);
        if (rejected != null)
            await HandleRejectedPushDialog(current, rejected);
    }

    private async Task HandleRejectedPushDialog(Repository current, RejectedPushInfo rejection)
    {
        var dark = IsDark;
        var dialog = new ContentDialog
        {
            PrimaryButtonText = T("合并", "Merge"),
            SecondaryButtonText = T("变基", "Rebase"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        ConfigureSheetDialog(dialog, 500);

        Grid RefRow(string label, string value)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = GitXPalette.TextSecondary(dark),
                VerticalAlignment = VerticalAlignment.Center
            });
            var text = new TextBlock
            {
                Text = value,
                FontFamily = GitXPalette.MonoFont,
                FontSize = 12,
                Foreground = GitXPalette.TextPrimary(dark),
                HorizontalAlignment = HorizontalAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(text, value);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            return grid;
        }

        var retryToggle = new ToggleSwitch { IsOn = true };
        var warning = SheetWarningBanner(out var warningText);
        warningText.MaxLines = 4;
        SetSheetWarning(warning, warningText, null);
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };

        var infoCard = SheetCard(
            RefRow(T("拉取来源", "Pull from"), rejection.Destination),
            RefRow(T("更新本地", "Update"), rejection.Source.Local));
        var optionsCard = SheetCard(
            Note(T("合并会保留现有提交历史。变基会在远程提交之后重新应用本地提交，可能改变提交哈希。",
                   "Merge preserves existing history. Rebase replays local commits on top of the remote branch and may change commit IDs.")),
            SheetSwitchRow(
                T("更新成功后自动重新推送", "Retry push after a successful update"),
                T("仅重试当前分支一次。如有冲突，将停止推送。", "Only this branch will be retried once. Conflicts stop the push."),
                retryToggle));

        var scroller = new ScrollViewer
        {
            Content = Form(infoCard, optionsCard),
            MaxHeight = Math.Clamp(Shell.ActualHeight - 330, 160, 400)
        };
        dialog.Content = Form(
            SheetHeader(
                T("推送被拒绝", "Push Rejected"),
                T("远程分支包含本地尚未整合的提交。", "The remote branch has commits missing locally."),
                "\uE895",
                GitXPalette.AccentBrush(dark).Color),
            scroller,
            warning,
            progress);

        bool working = false;
        bool openChanges = false;
        string? conflictError = null;
        bool refreshAfterClose = false;

        async Task RunRecovery(bool rebase, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            if (working) return;
            working = true;
            SetSheetWarning(warning, warningText, null);
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = scroller.IsEnabled = false;
            progress.Visibility = Visibility.Visible;
            bool shouldRetry = retryToggle.IsOn;
            try
            {
                await current.UpdateRejectedPush(rejection, rebase, shouldRetry, lifetime.Token);
                refreshAfterClose = true;
                working = false;
                dialog.Hide();
            }
            catch (Exception ex)
            {
                refreshAfterClose = true;
                bool hasConflicts = false;
                try { hasConflicts = (await current.Status(lifetime.Token)).Changes.Any(c => c.Conflict); }
                catch { }
                working = false;
                if (hasConflicts)
                {
                    openChanges = true;
                    conflictError = ex.Message;
                    dialog.Hide();
                    return;
                }
                scroller.IsEnabled = dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = true;
                progress.Visibility = Visibility.Collapsed;
                SetSheetWarning(warning, warningText, ex.Message);
                ToolTipService.SetToolTip(warningText, ex.Message);
            }
        }

        dialog.Closing += (_, args) => args.Cancel = working;
        dialog.PrimaryButtonClick += async (_, args) => await RunRecovery(rebase: false, args);
        dialog.SecondaryButtonClick += async (_, args) => await RunRecovery(rebase: true, args);

        await dialog.ShowAsync();
        if (refreshAfterClose)
        {
            if (openChanges) SetWorkspaceTab("changes", refresh: false);
            await Load(current);
            if (openChanges && conflictError != null) Notice.Text = conflictError;
        }
    }

    private static CheckBox PushAfterCommitOption() => new()
    {
        Content = T("提交后选择推送目标", "Choose push destination after commit")
    };
}
