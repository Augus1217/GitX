using GitX.Client;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private void RepoBranchButtonClicked(object sender, RoutedEventArgs args)
    {
        if (repo == null || busy) return;
        var currentRepo = repo;
        var dark = IsDark;

        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft
        };
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, GitXPalette.CardBrush(dark)));
        presenterStyle.Setters.Add(new Setter(Control.BorderBrushProperty, GitXPalette.CardBorderBrush(dark)));
        presenterStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 380d));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 480d));
        flyout.FlyoutPresenterStyle = presenterStyle;

        var root = new StackPanel
        {
            Width = 354,
            Padding = new Thickness(10),
            Spacing = 6
        };

        var searchRow = new Grid { ColumnSpacing = 4 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            PlaceholderText = T("搜索本地或远程分支…", "Search local or remote branches…"),
            FontSize = UI.Body(12.5),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        var clearBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 10, Foreground = GitXPalette.TextSecondary(dark) },
            Padding = new Thickness(7, 6, 7, 6),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(7),
            Background = GitXPalette.TransparentBrush,
            BorderThickness = new Thickness(0),
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(clearBtn, T("清空搜索", "Clear search"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(clearBtn, T("清空搜索", "Clear search"));
        Grid.SetColumn(clearBtn, 1);
        searchRow.Children.Add(searchBox);
        searchRow.Children.Add(clearBtn);
        var groupingBtnHost = new Border { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(groupingBtnHost, 2);
        searchRow.Children.Add(groupingBtnHost);
        root.Children.Add(searchRow);

        var listHost = new StackPanel { Spacing = 2 };
        var scroller = new ScrollViewer
        {
            MaxHeight = 314,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listHost
        };
        root.Children.Add(scroller);

        root.Children.Add(new Border
        {
            Height = 1,
            Background = GitXPalette.BorderBrush(dark),
            Margin = new Thickness(0, 2, 0, 2)
        });

        var newBranchRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        newBranchRow.Children.Add(new FontIcon { Glyph = "\uE710", FontSize = 12, Foreground = GitXPalette.TextSecondary(dark) });
        newBranchRow.Children.Add(new TextBlock
        {
            Text = T("新建分支…", "New Branch…"),
            FontSize = UI.Body(12.5),
            Foreground = GitXPalette.TextPrimary(dark)
        });
        var newBranchBtn = new Button
        {
            Content = newBranchRow,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(8),
            Background = GitXPalette.TransparentBrush,
            BorderThickness = new Thickness(0)
        };
        newBranchBtn.Click += (_, _) =>
        {
            flyout.Hide();
            _ = Execute(() => NewBranchDialog());
        };
        root.Children.Add(newBranchBtn);

        flyout.Content = root;

        BranchCatalog? catalog = branchSnapshot?.Catalog ?? cachedBranchCatalog;
        Worktree[] trees = branchSnapshot?.Trees ?? cachedWorktrees;
        string? highlightedId = null;
        BranchTreeRow[] allRows = [];
        var rowButtons = new Dictionary<string, (Button Button, BranchRef? Branch)>(StringComparer.Ordinal);
        bool closed = false;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);

        Brush RowBackground(BranchRef? branch, bool highlighted)
        {
            if (branch?.Current == true) return GitXPalette.AccentSoftBrush(dark);
            if (highlighted) return GitXPalette.PillBrush(dark);
            return GitXPalette.TransparentBrush;
        }

        void UpdateHighlightVisuals(bool scrollToHighlighted)
        {
            foreach (var (id, (btn, branch)) in rowButtons)
            {
                bool isHighlighted = id == highlightedId;
                bool isCurrent = branch?.Current == true;
                btn.Background = RowBackground(branch, isHighlighted);
                btn.BorderThickness = new Thickness(isHighlighted && !isCurrent ? 1 : 0);
                btn.BorderBrush = isHighlighted && !isCurrent ? GitXPalette.BorderBrush(dark) : null;
                if (isHighlighted && scrollToHighlighted)
                    btn.StartBringIntoView();
            }
        }

        void RefreshGroupingButton()
        {
            groupingBtnHost.Child = BuildBranchGroupingButton(() =>
            {
                ToggleBranchGrouping();
                highlightedId = null;
                RefreshGroupingButton();
                RenderList(resetScroll: true);
            });
        }

        void RenderList(bool resetScroll)
        {
            if (closed) return;
            var query = searchBox.Text;
            var trimmed = query.Trim();
            bool searching = trimmed.Length > 0;
            clearBtn.Visibility = query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            var result = BranchSearch.Filter(catalog, query);
            bool grouped = groupBranchesByDirectory && !searching;
            var localRows = BranchTree.BuildRows(result.Local, branchFolderExpansion, grouped);
            var remoteRows = BranchTree.BuildRows(result.Remote, branchFolderExpansion, grouped);
            allRows = [.. localRows, .. remoteRows];
            if (highlightedId != null && !allRows.Any(r => r.Id == highlightedId))
                highlightedId = searching ? allRows.FirstOrDefault()?.Id : null;

            listHost.Children.Clear();
            rowButtons.Clear();

            if (allRows.Length == 0)
            {
                listHost.Children.Add(new TextBlock
                {
                    Text = catalog == null
                        ? T("正在读取分支…", "Loading branches…")
                        : !searching
                            ? T("暂无分支", "No branches")
                            : T("没有匹配的分支", "No matching branches"),
                    FontSize = UI.Detail(12),
                    Foreground = GitXPalette.TextSecondary(dark),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 14, 0, 14)
                });
                return;
            }

            const int maxPerSection = 250;
            void AddSection(string title, BranchTreeRow[] items)
            {
                if (items.Length == 0) return;
                listHost.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = UI.Detail(11),
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GitXPalette.TextSecondary(dark),
                    Margin = new Thickness(10, 6, 10, 3)
                });
                foreach (var treeRow in items.Take(maxPerSection))
                {
                    bool isHighlighted = treeRow.Id == highlightedId;
                    if (treeRow.Folder is { } folder)
                    {
                        var folderPath = folder.Path;
                        var folderBtn = BuildBranchFolderRow(treeRow, isHighlighted, () =>
                        {
                            branchFolderExpansion[folderPath] = !folder.Expanded;
                            highlightedId = folderPath;
                            if (repo != null && branchSnapshot != null && branchDrawerVisible)
                                DrawBranchDrawer(repo, branchSnapshot);
                            if (workspaceTab == "branches")
                                DrawBranchesView();
                            RenderList(resetScroll: false);
                        }, padding: new Thickness(10, Math.Max(3, UI.Row(5)), 10, Math.Max(3, UI.Row(5))));
                        rowButtons[treeRow.Id] = (folderBtn, null);
                        listHost.Children.Add(folderBtn);
                        continue;
                    }

                    var branch = treeRow.Branch!;
                    bool occupied = !branch.Current && branch.Remote == null && trees.Any(t => t.Occupies(branch.Name));
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    row.Children.Add(new TextBlock
                    {
                        Text = treeRow.Title,
                        FontSize = UI.Body(12.5),
                        FontWeight = branch.Current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                        Foreground = GitXPalette.TextPrimary(dark),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    if (occupied)
                    {
                        var wtIcon = new FontIcon
                        {
                            Glyph = "\uE8DA",
                            FontSize = 11.5,
                            Foreground = GitXPalette.TextSecondary(dark),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(wtIcon, 1);
                        row.Children.Add(wtIcon);
                    }
                    if (branch.Current)
                    {
                        var check = new FontIcon
                        {
                            Glyph = "\uE73E",
                            FontSize = 12,
                            Foreground = GitXPalette.ChangeBrush('A', dark),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(check, 2);
                        row.Children.Add(check);
                    }

                    var btn = new Button
                    {
                        Content = row,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(10, Math.Max(3, UI.Row(5)), 10, Math.Max(3, UI.Row(5))),
                        Margin = new Thickness(Math.Min(treeRow.Depth, 6) * 13, 0, 0, 0),
                        CornerRadius = new CornerRadius(8),
                        Background = RowBackground(branch, isHighlighted),
                        BorderThickness = new Thickness(isHighlighted && !branch.Current ? 1 : 0),
                        BorderBrush = isHighlighted && !branch.Current ? GitXPalette.BorderBrush(dark) : null
                    };
                    ToolTipService.SetToolTip(btn, branch.Label);
                    btn.Click += (_, _) =>
                    {
                        flyout.Hide();
                        _ = Execute(() => ActivateSwitchedBranch(branch));
                    };
                    rowButtons[treeRow.Id] = (btn, branch);
                    listHost.Children.Add(btn);
                }
                if (items.Length > maxPerSection)
                {
                    int extra = items.Length - maxPerSection;
                    listHost.Children.Add(new TextBlock
                    {
                        Text = T($"仅显示前 {maxPerSection} 项，还有 {extra} 项，请输入关键词筛选",
                                 $"Showing first {maxPerSection} of {items.Length}; type to filter"),
                        FontSize = UI.Detail(10.5),
                        Foreground = GitXPalette.TextSecondary(dark),
                        Margin = new Thickness(10, 4, 10, 4),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }

            AddSection(T("本地分支", "Local Branches"), localRows);
            AddSection(T("远程分支", "Remote Branches"), remoteRows);
            if (resetScroll) scroller.ChangeView(null, 0, null, true);
        }

        clearBtn.Click += (_, _) =>
        {
            searchBox.Text = "";
            highlightedId = null;
            searchBox.Focus(FocusState.Programmatic);
        };

        searchBox.TextChanged += (_, _) =>
        {
            var term = searchBox.Text.Trim();
            var next = BranchSearch.Filter(catalog, searchBox.Text);
            bool grouped = groupBranchesByDirectory && term.Length == 0;
            var nextAll = BranchTree.BuildRows(next.Local, branchFolderExpansion, grouped)
                .Concat(BranchTree.BuildRows(next.Remote, branchFolderExpansion, grouped))
                .ToArray();
            highlightedId = term.Length == 0 ? null : nextAll.FirstOrDefault()?.Id;
            RenderList(resetScroll: true);
        };

        searchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down)
            {
                highlightedId = BranchTree.StepHighlight(allRows, highlightedId, 1);
                UpdateHighlightVisuals(scrollToHighlighted: true);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Up)
            {
                highlightedId = BranchTree.StepHighlight(allRows, highlightedId, -1);
                UpdateHighlightVisuals(scrollToHighlighted: true);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Enter)
            {
                var target = BranchTree.SubmitTarget(allRows, searchBox.Text, highlightedId);
                if (target != null)
                {
                    e.Handled = true;
                    if (target.Folder is { } folder)
                    {
                        branchFolderExpansion[folder.Path] = !folder.Expanded;
                        highlightedId = folder.Path;
                        if (repo != null && branchSnapshot != null && branchDrawerVisible)
                            DrawBranchDrawer(repo, branchSnapshot);
                        if (workspaceTab == "branches")
                            DrawBranchesView();
                        RenderList(resetScroll: false);
                        UpdateHighlightVisuals(scrollToHighlighted: true);
                    }
                    else if (target.Branch is { } branch)
                    {
                        flyout.Hide();
                        _ = Execute(() => ActivateSwitchedBranch(branch));
                    }
                }
            }
        };

        flyout.Opened += (_, _) =>
        {
            searchBox.Focus(FocusState.Programmatic);
        };
        flyout.Closed += (_, _) =>
        {
            closed = true;
            cts.Cancel();
            flyout.Content = null;
        };

        RefreshGroupingButton();
        RenderList(resetScroll: false);
        flyout.ShowAt((FrameworkElement)sender);

        // Refresh branch and worktree metadata silently while keeping user input and focus intact.
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            using (cts)
            {
                try
                {
                    var freshCatalogTask = currentRepo.Branches(token);
                    var freshTreesTask = currentRepo.Worktrees(token);
                    await Task.WhenAll(freshCatalogTask, freshTreesTask).ConfigureAwait(false);
                    var freshCatalog = await freshCatalogTask.ConfigureAwait(false);
                    var freshTrees = await freshTreesTask.ConfigureAwait(false);
                    if (closed || token.IsCancellationRequested) return;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (closed || repo != currentRepo || token.IsCancellationRequested) return;
                        bool changed = catalog == null
                            || !freshCatalog.Local.SequenceEqual(catalog.Local)
                            || !freshCatalog.Tracking.SequenceEqual(catalog.Tracking)
                            || !freshCatalog.Remotes.SequenceEqual(catalog.Remotes)
                            || !freshTrees.SequenceEqual(trees);
                        BranchTree.RevealCurrentBranch(branchFolderExpansion, catalog, freshCatalog);
                        cachedBranchCatalog = freshCatalog;
                        cachedWorktrees = freshTrees;
                        catalog = freshCatalog;
                        trees = freshTrees;
                        if (changed) RenderList(resetScroll: false);
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch { }
            }
        });
    }

    private async Task ActivateSwitchedBranch(BranchRef branch)
    {
        if (branch.Remote != null) await ActivateRemote(branch.Label);
        else if (!branch.Current) await ActivateLocal(branch.Name);
    }
}
