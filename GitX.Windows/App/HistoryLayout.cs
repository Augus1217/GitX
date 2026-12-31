using GitX.Client;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private bool vSplitDragging;
    private bool hSplitDragging;
    private double vSplitStartY;
    private double vSplitStartFraction = Project.DefaultHistoryGraphFraction;
    private double vSplitCurrentFraction = Project.DefaultHistoryGraphFraction;
    private double hSplitStartX;
    private double hSplitStartWidth = Project.DefaultHistoryFileListWidth;
    private double hSplitCurrentWidth = Project.DefaultHistoryFileListWidth;
    private Commit? jumpedCommit;
    private string? previousSelectedCommitHash;

    private readonly HistoryRowLayoutModel historyColumnLayout = new();
    private readonly HistoryGraphScrollState graphScrollState = new();
    private int historyLaneCount = 2;
    private ResolvedHistoryColumnWidths currentHistoryColumns = new(88, 400, 84, 118, 88, 88);
    private uint? columnDragPointer;
    private HistoryTableColumn? columnDragTarget;
    private double columnDragStartX;
    private double columnDragStartWidth;
    private bool columnDragMoved;
    private HistoryTableColumnPreferences? liveColumnWidths;
    private HistoryTableColumn? hoveredResizeColumn;
    private readonly Dictionary<HistoryTableColumn, (HorizontalResizeHandle Handle, Border Pill)> columnResizeHandles = [];
    private bool graphScrollbarHovered;
    private uint? graphScrollbarDragPointer;
    private double graphScrollbarDragStartX;
    private double graphScrollbarDragStartOffset;

    private Project? CurrentHistoryProject => repo != null ? ActiveProject : null;

    private string CurrentHistoryFocus() => CurrentHistoryProject?.NormalizedHistoryFocus() ?? "both";

    private void UpdateHistoryFocusStyles()
    {
        var dark = IsDark;
        var focus = CurrentHistoryFocus();
        void StyleFocus(Button btn, bool active)
        {
            btn.Background = active ? GitXPalette.CardBrush(dark) : GitXPalette.TransparentBrush;
            btn.Foreground = active ? GitXPalette.TextPrimary(dark) : GitXPalette.TextSecondary(dark);
            btn.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
        StyleFocus(FocusGraphBtn, focus == "graph");
        StyleFocus(FocusSplitBtn, focus == "both");
        StyleFocus(FocusDetailsBtn, focus == "details");
    }

    private void ApplyHistoryLayout()
    {
        var proj = CurrentHistoryProject;
        var focus = proj?.NormalizedHistoryFocus() ?? "both";
        var frac = proj?.EffectiveHistoryGraphFraction() ?? Project.DefaultHistoryGraphFraction;
        var fileW = proj?.EffectiveHistoryFileListWidth() ?? Project.DefaultHistoryFileListWidth;

        HistoryFocusBar.Visibility = topMode == "workspace" && workspaceTab == "history"
            ? Visibility.Visible : Visibility.Collapsed;

        switch (focus)
        {
            case "graph":
                HistoryGraphCard.Visibility = Visibility.Visible;
                HistoryVSplitter.Visibility = Visibility.Collapsed;
                HistoryDetailsGrid.Visibility = Visibility.Collapsed;
                HistoryGraphRow.Height = new GridLength(1, GridUnitType.Star);
                HistoryVSplitterRow.Height = new GridLength(0);
                HistoryDetailsRow.Height = new GridLength(0);
                break;
            case "details":
                HistoryGraphCard.Visibility = Visibility.Collapsed;
                HistoryVSplitter.Visibility = Visibility.Collapsed;
                HistoryDetailsGrid.Visibility = Visibility.Visible;
                HistoryGraphRow.Height = new GridLength(0);
                HistoryVSplitterRow.Height = new GridLength(0);
                HistoryDetailsRow.Height = new GridLength(1, GridUnitType.Star);
                break;
            default:
                HistoryGraphCard.Visibility = Visibility.Visible;
                HistoryVSplitter.Visibility = Visibility.Visible;
                HistoryDetailsGrid.Visibility = Visibility.Visible;
                HistoryGraphRow.Height = new GridLength(frac, GridUnitType.Star);
                HistoryVSplitterRow.Height = new GridLength(12);
                HistoryDetailsRow.Height = new GridLength(1.0 - frac, GridUnitType.Star);
                break;
        }

        CommitFilesCol.Width = new GridLength(fileW);
        UpdateHistoryFocusStyles();
        UpdateBackToSplitVisibility();
        UpdateHistoryColumnLayout();
    }

    private Color HistoryAccentColor() =>
        repo != null
            ? GitXPalette.RepoBadgeColor(State.Remember(repo.Root).Name)
            : GitXPalette.AccentBrush(IsDark).Color;

    private double HistoryCardMeasureWidth() =>
        HistoryTableHost.ActualWidth > 1
            ? HistoryTableHost.ActualWidth
            : (HistoryGraphCard.ActualWidth > 28 ? HistoryGraphCard.ActualWidth - 28 : 900.0);

    private void InitializeHistoryColumnHandles()
    {
        if (columnResizeHandles.Count > 0) return;
        historyColumnLayout.HorizontalWheelHandler = HandleHistoryGraphWheel;
        HistoryHeaderBorder.SizeChanged += (_, _) => UpdateHistoryColumnLayout();

        foreach (HistoryTableColumn column in Enum.GetValues<HistoryTableColumn>())
        {
            var col = column;
            var pill = new Border
            {
                Width = 1,
                Height = 12,
                CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var handle = new HorizontalResizeHandle
            {
                Width = 12,
                Background = GitXPalette.TransparentBrush
            };
            handle.Children.Add(pill);
            handle.PointerEntered += (_, _) =>
            {
                hoveredResizeColumn = col;
                UpdateHistoryColumnHandleStyles();
            };
            handle.PointerExited += (_, _) =>
            {
                if (hoveredResizeColumn == col) hoveredResizeColumn = null;
                UpdateHistoryColumnHandleStyles();
            };
            handle.PointerPressed += (_, args) => HistoryColumnHandlePressed(col, handle, args);
            handle.PointerMoved += (_, args) => HistoryColumnHandleMoved(col, args);
            handle.PointerReleased += (_, args) => HistoryColumnHandleReleased(col, handle, args);
            handle.PointerCaptureLost += (_, args) => HistoryColumnHandleLost(col, args);
            handle.PointerCanceled += (_, args) => HistoryColumnHandleLost(col, args);
            handle.DoubleTapped += (_, args) => HistoryColumnHandleDoubleTapped(col, args);

            columnResizeHandles[col] = (handle, pill);
            HistoryHeaderHandlesCanvas.Children.Add(handle);
        }
        UpdateHistoryColumnTooltips();
        UpdateHistoryColumnLayout();
    }

    private void UpdateHistoryColumnTooltips()
    {
        foreach (var (col, (handle, _)) in columnResizeHandles)
        {
            string tip = col switch
            {
                HistoryTableColumn.Graph => T("拖拽调整图表列宽，双击恢复默认", "Drag to resize Graph column, double-click to reset"),
                HistoryTableColumn.Commit => T("拖拽调整提交列宽，双击恢复默认", "Drag to resize Commit column, double-click to reset"),
                HistoryTableColumn.Author => T("拖拽调整作者列宽，双击恢复默认", "Drag to resize Author column, double-click to reset"),
                HistoryTableColumn.Date => T("拖拽调整时间列宽，双击恢复默认", "Drag to resize Date column, double-click to reset"),
                _ => ""
            };
            ToolTipService.SetToolTip(handle, tip);
        }
        ToolTipService.SetToolTip(
            HistoryGraphScrollbarRow,
            T("横向滚动或拖动滚动条查看全部图表分支", "Scroll horizontally or drag the bar to view all graph lanes"));
    }

    private void UpdateHistoryColumnHandleStyles()
    {
        var dark = IsDark;
        var accent = HistoryAccentColor();
        foreach (var (col, (_, pill)) in columnResizeHandles)
        {
            bool dragging = columnDragTarget == col && columnDragMoved;
            bool hovering = hoveredResizeColumn == col;
            pill.Width = dragging ? 2.5 : (hovering ? 2 : 1);
            pill.Height = dragging ? 18 : (hovering ? 16 : 12);
            pill.Background = dragging
                ? GitXPalette.GetBrush(accent)
                : hovering
                    ? GitXPalette.GetBrush(dark ? Color.FromArgb(115, 255, 255, 255) : Color.FromArgb(77, 0, 0, 0))
                    : GitXPalette.GetBrush(dark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0));
        }
    }

    private void UpdateHistoryColumnLayout()
    {
        double cardWidth = HistoryCardMeasureWidth();
        bool isCompact = HistoryTableColumnLayout.IsCompact(cardWidth);
        var prefs = liveColumnWidths ?? HistoryTableColumnPreferences.FromProject(CurrentHistoryProject);
        var resolved = HistoryTableColumnLayout.Resolve(cardWidth, isCompact, UI.Detail(11), historyLaneCount, prefs);
        currentHistoryColumns = resolved;

        ColGraphCol.Width = new GridLength(resolved.Graph);
        ColHashCol.Width = new GridLength(resolved.Commit);
        ColAuthorCol.Width = new GridLength(resolved.Author);
        ColTimeCol.Width = new GridLength(resolved.Date);

        historyColumnLayout.Apply(resolved);
        graphScrollState.Clamp(resolved.MaxGraphScrollOffset);
        historyColumnLayout.UpdateScrollOffset(graphScrollState.Offset);

        double headerHeight = Math.Max(22, HistoryHeaderBorder.ActualHeight);
        foreach (var (col, (handle, _)) in columnResizeHandles)
        {
            double handleX = HistoryTableColumnLayout.GuideX(col, resolved, cardWidth);
            handle.Height = headerHeight;
            Canvas.SetLeft(handle, handleX - 6);
            Canvas.SetTop(handle, 0);
        }
        UpdateHistoryColumnHandleStyles();
        UpdateHistoryGraphScrollVisuals();

        if (columnDragMoved && columnDragTarget is HistoryTableColumn activeCol)
        {
            var accent = HistoryAccentColor();
            double guideX = HistoryTableColumnLayout.GuideX(activeCol, resolved, cardWidth);
            double scrollbarReserve = HistoryGraphScrollbarRow.Visibility == Visibility.Visible ? 16 : 0;
            HistoryColumnDragGuide.Height = Math.Max(0, HistoryTableHost.ActualHeight - scrollbarReserve);
            HistoryColumnDragGuide.Background = GitXPalette.GetBrush(Color.FromArgb(115, accent.R, accent.G, accent.B));
            Canvas.SetLeft(HistoryColumnDragGuide, guideX);
            Canvas.SetTop(HistoryColumnDragGuide, 0);
            HistoryColumnDragGuideCanvas.Visibility = Visibility.Visible;
        }
        else
        {
            HistoryColumnDragGuideCanvas.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateHistoryGraphScrollVisuals()
    {
        var dark = IsDark;
        var resolved = currentHistoryColumns;
        double maxOffset = resolved.MaxGraphScrollOffset;
        double offset = Math.Clamp(graphScrollState.Offset, 0, maxOffset);
        bool hasOverflow = maxOffset > 0.5;

        HistoryGraphOverflowHost.Width = resolved.Graph;
        HistoryGraphOverflowHost.Visibility = hasOverflow ? Visibility.Visible : Visibility.Collapsed;
        if (hasOverflow)
        {
            var surface = GitXPalette.CardBrush(dark).Color;
            bool hasLeft = offset > 0.5;
            bool hasRight = offset < maxOffset - 0.5;
            HistoryGraphFadeLeft.Visibility = hasLeft ? Visibility.Visible : Visibility.Collapsed;
            HistoryGraphFadeRight.Visibility = hasRight ? Visibility.Visible : Visibility.Collapsed;
            if (hasLeft)
            {
                HistoryGraphFadeLeft.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(235, surface.R, surface.G, surface.B), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0, surface.R, surface.G, surface.B), Offset = 1 }
                    }
                };
            }
            if (hasRight)
            {
                HistoryGraphFadeRight.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0, surface.R, surface.G, surface.B), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(235, surface.R, surface.G, surface.B), Offset = 1 }
                    }
                };
            }
        }

        if (!hasOverflow)
        {
            HistoryGraphScrollbarRow.Visibility = Visibility.Collapsed;
            return;
        }

        HistoryGraphScrollbarRow.Visibility = Visibility.Visible;
        HistoryGraphScrollbarRow.Width = resolved.Graph;
        double trackWidth = Math.Max(1, resolved.Graph);
        double thumbWidth = Math.Min(trackWidth, Math.Max(24, trackWidth * (resolved.Graph / Math.Max(resolved.Graph, resolved.GraphContentWidth))));
        double travel = Math.Max(0, trackWidth - thumbWidth);
        double thumbX = maxOffset > 0 ? travel * (offset / maxOffset) : 0;
        bool dragging = graphScrollbarDragPointer != null;
        double barHeight = (graphScrollbarHovered || dragging) ? 6.0 : 4.5;
        double barRadius = barHeight / 2.0;

        HistoryGraphScrollTrack.Height = barHeight;
        HistoryGraphScrollTrack.CornerRadius = new CornerRadius(barRadius);
        HistoryGraphScrollTrack.Background = GitXPalette.GetBrush(
            dark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0));

        HistoryGraphScrollThumb.Width = thumbWidth;
        HistoryGraphScrollThumb.Height = barHeight;
        HistoryGraphScrollThumb.CornerRadius = new CornerRadius(barRadius);
        HistoryGraphScrollThumb.Background = dragging
            ? GitXPalette.GetBrush(HistoryAccentColor())
            : graphScrollbarHovered
                ? GitXPalette.GetBrush(dark ? Color.FromArgb(118, 255, 255, 255) : Color.FromArgb(87, 0, 0, 0))
                : GitXPalette.GetBrush(dark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(46, 0, 0, 0));
        Canvas.SetLeft(HistoryGraphScrollThumb, thumbX);
        Canvas.SetTop(HistoryGraphScrollThumb, (14.0 - barHeight) / 2.0);
    }

    private bool HandleHistoryGraphWheel(double offsetDelta)
    {
        double maxOffset = currentHistoryColumns.MaxGraphScrollOffset;
        if (maxOffset <= 0.5) return false;
        if (graphScrollState.ScrollBy(offsetDelta, maxOffset))
        {
            historyColumnLayout.UpdateScrollOffset(graphScrollState.Offset);
            UpdateHistoryGraphScrollVisuals();
        }
        return true;
    }

    private void HistoryGraphHeaderWheelChanged(object sender, PointerRoutedEventArgs args) =>
        historyColumnLayout.HandlePointerWheel((UIElement)sender, args);

    private void HistoryTableSizeChanged(object sender, SizeChangedEventArgs args) =>
        UpdateHistoryColumnLayout();

    private void CancelHistoryColumnDrag()
    {
        if (columnDragTarget is HistoryTableColumn col && columnResizeHandles.TryGetValue(col, out var entry))
            entry.Handle.ReleasePointerCaptures();
        columnDragPointer = null;
        columnDragTarget = null;
        columnDragMoved = false;
        liveColumnWidths = null;
        HistoryColumnDragGuideCanvas.Visibility = Visibility.Collapsed;
        UpdateHistoryColumnHandleStyles();
    }

    private void HistoryColumnHandlePressed(HistoryTableColumn column, HorizontalResizeHandle handle, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(HistoryTableHost);
        if (columnDragPointer != null || !point.Properties.IsLeftButtonPressed || !handle.CapturePointer(args.Pointer))
            return;
        columnDragPointer = args.Pointer.PointerId;
        columnDragTarget = column;
        columnDragStartX = point.Position.X;
        columnDragStartWidth = currentHistoryColumns.WidthFor(column);
        columnDragMoved = false;
        liveColumnWidths = HistoryTableColumnPreferences.FromProject(CurrentHistoryProject);
        args.Handled = true;
    }

    private void HistoryColumnHandleMoved(HistoryTableColumn column, PointerRoutedEventArgs args)
    {
        if (columnDragPointer != args.Pointer.PointerId || columnDragTarget != column) return;
        double deltaX = args.GetCurrentPoint(HistoryTableHost).Position.X - columnDragStartX;
        if (!columnDragMoved && Math.Abs(deltaX) < 1.0) return;
        columnDragMoved = true;

        double cardWidth = HistoryCardMeasureWidth();
        bool isCompact = HistoryTableColumnLayout.IsCompact(cardWidth);
        double nextWidth = HistoryTableColumnLayout.ClampedDraggedWidth(
            column, columnDragStartWidth, deltaX, currentHistoryColumns, cardWidth, isCompact);
        var basePrefs = liveColumnWidths ?? HistoryTableColumnPreferences.FromProject(CurrentHistoryProject);
        liveColumnWidths = basePrefs.With(column, nextWidth);
        UpdateHistoryColumnLayout();
        args.Handled = true;
    }

    private void HistoryColumnHandleReleased(HistoryTableColumn column, HorizontalResizeHandle handle, PointerRoutedEventArgs args)
    {
        if (columnDragPointer != args.Pointer.PointerId || columnDragTarget != column) return;
        bool didMove = columnDragMoved;
        var pendingPrefs = liveColumnWidths;
        handle.ReleasePointerCaptures();
        columnDragPointer = null;
        columnDragTarget = null;
        columnDragMoved = false;
        liveColumnWidths = null;

        if (didMove && pendingPrefs != null && CurrentHistoryProject is Project project)
        {
            pendingPrefs.ApplyTo(project);
            Save();
        }
        UpdateHistoryColumnLayout();
        args.Handled = true;
    }

    private void HistoryColumnHandleLost(HistoryTableColumn column, PointerRoutedEventArgs args)
    {
        if (columnDragPointer == args.Pointer.PointerId && columnDragTarget == column)
        {
            CancelHistoryColumnDrag();
            UpdateHistoryColumnLayout();
        }
    }

    private void HistoryColumnHandleDoubleTapped(HistoryTableColumn column, DoubleTappedRoutedEventArgs args)
    {
        CancelHistoryColumnDrag();
        if (CurrentHistoryProject is Project project)
        {
            var reset = HistoryTableColumnPreferences.FromProject(project).With(column, null);
            reset.ApplyTo(project);
            Save();
        }
        UpdateHistoryColumnLayout();
        Notice.Text = column switch
        {
            HistoryTableColumn.Graph => T("已恢复图表列默认宽度", "Reset Graph column width"),
            HistoryTableColumn.Commit => T("已恢复提交列默认宽度", "Reset Commit column width"),
            HistoryTableColumn.Author => T("已恢复作者列默认宽度", "Reset Author column width"),
            HistoryTableColumn.Date => T("已恢复时间列默认宽度", "Reset Date column width"),
            _ => ""
        };
        args.Handled = true;
    }

    private void HistoryGraphScrollbarEntered(object sender, PointerRoutedEventArgs args)
    {
        graphScrollbarHovered = true;
        UpdateHistoryGraphScrollVisuals();
    }

    private void HistoryGraphScrollbarExited(object sender, PointerRoutedEventArgs args)
    {
        graphScrollbarHovered = false;
        UpdateHistoryGraphScrollVisuals();
    }

    private void HistoryGraphScrollbarPressed(object sender, PointerRoutedEventArgs args)
    {
        var maxOffset = currentHistoryColumns.MaxGraphScrollOffset;
        if (maxOffset <= 0.5 || graphScrollbarDragPointer != null) return;
        var point = args.GetCurrentPoint(HistoryGraphScrollbarRow);
        if (!point.Properties.IsLeftButtonPressed || !HistoryGraphScrollbarRow.CapturePointer(args.Pointer))
            return;

        double trackWidth = Math.Max(1, currentHistoryColumns.Graph);
        double thumbWidth = Math.Min(trackWidth, Math.Max(24, trackWidth * (currentHistoryColumns.Graph / Math.Max(currentHistoryColumns.Graph, currentHistoryColumns.GraphContentWidth))));
        double travel = Math.Max(0, trackWidth - thumbWidth);
        double currentOffset = Math.Clamp(graphScrollState.Offset, 0, maxOffset);
        double thumbX = travel * (currentOffset / maxOffset);

        graphScrollbarDragPointer = args.Pointer.PointerId;
        graphScrollbarDragStartX = point.Position.X;
        if (point.Position.X >= thumbX && point.Position.X <= thumbX + thumbWidth)
        {
            graphScrollbarDragStartOffset = currentOffset;
        }
        else if (travel > 0)
        {
            double targetX = Math.Clamp(point.Position.X - thumbWidth / 2.0, 0, travel);
            double jumped = (targetX / travel) * maxOffset;
            graphScrollState.SetOffset(jumped, maxOffset);
            historyColumnLayout.UpdateScrollOffset(graphScrollState.Offset);
            graphScrollbarDragStartOffset = jumped;
        }
        else
        {
            graphScrollbarDragStartOffset = currentOffset;
        }
        UpdateHistoryGraphScrollVisuals();
        args.Handled = true;
    }

    private void HistoryGraphScrollbarMoved(object sender, PointerRoutedEventArgs args)
    {
        if (graphScrollbarDragPointer != args.Pointer.PointerId) return;
        double maxOffset = currentHistoryColumns.MaxGraphScrollOffset;
        if (maxOffset <= 0.5) return;
        double trackWidth = Math.Max(1, currentHistoryColumns.Graph);
        double thumbWidth = Math.Min(trackWidth, Math.Max(24, trackWidth * (currentHistoryColumns.Graph / Math.Max(currentHistoryColumns.Graph, currentHistoryColumns.GraphContentWidth))));
        double travel = Math.Max(0, trackWidth - thumbWidth);
        if (travel <= 0) return;

        double deltaX = args.GetCurrentPoint(HistoryGraphScrollbarRow).Position.X - graphScrollbarDragStartX;
        double nextOffset = graphScrollbarDragStartOffset + (deltaX / travel) * maxOffset;
        graphScrollState.SetOffset(nextOffset, maxOffset);
        historyColumnLayout.UpdateScrollOffset(graphScrollState.Offset);
        UpdateHistoryGraphScrollVisuals();
        args.Handled = true;
    }

    private void HistoryGraphScrollbarReleased(object sender, PointerRoutedEventArgs args)
    {
        if (graphScrollbarDragPointer != args.Pointer.PointerId) return;
        graphScrollbarDragPointer = null;
        HistoryGraphScrollbarRow.ReleasePointerCaptures();
        UpdateHistoryGraphScrollVisuals();
        args.Handled = true;
    }

    private void SetHistoryFocus(string focus, bool persist = true)
    {
        var normalized = focus is "graph" or "both" or "details" ? focus : "both";
        if (CurrentHistoryProject is Project p)
        {
            p.HistoryFocus = normalized;
            if (persist) Save();
        }
        ApplyHistoryLayout();
    }

    private void UpdateBackToSplitVisibility()
    {
        bool noCommit = (History.SelectedItem as LogItem) == null;
        BackToSplitBtn.Visibility = (CurrentHistoryFocus() == "details" && noCommit)
            ? Visibility.Visible : Visibility.Collapsed;
        CommitDiffEmptyState.Visibility = (BackToSplitBtn.Visibility == Visibility.Visible || !string.IsNullOrEmpty(CommitDiffHint.Text))
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FocusGraphClicked(object sender, RoutedEventArgs args) => SetHistoryFocus("graph");
    private void FocusSplitClicked(object sender, RoutedEventArgs args) => SetHistoryFocus("both");
    private void FocusDetailsClicked(object sender, RoutedEventArgs args) => SetHistoryFocus("details");
    private void BackToSplitClicked(object sender, RoutedEventArgs args) => SetHistoryFocus("both");

    private void HistoryDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (CurrentHistoryFocus() == "graph" && History.SelectedItem is LogItem)
            SetHistoryFocus("both");
    }

    private void SplitterPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        var accent = GitXPalette.AccentBrush(IsDark);
        if (ReferenceEquals(sender, HistoryVSplitter)) HistoryVSplitterGrip.Background = accent;
        else if (ReferenceEquals(sender, HistoryHSplitter)) HistoryHSplitterGrip.Background = accent;
    }

    private void SplitterPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (ReferenceEquals(sender, HistoryVSplitter) && !vSplitDragging)
            HistoryVSplitterGrip.Background = GitXPalette.BorderBrush(IsDark);
        else if (ReferenceEquals(sender, HistoryHSplitter) && !hSplitDragging)
            HistoryHSplitterGrip.Background = GitXPalette.BorderBrush(IsDark);
    }

    private void HistoryVSplitterPressed(object sender, PointerRoutedEventArgs args)
    {
        if (CurrentHistoryFocus() != "both") return;
        vSplitDragging = true;
        vSplitStartY = args.GetCurrentPoint(HistoryPane).Position.Y;
        vSplitStartFraction = CurrentHistoryProject?.EffectiveHistoryGraphFraction() ?? Project.DefaultHistoryGraphFraction;
        vSplitCurrentFraction = vSplitStartFraction;
        HistoryVSplitterGrip.Background = GitXPalette.AccentBrush(IsDark);
        HistoryVSplitter.CapturePointer(args.Pointer);
        args.Handled = true;
    }

    private void HistoryVSplitterMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!vSplitDragging) return;
        double totalH = HistoryPane.ActualHeight - 12;
        if (totalH <= 120) return;
        double deltaY = args.GetCurrentPoint(HistoryPane).Position.Y - vSplitStartY;
        double frac = Math.Clamp(vSplitStartFraction + deltaY / totalH,
            Project.MinHistoryGraphFraction, Project.MaxHistoryGraphFraction);
        vSplitCurrentFraction = frac;
        HistoryGraphRow.Height = new GridLength(frac, GridUnitType.Star);
        HistoryDetailsRow.Height = new GridLength(1.0 - frac, GridUnitType.Star);
        args.Handled = true;
    }

    private void HistoryVSplitterReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!vSplitDragging) return;
        vSplitDragging = false;
        HistoryVSplitter.ReleasePointerCaptures();
        HistoryVSplitterGrip.Background = GitXPalette.BorderBrush(IsDark);
        if (CurrentHistoryProject is Project p)
        {
            p.HistoryGraphFraction = vSplitCurrentFraction;
            Save();
        }
    }

    private void HistoryVSplitterDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (CurrentHistoryProject is Project p)
        {
            p.HistoryGraphFraction = null;
            Save();
        }
        ApplyHistoryLayout();
        Notice.Text = T("已恢复提交图默认高度比例", "Reset commit graph split ratio");
        args.Handled = true;
    }

    private void HistoryHSplitterPressed(object sender, PointerRoutedEventArgs args)
    {
        hSplitDragging = true;
        hSplitStartX = args.GetCurrentPoint(HistoryDetailsGrid).Position.X;
        hSplitStartWidth = CommitFilesCol.ActualWidth > 0
            ? CommitFilesCol.ActualWidth
            : (CurrentHistoryProject?.EffectiveHistoryFileListWidth() ?? Project.DefaultHistoryFileListWidth);
        hSplitCurrentWidth = hSplitStartWidth;
        HistoryHSplitterGrip.Background = GitXPalette.AccentBrush(IsDark);
        HistoryHSplitter.CapturePointer(args.Pointer);
        args.Handled = true;
    }

    private void HistoryHSplitterMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!hSplitDragging) return;
        double deltaX = args.GetCurrentPoint(HistoryDetailsGrid).Position.X - hSplitStartX;
        double maxW = Math.Min(Project.MaxHistoryFileListWidth,
            Math.Max(Project.MinHistoryFileListWidth, HistoryDetailsGrid.ActualWidth - 260));
        double nextW = Math.Clamp(hSplitStartWidth + deltaX, Project.MinHistoryFileListWidth, maxW);
        hSplitCurrentWidth = nextW;
        CommitFilesCol.Width = new GridLength(nextW);
        args.Handled = true;
    }

    private void HistoryHSplitterReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!hSplitDragging) return;
        hSplitDragging = false;
        HistoryHSplitter.ReleasePointerCaptures();
        HistoryHSplitterGrip.Background = GitXPalette.BorderBrush(IsDark);
        if (CurrentHistoryProject is Project p)
        {
            p.HistoryFileListWidth = hSplitCurrentWidth;
            Save();
        }
    }

    private void HistoryHSplitterDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (CurrentHistoryProject is Project p)
        {
            p.HistoryFileListWidth = null;
            Save();
        }
        ApplyHistoryLayout();
        Notice.Text = T("已恢复变更文件栏默认宽度", "Reset commit file list width");
        args.Handled = true;
    }

    private async Task JumpToCommitAsync(string hash)
    {
        if (repo == null || string.IsNullOrWhiteSpace(hash)) return;
        var target = commits.FirstOrDefault(c =>
            string.Equals(c.Hash, hash, StringComparison.OrdinalIgnoreCase)
            || c.Hash.StartsWith(hash, StringComparison.OrdinalIgnoreCase));
        if (target == null)
            target = await repo.LookupCommit(hash, lifetime.Token);
        if (target == null)
        {
            var shortHash = hash[..Math.Min(7, hash.Length)];
            Notice.Text = T($"未找到提交 {shortHash}", $"Commit not found: {shortHash}");
            return;
        }

        jumpedCommit = target;
        selectedCommitHash = target.Hash;
        SetTopMode("workspace", refresh: false);
        if (CurrentHistoryFocus() != "both")
            SetHistoryFocus("both", persist: true);
        SetWorkspaceTab("history", refresh: false);
        ApplyHistoryLayout();
        Populate();

        if (History.ItemsSource is LogItem[] rows)
        {
            var item = rows.FirstOrDefault(r => r.Value.Hash == target.Hash);
            if (item != null)
            {
                updating = true;
                History.SelectedItem = item;
                updating = false;
                History.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
                ShowSelectedCommitDetails();
            }
        }

        var query = HistoryFilter.Text.Trim();
        bool outsideFilter = query.Length > 0
            && !target.Subject.Contains(query, StringComparison.OrdinalIgnoreCase)
            && !target.Author.Contains(query, StringComparison.OrdinalIgnoreCase)
            && !target.Hash.Contains(query, StringComparison.OrdinalIgnoreCase);
        Notice.Text = outsideFilter
            ? T($"已定位提交 {target.ShortHash}（已保留当前筛选）", $"Jumped to {target.ShortHash} (filter preserved)")
            : T($"已定位提交 {target.ShortHash}", $"Jumped to {target.ShortHash}");
    }

    private async void HistoryItemClicked(object sender, ItemClickEventArgs args)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if (!ctrl.HasFlag(CoreVirtualKeyStates.Down)) return;
        if (repo == null || args.ClickedItem is not LogItem clicked) return;

        string? anchorHash = selectedCommitHash != null && selectedCommitHash != clicked.Value.Hash
            ? selectedCommitHash
            : previousSelectedCommitHash != null && previousSelectedCommitHash != clicked.Value.Hash
                ? previousSelectedCommitHash
                : null;
        if (anchorHash == null)
        {
            Notice.Text = T("请先选中一条基准提交，再按住 Ctrl 点击另一条提交进行对比",
                "Select a commit first, then Ctrl+Click another commit to compare");
            return;
        }
        var anchor = commits.FirstOrDefault(c => c.Hash == anchorHash)
            ?? (jumpedCommit?.Hash == anchorHash ? jumpedCommit : null);
        if (anchor == null) return;

        var baseEnd = new CompareEndpoint("commit", anchor.Hash, $"{anchor.ShortHash}  {anchor.Subject}");
        var targetEnd = new CompareEndpoint("commit", clicked.Value.Hash, $"{clicked.Value.ShortHash}  {clicked.Value.Subject}");
        await Execute(() => ShowCompareResult(baseEnd, targetEnd, false));
    }
}
