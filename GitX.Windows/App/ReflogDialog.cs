using GitX.Client;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private static (string Label, Color Tint) ReflogActionStyle(string kind, bool dark) => kind switch
    {
        "commit" => (T("提交", "Commit"), GitXPalette.ChangeColor('A', dark)),
        "amend" => (T("修正提交", "Amend"), Color.FromArgb(255, 0x0E, 0xA5, 0xE9)),
        "reset" => (T("重置", "Reset"), Color.FromArgb(255, 0xEF, 0x44, 0x44)),
        "rebase" => (T("变基", "Rebase"), Color.FromArgb(255, 0x8B, 0x5C, 0xF6)),
        "merge" => (T("合并", "Merge"), GitXPalette.AccentBrush(dark).Color),
        "cherryPick" => ("Cherry-pick", Color.FromArgb(255, 0xF5, 0x9E, 0x0B)),
        "checkout" => (T("切换", "Checkout"), GitXPalette.TextSecondary(dark).Color),
        "pull" => (T("拉取", "Pull"), Color.FromArgb(255, 0x06, 0xB6, 0xD4)),
        "branch" => (T("分支", "Branch"), Color.FromArgb(255, 0x14, 0xB8, 0xA6)),
        _ => (T("其他", "Other"), GitXPalette.TextSecondary(dark).Color)
    };

    private async Task OpenReflogDialog()
    {
        if (repo == null) return;
        var currentRepo = repo;
        var sessionKey = $"reflog:{currentRepo.Root}";
        if (FindToolWindow(sessionKey) is { } existing)
        {
            existing.Activate();
            return;
        }
        var repoName = State.Remember(currentRepo.Root).Name;
        var dark = IsDark;

        string selectedRef = "HEAD";
        string actionFilter = "all";
        ReflogEntry[] allEntries = [];
        ReflogEntry? activeEntry = null;

        var root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(SheetHeader(
            T("操作历史与恢复 (Reflog)", "Operation History & Recovery (Reflog)"),
            T("找回误删分支、Reset 或 Rebase 后丢失的历史提交", "Recover commits orphaned by reset, rebase, amend, or deleted branches"),
            "\uE81C", Color.FromArgb(255, 0x8B, 0x5C, 0xF6)));

        var refPicker = new ComboBox { MinWidth = 150, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center };
        refPicker.Items.Add("HEAD");
        try
        {
            var branches = await currentRepo.Names("local", lifetime.Token);
            foreach (var b in branches) refPicker.Items.Add(b);
        }
        catch { }
        refPicker.SelectedIndex = 0;
        Grid.SetColumn(refPicker, 1);
        header.Children.Add(refPicker);

        var refreshBtn = new Button { Content = T("刷新", "Refresh"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(refreshBtn, 2);
        header.Children.Add(refreshBtn);
        root.Children.Add(header);

        // Filter row
        var filterRow = new Grid { ColumnSpacing = 10 };
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });

        var segHost = new Border();
        var searchBox = new TextBox { PlaceholderText = T("搜索操作、提交或 Hash…", "Search action, commit, or hash…"), CornerRadius = new CornerRadius(8), FontSize = 12 };
        filterRow.Children.Add(segHost);
        Grid.SetColumn(searchBox, 2);
        filterRow.Children.Add(searchBox);
        Grid.SetRow(filterRow, 1);
        root.Children.Add(filterRow);

        // Body
        var body = new Grid { ColumnSpacing = 12 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCard = new Border
        {
            Background = GitXPalette.CardBrush(dark), BorderBrush = GitXPalette.BorderBrush(dark),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(8)
        };
        var leftList = new StackPanel { Spacing = 3 };
        leftCard.Child = new ScrollViewer { Content = leftList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(leftCard);

        var rightPane = new Grid { RowSpacing = 10 };
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var summaryCard = new Border
        {
            Background = GitXPalette.CardBrush(dark), BorderBrush = GitXPalette.BorderBrush(dark),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12)
        };
        var previewSplit = new Grid { ColumnSpacing = 10 };
        previewSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        previewSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var filesList = new ListView();
        var filesCard = new Border
        {
            Background = GitXPalette.CardBrush(dark), BorderBrush = GitXPalette.BorderBrush(dark),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(8),
            Child = filesList
        };
        var diffHost = new Border
        {
            Background = GitXPalette.CardBrush(dark), BorderBrush = GitXPalette.BorderBrush(dark),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10)
        };
        previewSplit.Children.Add(filesCard);
        Grid.SetColumn(diffHost, 1);
        previewSplit.Children.Add(diffHost);

        rightPane.Children.Add(summaryCard);
        Grid.SetRow(previewSplit, 1);
        rightPane.Children.Add(previewSplit);
        Grid.SetColumn(rightPane, 1);
        body.Children.Add(rightPane);
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        GitXToolWindow? toolWin = null;
        Func<Task>? reloadReflog = null;

        async Task ShowEntryDetail(ReflogEntry entry)
        {
            activeEntry = entry;
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(new TextBlock { Text = $"{entry.Selector}  ·  {entry.ShortHash}  ·  {entry.Subject}", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var dt = DateTimeOffset.FromUnixTimeSeconds(entry.ActionTimestamp).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            stack.Children.Add(new TextBlock { Text = $"{entry.Author}  ·  {dt}  ·  {entry.Message}", FontSize = 11, Foreground = GitXPalette.TextSecondary(dark), TextTrimming = TextTrimming.CharacterEllipsis });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var recoverBtn = new Button
            {
                Content = T("创建恢复分支…", "Recover as Branch…"),
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 5), FontSize = 11.5
            };
            recoverBtn.Click += async (_, _) =>
            {
                var target = entry;
                var nameBox = new TextBox { Header = T("新分支名称", "Recovery Branch Name"), Text = $"recover/{target.ShortHash}", FontFamily = GitXPalette.MonoFont };
                var checkoutToggle = new ToggleSwitch { IsOn = true, Header = T("创建后立即切换", "Checkout after creating") };
                if (await Ask(T("创建恢复分支", "Create Recovery Branch"), Form(nameBox, checkoutToggle), T("创建", "Create"), toolWin?.RootElement.XamlRoot))
                {
                    var targetName = nameBox.Text;
                    bool doCheckout = checkoutToggle.IsOn;
                    await Execute(async () =>
                    {
                        if (doCheckout)
                            await RunWithDetachedHeadGuardAsync(targetName, target.Hash,
                                () => RunGit(() => currentRepo.RecoverCommitAsBranchAsync(targetName, target.Hash, true)));
                        else
                            await RunGit(() => currentRepo.RecoverCommitAsBranchAsync(targetName, target.Hash, false));
                        if (reloadReflog != null) await reloadReflog();
                    });
                }
            };
            var compareBtn = new Button { Content = T("与 HEAD 对比", "Compare vs HEAD"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5 };
            compareBtn.Click += async (_, _) =>
            {
                var target = entry;
                await Execute(() => ShowCompareResult(
                    new CompareEndpoint("commit", target.Hash, $"{target.ShortHash}  {target.Subject}"),
                    new CompareEndpoint("branch", snapshot?.Branch ?? "HEAD", snapshot?.Branch ?? "HEAD"),
                    false));
            };
            var pickBtn = new Button { Content = "Cherry-pick", CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5 };
            pickBtn.Click += async (_, _) =>
            {
                var hash = entry.Hash;
                await Execute(async () =>
                {
                    await RunGit(() => currentRepo.Action("pick", hash));
                    if (reloadReflog != null) await reloadReflog();
                });
            };
            var locateBtn = new Button { Content = T("在历史中定位", "Locate"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5 };
            locateBtn.Click += async (_, _) =>
            {
                var hash = entry.Hash;
                Activate();
                await Execute(() => JumpToCommitAsync(hash));
            };
            actions.Children.Add(recoverBtn);
            actions.Children.Add(compareBtn);
            actions.Children.Add(pickBtn);
            actions.Children.Add(locateBtn);
            stack.Children.Add(actions);
            summaryCard.Child = stack;

            filesList.Items.Clear();
            diffHost.Child = new ProgressRing { IsActive = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            try
            {
                var files = await currentRepo.CommitFiles(entry.Hash, lifetime.Token);
                foreach (var f in files)
                    filesList.Items.Add(new ListViewItem { Content = new TextBlock { Text = $"{f.Status}  {f.Path}", FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = f });
                if (files.Length > 0) filesList.SelectedIndex = 0;
                else diffHost.Child = Note(T("无文件变更", "No file changes"));
            }
            catch (Exception ex) { diffHost.Child = Note(ex.Message); }
        }

        filesList.SelectionChanged += async (_, _) =>
        {
            if (activeEntry == null || filesList.SelectedItem is not ListViewItem lvi || lvi.Tag is not CompareFile cf) return;
            diffHost.Child = new ProgressRing { IsActive = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            try
            {
                if (ImageDiffSource.ForCommitFile(activeEntry.Hash, cf.Path, cf.OldPath, cf.Status) is { } imgSource)
                {
                    diffHost.Child = await BuildImageDiffPanelAsync(currentRepo, imgSource, lifetime.Token);
                }
                else
                {
                    var lines = await currentRepo.PreviewCommitFile(activeEntry.Hash, cf.Path, cf.OldPath, lifetime.Token);
                    diffHost.Child = new ScrollViewer
                    {
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new ItemsRepeater
                        {
                            ItemsSource = lines.Select(l => new LineItem(l)).ToArray(),
                            ItemTemplate = (DataTemplate)Application.Current.Resources["GitXDiffLineTemplate"]
                        }
                    };
                }
            }
            catch (Exception ex) { diffHost.Child = Note(ex.Message); }
        };

        void RenderList()
        {
            leftList.Children.Clear();
            leftList.Children.Add(new TextBlock
            {
                Text = T("Reflog 仅覆盖已提交历史，无法恢复已丢弃的未提交改动。", "Reflog covers existing commits only; discarded uncommitted edits cannot be restored."),
                FontSize = 10.5, Foreground = GitXPalette.TextSecondary(dark), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 2, 4, 6)
            });

            var q = searchBox.Text.Trim();
            var filtered = allEntries.Where(e =>
            {
                bool matchKind = actionFilter switch
                {
                    "commit" => e.ActionKind is "commit" or "amend",
                    "reset" => e.ActionKind == "reset",
                    "rebase" => e.ActionKind == "rebase",
                    "checkout" => e.ActionKind == "checkout",
                    "merge" => e.ActionKind == "merge",
                    _ => true
                };
                if (!matchKind) return false;
                if (q.Length == 0) return true;
                return e.Message.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || e.Subject.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || e.Hash.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || e.Selector.Contains(q, StringComparison.OrdinalIgnoreCase);
            }).ToArray();

            foreach (var entry in filtered)
            {
                var captured = entry;
                var (kindLabel, tint) = ReflogActionStyle(entry.ActionKind, dark);
                bool selected = activeEntry?.Hash == entry.Hash && activeEntry?.Selector == entry.Selector;
                var timeStr = DateTimeOffset.FromUnixTimeSeconds(entry.ActionTimestamp).ToLocalTime().ToString("MM-dd HH:mm");

                var row = new StackPanel { Spacing = 2 };
                var top = new Grid { ColumnSpacing = 6 };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.Children.Add(GitXPalette.CreatePillBadge(kindLabel, tint, Color.FromArgb(dark ? (byte)42 : (byte)26, tint.R, tint.G, tint.B), 9.5));
                var selTxt = new TextBlock { Text = entry.Selector, FontFamily = GitXPalette.MonoFont, FontSize = 10, Foreground = GitXPalette.TextSecondary(dark), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(selTxt, 1);
                top.Children.Add(selTxt);
                var tmTxt = new TextBlock { Text = timeStr, FontFamily = GitXPalette.MonoFont, FontSize = 10, Foreground = GitXPalette.TextSecondary(dark), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(tmTxt, 2);
                top.Children.Add(tmTxt);
                row.Children.Add(top);
                row.Children.Add(new TextBlock { Text = entry.DetailText, FontSize = 12, FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(new TextBlock { Text = $"{entry.ShortHash}  ·  {entry.Subject}", FontSize = 10.5, Foreground = GitXPalette.TextSecondary(dark), TextTrimming = TextTrimming.CharacterEllipsis });

                var btn = new Button
                {
                    Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(selected ? 1 : 0),
                    BorderBrush = selected ? GitXPalette.AccentBrush(dark) : null,
                    Background = selected ? GitXPalette.AccentSoftBrush(dark) : GitXPalette.TransparentBrush
                };
                btn.Click += async (_, _) => { await ShowEntryDetail(captured); RenderList(); };
                leftList.Children.Add(btn);
            }
        }

        void RenderFilterBar()
        {
            segHost.Child = SheetSegmentedControl(
                [("all", T("全部", "All")), ("commit", T("提交", "Commit")), ("reset", T("重置", "Reset")), ("rebase", T("变基", "Rebase")), ("checkout", T("切换", "Checkout")), ("merge", T("合并", "Merge"))],
                actionFilter,
                picked => { actionFilter = picked; RenderFilterBar(); RenderList(); },
                fullWidth: false);
        }

        async Task ReloadAsync()
        {
            allEntries = await currentRepo.ReflogAsync(selectedRef, 200, 0, lifetime.Token);
            activeEntry = allEntries.FirstOrDefault();
            RenderList();
            if (activeEntry != null) await ShowEntryDetail(activeEntry);
            else
            {
                summaryCard.Child = Note(T("没有找到 Reflog 记录", "No reflog entries"));
                filesList.Items.Clear();
                diffHost.Child = null;
            }
        }

        refPicker.SelectionChanged += async (_, _) =>
        {
            if (refPicker.SelectedItem is string s) { selectedRef = s; await ReloadAsync(); }
        };
        refreshBtn.Click += async (_, _) => await ReloadAsync();
        searchBox.TextChanged += (_, _) => RenderList();

        reloadReflog = ReloadAsync;
        RenderFilterBar();
        toolWin = CreateToolWindow(
            T($"操作历史与恢复 — {repoName}", $"Reflog — {repoName}"),
            "\uE81C",
            Color.FromArgb(255, 0x8B, 0x5C, 0xF6),
            root,
            width: 1140,
            height: 740,
            minWidth: 760,
            minHeight: 480,
            sessionKey: sessionKey,
            closeOnEscape: true,
            onClosed: () =>
            {
                leftList.Children.Clear();
                filesList.Items.Clear();
                diffHost.Child = null;
                allEntries = [];
                activeEntry = null;
            });
        _ = ReloadAsync();
    }
}
