using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? containingRefsCts;

    private async Task UpdateCommitContainingRefsBarAsync(Commit commit)
    {
        containingRefsCts?.Cancel();
        containingRefsCts?.Dispose();
        containingRefsCts = null;

        if (repo == null)
        {
            CommitContainingRefsBar.Children.Clear();
            CommitContainingRefsBar.Visibility = Visibility.Collapsed;
            return;
        }

        var currentRepo = repo;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        containingRefsCts = cts;
        var dark = IsDark;

        CommitContainingRefsBar.Children.Clear();
        CommitContainingRefsBar.Children.Add(new TextBlock
        {
            Text = T("正在查询包含引用…", "Checking branches & tags…"),
            FontSize = UI.Detail(10.5),
            Foreground = GitXPalette.TextSecondary(dark),
            VerticalAlignment = VerticalAlignment.Center
        });
        CommitContainingRefsBar.Visibility = Visibility.Visible;

        var currentBranch = snapshot != null && !snapshot.IsDetachedHead ? snapshot.Branch : null;
        CommitContainingRefsResult result;
        try
        {
            result = await currentRepo.QueryContainingRefsAsync(commit.Hash, currentBranch, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }

        if (cts.IsCancellationRequested || repo != currentRepo || selectedCommitHash != commit.Hash)
            return;

        CommitContainingRefsBar.Children.Clear();
        if (!result.Succeeded)
        {
            var amber = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);
            var errBtn = new Button
            {
                Padding = new Thickness(7, 2, 7, 2),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = GitXPalette.GetBrush(Color.FromArgb(90, amber.R, amber.G, amber.B)),
                Background = GitXPalette.GetBrush(Color.FromArgb(32, amber.R, amber.G, amber.B)),
                Content = new TextBlock
                {
                    Text = T("引用查询失败 · 查看详情", "Ref lookup failed · Details"),
                    FontSize = 10.5,
                    Foreground = GitXPalette.GetBrush(amber)
                }
            };
            ToolTipService.SetToolTip(errBtn, result.Error);
            errBtn.Click += async (_, _) => await Execute(() => ShowCommitContainingRefsDialogAsync(commit));
            CommitContainingRefsBar.Children.Add(errBtn);
            CommitContainingRefsBar.Visibility = Visibility.Visible;
            return;
        }

        var refs = result.Refs!;
        if (refs.IsEmpty)
        {
            var emptyBtn = new Button
            {
                Padding = new Thickness(7, 2, 7, 2),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0),
                Background = GitXPalette.PillBrush(dark),
                Content = new TextBlock
                {
                    Text = T("无分支或标签包含此提交", "Not in any branch or tag"),
                    FontSize = 10.5,
                    Foreground = GitXPalette.TextSecondary(dark)
                }
            };
            emptyBtn.Click += async (_, _) => await Execute(() => ShowCommitContainingRefsDialogAsync(commit));
            CommitContainingRefsBar.Children.Add(emptyBtn);
            CommitContainingRefsBar.Visibility = Visibility.Visible;
            return;
        }

        var green = Color.FromArgb(255, 0x10, 0xB9, 0x81);
        var amberTag = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);
        var violet = Color.FromArgb(255, 0x8B, 0x5C, 0xF6);

        var preview = refs.LocalBranches.Select(n => (Name: n, Tint: green))
            .Concat(refs.Tags.Select(n => (Name: n, Tint: amberTag)))
            .Concat(refs.RemoteBranches.Select(n => (Name: n, Tint: violet)))
            .ToArray();

        foreach (var item in preview.Take(3))
        {
            CommitContainingRefsBar.Children.Add(GitXPalette.CreatePillBadge(
                item.Name,
                item.Tint,
                Color.FromArgb(dark ? (byte)42 : (byte)28, item.Tint.R, item.Tint.G, item.Tint.B),
                10));
        }

        if (preview.Length > 3)
        {
            CommitContainingRefsBar.Children.Add(GitXPalette.CreatePillBadge(
                $"+{preview.Length - 3}",
                GitXPalette.TextSecondary(dark).Color,
                Color.FromArgb(dark ? (byte)42 : (byte)22, 128, 128, 128),
                10));
        }

        var allBtn = new Button
        {
            Content = T("查看全部", "All"),
            Padding = new Thickness(6, 1, 6, 1),
            FontSize = 10.5,
            Background = GitXPalette.TransparentBrush,
            BorderThickness = new Thickness(0),
            Foreground = GitXPalette.AccentBrush(dark),
            VerticalAlignment = VerticalAlignment.Center
        };
        allBtn.Click += async (_, _) => await Execute(() => ShowCommitContainingRefsDialogAsync(commit));
        CommitContainingRefsBar.Children.Add(allBtn);
        CommitContainingRefsBar.Visibility = Visibility.Visible;
    }

    private async Task ShowCommitContainingRefsDialogAsync(Commit commit)
    {
        if (repo == null) return;
        var currentRepo = repo;
        var dark = IsDark;
        CommitContainingRefsResult? latestResult = null;
        bool working = false;

        var dialog = new ContentDialog
        {
            CloseButtonText = T("关闭", "Close"),
            DefaultButton = ContentDialogButton.Close
        };
        ConfigureSheetDialog(dialog, 540);

        var root = new StackPanel { Spacing = 10, MinWidth = 480 };
        root.Children.Add(SheetHeader(
            T("包含此提交的分支和标签", "Branches & Tags Containing Commit"),
            $"{commit.ShortHash} · {commit.Subject}",
            "\uE8B7",
            GitXPalette.AccentBrush(dark).Color));

        var statusRow = new Grid { ColumnSpacing = 8 };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var fetchText = new TextBlock
        {
            FontSize = 11,
            Foreground = GitXPalette.TextSecondary(dark),
            VerticalAlignment = VerticalAlignment.Center
        };
        var refreshBtn = new Button { Content = T("刷新", "Refresh"), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5 };
        Grid.SetColumn(refreshBtn, 1);
        var fetchBtn = new Button { Content = T("抓取远端", "Fetch"), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5 };
        Grid.SetColumn(fetchBtn, 2);
        statusRow.Children.Add(fetchText);
        statusRow.Children.Add(refreshBtn);
        statusRow.Children.Add(fetchBtn);
        root.Children.Add(statusRow);

        var filterBox = new TextBox
        {
            PlaceholderText = T("筛选分支或标签名称…", "Filter branch or tag names…")
        };
        root.Children.Add(filterBox);

        root.Children.Add(new Border
        {
            Background = GitXPalette.PillBrush(dark),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Child = new TextBlock
            {
                Text = T(
                    "基于原提交的 Git 历史可达性查询。通过 Cherry-pick 或 Squash 引入的等价修改不会出现在此列表中，不能据此断定修复缺失。",
                    "Based on Git commit reachability. Equivalent changes applied via cherry-pick or squash will not appear here, so absence does not guarantee a fix is missing."),
                FontSize = 11,
                Foreground = GitXPalette.TextSecondary(dark),
                TextWrapping = TextWrapping.Wrap
            }
        });

        var listHost = new Border
        {
            Background = GitXPalette.CardBrush(dark),
            BorderBrush = GitXPalette.BorderBrush(dark),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(12),
            MinHeight = 200
        };
        var scroller = new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        listHost.Child = scroller;
        root.Children.Add(listHost);

        var footerSummary = new TextBlock
        {
            FontSize = 11,
            Foreground = GitXPalette.TextSecondary(dark)
        };
        root.Children.Add(footerSummary);

        void RenderResults()
        {
            if (latestResult == null)
            {
                scroller.Content = new ProgressRing { IsActive = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                footerSummary.Text = "";
                return;
            }
            if (!latestResult.Succeeded)
            {
                var errPanel = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
                errPanel.Children.Add(new TextBlock
                {
                    Text = T("查询失败", "Query Failed"),
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GitXPalette.GetBrush(Color.FromArgb(255, 0xEF, 0x44, 0x44)),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                errPanel.Children.Add(new TextBlock
                {
                    Text = latestResult.Error ?? "",
                    FontFamily = GitXPalette.MonoFont,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = GitXPalette.TextSecondary(dark)
                });
                scroller.Content = errPanel;
                footerSummary.Text = "";
                return;
            }

            var refs = latestResult.Refs!;
            fetchText.Text = refs.LastFetch is DateTime dt
                ? T($"最近抓取：{dt:g}", $"Last fetch: {dt:g}")
                : T("暂无抓取记录", "No fetch recorded");
            footerSummary.Text = T(
                $"本地 {refs.LocalBranches.Length} · 远程 {refs.RemoteBranches.Length} · 标签 {refs.Tags.Length}",
                $"Local {refs.LocalBranches.Length} · Remote {refs.RemoteBranches.Length} · Tags {refs.Tags.Length}");

            if (refs.IsEmpty)
            {
                scroller.Content = new TextBlock
                {
                    Text = T("当前没有任何本地分支、远程跟踪分支或标签包含此提交。",
                        "No local branch, remote-tracking branch, or tag contains this commit."),
                    FontSize = 12,
                    Foreground = GitXPalette.TextSecondary(dark),
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                return;
            }

            var q = filterBox.Text.Trim();
            bool Match(string s) => q.Length == 0 || s.Contains(q, StringComparison.OrdinalIgnoreCase);
            var locals = refs.LocalBranches.Where(Match).ToArray();
            var remotes = refs.RemoteBranches.Where(Match).ToArray();
            var tags = refs.Tags.Where(Match).ToArray();

            if (locals.Length == 0 && remotes.Length == 0 && tags.Length == 0)
            {
                scroller.Content = new TextBlock
                {
                    Text = T("没有匹配的分支或标签", "No matching branches or tags"),
                    FontSize = 12,
                    Foreground = GitXPalette.TextSecondary(dark),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                return;
            }

            var content = new StackPanel { Spacing = 10 };
            void AddSection(string title, Color tint, string[] items)
            {
                if (items.Length == 0) return;
                var sec = new StackPanel { Spacing = 5 };
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                head.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GitXPalette.GetBrush(tint),
                    VerticalAlignment = VerticalAlignment.Center
                });
                head.Children.Add(GitXPalette.CreatePillBadge(
                    items.Length.ToString(),
                    tint,
                    Color.FromArgb(30, tint.R, tint.G, tint.B),
                    10));
                sec.Children.Add(head);

                foreach (var name in items)
                {
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(new TextBlock
                    {
                        Text = name,
                        FontFamily = GitXPalette.MonoFont,
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        IsTextSelectionEnabled = true,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    var copyName = name;
                    var copyBtn = new Button
                    {
                        Content = new FontIcon { Glyph = "\uE8C8", FontSize = 11 },
                        Padding = new Thickness(6, 3, 6, 3),
                        Background = GitXPalette.TransparentBrush,
                        BorderThickness = new Thickness(0)
                    };
                    ToolTipService.SetToolTip(copyBtn, T("复制名称", "Copy name"));
                    copyBtn.Click += (_, _) =>
                    {
                        var pkg = new DataPackage();
                        pkg.SetText(copyName);
                        Clipboard.SetContent(pkg);
                        Notice.Text = T($"已复制：{copyName}", $"Copied: {copyName}");
                    };
                    Grid.SetColumn(copyBtn, 1);
                    row.Children.Add(copyBtn);
                    sec.Children.Add(new Border
                    {
                        Background = GitXPalette.PillBrush(dark),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(8, 4, 4, 4),
                        Child = row
                    });
                }
                content.Children.Add(sec);
            }

            AddSection(T("本地分支", "Local Branches"), Color.FromArgb(255, 0x10, 0xB9, 0x81), locals);
            AddSection(T("远程跟踪分支", "Remote Branches"), Color.FromArgb(255, 0x8B, 0x5C, 0xF6), remotes);
            AddSection(T("标签", "Tags"), Color.FromArgb(255, 0xF5, 0x9E, 0x0B), tags);
            scroller.Content = content;
        }

        async Task ReloadAsync()
        {
            if (working) return;
            working = true;
            refreshBtn.IsEnabled = fetchBtn.IsEnabled = false;
            latestResult = null;
            RenderResults();
            try
            {
                var currentBranch = snapshot != null && !snapshot.IsDetachedHead ? snapshot.Branch : null;
                latestResult = await currentRepo.QueryContainingRefsAsync(commit.Hash, currentBranch, lifetime.Token);
            }
            finally
            {
                working = false;
                refreshBtn.IsEnabled = fetchBtn.IsEnabled = true;
                RenderResults();
            }
        }

        filterBox.TextChanged += (_, _) => RenderResults();
        refreshBtn.Click += async (_, _) => await ReloadAsync();
        fetchBtn.Click += async (_, _) =>
        {
            if (working) return;
            working = true;
            refreshBtn.IsEnabled = fetchBtn.IsEnabled = false;
            try
            {
                await currentRepo.Fetch(lifetime.Token);
            }
            catch (Exception ex)
            {
                Notice.Text = ex.Message;
            }
            finally
            {
                working = false;
            }
            await ReloadAsync();
        };

        dialog.Content = root;
        _ = ReloadAsync();
        await dialog.ShowAsync();
    }

    private async Task RunWithDetachedHeadGuardAsync(
        string targetDescription,
        string? targetRevision,
        Func<Task> proceed)
    {
        if (repo == null) return;
        var currentRepo = repo;
        var eval = await currentRepo.EvaluateDetachedHeadLeaveAsync(targetDescription, targetRevision, lifetime.Token);
        if (!eval.NeedsConfirmation)
        {
            await proceed();
            return;
        }

        var dark = IsDark;
        var amber = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);
        var red = Color.FromArgb(255, 0xEF, 0x44, 0x44);

        var localBranches = await currentRepo.Names("local", lifetime.Token);
        var existingSet = new HashSet<string>(localBranches, StringComparer.OrdinalIgnoreCase);
        var suggested = eval.SuggestedBranchName;
        if (existingSet.Contains(suggested))
        {
            int suffix = 2;
            while (existingSet.Contains($"{suggested}-{suffix}")) suffix++;
            suggested = $"{suggested}-{suffix}";
        }

        var dialog = new ContentDialog
        {
            PrimaryButtonText = T("保存并切换", "Save & Switch"),
            SecondaryButtonText = eval.IsQueryFailure
                ? T("仍要继续", "Continue Anyway")
                : T("直接切换", "Leave Without Saving"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        ConfigureSheetDialog(dialog, 510);

        var body = new StackPanel { Spacing = 12, MinWidth = 450 };
        body.Children.Add(SheetHeader(
            eval.IsQueryFailure
                ? T("无法确认分离 HEAD 提交是否已被引用", "Unable to Verify Detached HEAD References")
                : T("离开分离 HEAD 前是否保存当前提交？", "Save Commit Before Leaving Detached HEAD?"),
            eval.IsQueryFailure
                ? T("引用包含关系查询失败，建议先保存分支或取消并留在当前提交。",
                    "Could not verify branch/tag containment. Save a branch or cancel to stay on this commit.")
                : T("当前提交不被任何本地分支、远程分支或标签包含，离开后可能难以找回。",
                    "No branch or tag contains this commit. Leaving without saving may make it hard to find."),
            "\uE7BA",
            amber));

        var infoStack = new StackPanel { Spacing = 4 };
        infoStack.Children.Add(new TextBlock
        {
            Text = $"{eval.ShortHash}  ·  {(string.IsNullOrEmpty(eval.Subject) ? T("（无提交说明）", "(no commit message)") : eval.Subject)}",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = T($"目标操作：{eval.TargetDescription}", $"Target action: {eval.TargetDescription}"),
            FontSize = 11.5,
            Foreground = GitXPalette.TextSecondary(dark)
        });
        body.Children.Add(SheetCard(infoStack));

        if (eval.IsQueryFailure)
        {
            var errCard = SheetWarningBanner(out var errText);
            SetSheetWarning(errCard, errText, T($"查询失败原因：{eval.QueryFailureReason}", $"Lookup failure: {eval.QueryFailureReason}"));
            body.Children.Add(errCard);
        }
        else
        {
            var recoverBox = new StackPanel { Spacing = 4 };
            recoverBox.Children.Add(new TextBlock
            {
                Text = T("如直接切换，之后可通过「Reflog 恢复」或运行以下命令找回：",
                    "If you leave without saving, recover it later via Reflog or this command:"),
                FontSize = 11.5,
                Foreground = GitXPalette.TextSecondary(dark),
                TextWrapping = TextWrapping.Wrap
            });
            recoverBox.Children.Add(new Border
            {
                Background = GitXPalette.PillBrush(dark),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 6, 9, 6),
                Child = new TextBlock
                {
                    Text = eval.RecoveryCommand,
                    FontFamily = GitXPalette.MonoFont,
                    FontSize = 11,
                    IsTextSelectionEnabled = true,
                    TextWrapping = TextWrapping.Wrap
                }
            });
            body.Children.Add(recoverBox);
        }

        var nameBox = new TextBox
        {
            Text = suggested,
            PlaceholderText = eval.SuggestedBranchName,
            FontFamily = GitXPalette.MonoFont
        };
        var continueCheck = new CheckBox
        {
            Content = T("创建分支后继续执行目标切换", "Continue switching after creating branch"),
            IsChecked = true
        };
        var errBanner = SheetWarningBanner(out var errBannerText);
        errBanner.Visibility = Visibility.Collapsed;

        continueCheck.Checked += (_, _) => dialog.PrimaryButtonText = T("保存并切换", "Save & Switch");
        continueCheck.Unchecked += (_, _) => dialog.PrimaryButtonText = T("仅保存为分支", "Save Branch");

        body.Children.Add(SheetCard(
            SheetFieldRow(T("在此提交创建保留分支", "Save Commit to New Branch"), nameBox),
            continueCheck,
            errBanner));

        dialog.Content = body;

        bool proceedAfterClose = false;
        bool savedBranch = false;
        string? savedBranchName = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var targetName = nameBox.Text.Trim();
                if (targetName.Length == 0)
                {
                    args.Cancel = true;
                    SetSheetWarning(errBanner, errBannerText, T("请输入分支名称。", "Enter a branch name."));
                    return;
                }
                try
                {
                    await currentRepo.SaveDetachedCommitAsBranchAsync(
                        targetName,
                        eval.HeadOid,
                        checkout: continueCheck.IsChecked != true,
                        token: lifetime.Token);
                    savedBranch = true;
                    savedBranchName = targetName;
                    proceedAfterClose = continueCheck.IsChecked == true;
                }
                catch (Exception ex)
                {
                    args.Cancel = true;
                    errBannerText.Foreground = GitXPalette.GetBrush(red);
                    SetSheetWarning(errBanner, errBannerText, ex.Message);
                }
            }
            finally
            {
                deferral.Complete();
            }
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            await proceed();
        }
        else if (result == ContentDialogResult.Primary && savedBranch)
        {
            if (proceedAfterClose)
            {
                try
                {
                    await proceed();
                    Notice.Text = T($"已保存至 {savedBranchName} 并完成切换", $"Saved to {savedBranchName} and switched");
                }
                catch (Exception ex)
                {
                    await Load(currentRepo);
                    Notice.Text = T($"已创建保留分支 {savedBranchName}，但继续切换失败：{ex.Message}",
                        $"Saved branch {savedBranchName}, but failed to switch: {ex.Message}");
                }
            }
            else
            {
                await Load(currentRepo);
                Notice.Text = T($"已创建保留分支 {savedBranchName}", $"Saved commit to branch {savedBranchName}");
            }
        }
    }
}
