namespace GitX.Client;

public enum HistoryTableColumn
{
    Graph,
    Commit,
    Author,
    Date
}

public sealed record HistoryTableColumnPreferences(
    double? Graph = null,
    double? Commit = null,
    double? Author = null,
    double? Date = null)
{
    public static HistoryTableColumnPreferences FromProject(Project? project) =>
        project == null
            ? new()
            : new(
                project.HistoryGraphColumnWidth,
                project.HistoryCommitColumnWidth,
                project.HistoryAuthorColumnWidth,
                project.HistoryDateColumnWidth);

    public double? Get(HistoryTableColumn column) => column switch
    {
        HistoryTableColumn.Graph => Graph,
        HistoryTableColumn.Commit => Commit,
        HistoryTableColumn.Author => Author,
        HistoryTableColumn.Date => Date,
        _ => null
    };

    public HistoryTableColumnPreferences With(HistoryTableColumn column, double? value) => column switch
    {
        HistoryTableColumn.Graph => this with { Graph = value },
        HistoryTableColumn.Commit => this with { Commit = value },
        HistoryTableColumn.Author => this with { Author = value },
        HistoryTableColumn.Date => this with { Date = value },
        _ => this
    };

    public void ApplyTo(Project project)
    {
        project.HistoryGraphColumnWidth = Graph;
        project.HistoryCommitColumnWidth = Commit;
        project.HistoryAuthorColumnWidth = Author;
        project.HistoryDateColumnWidth = Date;
        project.NormalizeHistoryLayout();
    }
}

public sealed record ResolvedHistoryColumnWidths(
    double Graph,
    double Description,
    double Commit,
    double Author,
    double Date,
    double GraphContentWidth)
{
    public double MaxGraphScrollOffset => Math.Max(0, GraphContentWidth - Graph);

    public double TotalFixedWidth => Graph + Commit + Author + Date;

    public double WidthFor(HistoryTableColumn column) => column switch
    {
        HistoryTableColumn.Graph => Graph,
        HistoryTableColumn.Commit => Commit,
        HistoryTableColumn.Author => Author,
        HistoryTableColumn.Date => Date,
        _ => 0
    };
}

public static class HistoryTableColumnLayout
{
    public const double LaneSpacing = 14.0;
    public const int DefaultAutoMaxLanes = 8;
    public const double LeadingPadding = 10.0;
    public const double TrailingPadding = 12.0;
    public const double CompactWidthThreshold = 680.0;

    public static bool IsCompact(double cardWidth) => cardWidth > 0 && cardWidth < CompactWidthThreshold;

    public static double MinWidth(HistoryTableColumn column) => column switch
    {
        HistoryTableColumn.Graph => 56.0,
        HistoryTableColumn.Commit => 58.0,
        HistoryTableColumn.Author => 64.0,
        HistoryTableColumn.Date => 56.0,
        _ => 56.0
    };

    public static double MaxSavedWidth(HistoryTableColumn column) => column switch
    {
        HistoryTableColumn.Graph => 960.0,
        HistoryTableColumn.Commit => 180.0,
        HistoryTableColumn.Author => 320.0,
        HistoryTableColumn.Date => 200.0,
        _ => 320.0
    };

    public static double MinDescriptionWidth(bool isCompact) => isCompact ? 120.0 : 180.0;

    public static int LaneCount(IEnumerable<Commit> commits, int virtualMergeLaneCount = 0)
    {
        int maxLane = 0;
        foreach (var c in commits)
        {
            if (c.Lane > maxLane) maxLane = c.Lane;
            foreach (var e in c.Through)
            {
                if (e.From > maxLane) maxLane = e.From;
                if (e.To > maxLane) maxLane = e.To;
            }
            foreach (var e in c.Incoming)
            {
                if (e.From > maxLane) maxLane = e.From;
                if (e.To > maxLane) maxLane = e.To;
            }
            foreach (var e in c.Outgoing)
            {
                if (e.From > maxLane) maxLane = e.From;
                if (e.To > maxLane) maxLane = e.To;
            }
        }
        return Math.Max(2, Math.Max(maxLane + 1, virtualMergeLaneCount));
    }

    public static double GraphContentWidth(int laneCount) =>
        Math.Max(MinWidth(HistoryTableColumn.Graph), Math.Max(2, laneCount) * LaneSpacing + 18.0);

    public static double DefaultGraphWidth(int laneCount) =>
        Math.Max(MinWidth(HistoryTableColumn.Graph), Math.Min(DefaultAutoMaxLanes, Math.Max(2, laneCount)) * LaneSpacing + 18.0);

    public static double DefaultCommitWidth(bool isCompact, double detailFontSize) =>
        Math.Max(isCompact ? 72.0 : 84.0, Math.Ceiling(detailFontSize * 5.5 + 14.0));

    public static double DefaultAuthorWidth(bool isCompact) => isCompact ? 92.0 : 118.0;

    public static double DefaultDateWidth(bool isCompact) => isCompact ? 70.0 : 88.0;

    public static double? SanitizeSavedWidth(double? width, HistoryTableColumn column) =>
        width is double w && double.IsFinite(w) && w > 0
            ? Math.Clamp(w, MinWidth(column), MaxSavedWidth(column))
            : null;

    private static double Round(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    public static ResolvedHistoryColumnWidths Resolve(
        double cardWidth,
        bool isCompact,
        double detailFontSize,
        int laneCount,
        HistoryTableColumnPreferences preferences)
    {
        double usableWidth = Math.Max(0, cardWidth - LeadingPadding - TrailingPadding);
        double contentWidth = GraphContentWidth(laneCount);

        double desiredGraph = SanitizeSavedWidth(preferences.Graph, HistoryTableColumn.Graph)
            ?? DefaultGraphWidth(laneCount);
        double desiredCommit = SanitizeSavedWidth(preferences.Commit, HistoryTableColumn.Commit)
            ?? DefaultCommitWidth(isCompact, detailFontSize);
        double desiredAuthor = SanitizeSavedWidth(preferences.Author, HistoryTableColumn.Author)
            ?? DefaultAuthorWidth(isCompact);
        double desiredDate = SanitizeSavedWidth(preferences.Date, HistoryTableColumn.Date)
            ?? DefaultDateWidth(isCompact);

        double minDesc = MinDescriptionWidth(isCompact);
        double maxFixedSum = Math.Max(0, usableWidth - minDesc);
        double desiredSum = desiredGraph + desiredCommit + desiredAuthor + desiredDate;

        double resolvedGraph, resolvedCommit, resolvedAuthor, resolvedDate;
        if (desiredSum <= maxFixedSum)
        {
            resolvedGraph = Round(desiredGraph);
            resolvedCommit = Round(desiredCommit);
            resolvedAuthor = Round(desiredAuthor);
            resolvedDate = Round(desiredDate);
        }
        else
        {
            double excess = desiredSum - maxFixedSum;
            double slackGraph = Math.Max(0, desiredGraph - MinWidth(HistoryTableColumn.Graph));
            double slackCommit = Math.Max(0, desiredCommit - MinWidth(HistoryTableColumn.Commit));
            double slackAuthor = Math.Max(0, desiredAuthor - MinWidth(HistoryTableColumn.Author));
            double slackDate = Math.Max(0, desiredDate - MinWidth(HistoryTableColumn.Date));
            double totalSlack = slackGraph + slackCommit + slackAuthor + slackDate;

            if (totalSlack > 0)
            {
                double ratio = Math.Min(1.0, excess / totalSlack);
                resolvedGraph = Round(Math.Max(MinWidth(HistoryTableColumn.Graph), desiredGraph - slackGraph * ratio));
                resolvedCommit = Round(Math.Max(MinWidth(HistoryTableColumn.Commit), desiredCommit - slackCommit * ratio));
                resolvedAuthor = Round(Math.Max(MinWidth(HistoryTableColumn.Author), desiredAuthor - slackAuthor * ratio));
                resolvedDate = Round(Math.Max(MinWidth(HistoryTableColumn.Date), desiredDate - slackDate * ratio));
            }
            else
            {
                resolvedGraph = MinWidth(HistoryTableColumn.Graph);
                resolvedCommit = MinWidth(HistoryTableColumn.Commit);
                resolvedAuthor = MinWidth(HistoryTableColumn.Author);
                resolvedDate = MinWidth(HistoryTableColumn.Date);
            }
        }

        double fixedSum = resolvedGraph + resolvedCommit + resolvedAuthor + resolvedDate;
        double resolvedDesc = Math.Max(0, usableWidth - fixedSum);

        return new ResolvedHistoryColumnWidths(
            resolvedGraph,
            resolvedDesc,
            resolvedCommit,
            resolvedAuthor,
            resolvedDate,
            contentWidth);
    }

    public static double ClampedDraggedWidth(
        HistoryTableColumn column,
        double startWidth,
        double translationX,
        ResolvedHistoryColumnWidths current,
        double cardWidth,
        bool isCompact)
    {
        double proposed = column == HistoryTableColumn.Graph
            ? startWidth + translationX
            : startWidth - translationX;

        double usableWidth = Math.Max(0, cardWidth - LeadingPadding - TrailingPadding);
        double otherFixed = current.TotalFixedWidth - current.WidthFor(column);
        double minW = MinWidth(column);
        double maxAllowed = Math.Min(
            MaxSavedWidth(column),
            Math.Max(minW, usableWidth - MinDescriptionWidth(isCompact) - otherFixed));
        return Round(Math.Clamp(proposed, minW, maxAllowed));
    }

    public static double GuideX(
        HistoryTableColumn column,
        ResolvedHistoryColumnWidths resolved,
        double cardWidth) => column switch
    {
        HistoryTableColumn.Graph => LeadingPadding + resolved.Graph,
        HistoryTableColumn.Commit => cardWidth - TrailingPadding - resolved.Date - resolved.Author - resolved.Commit,
        HistoryTableColumn.Author => cardWidth - TrailingPadding - resolved.Date - resolved.Author,
        HistoryTableColumn.Date => cardWidth - TrailingPadding - resolved.Date,
        _ => LeadingPadding
    };
}

public sealed class HistoryGraphScrollState
{
    public double Offset { get; private set; }

    public bool Clamp(double maxOffset)
    {
        double limit = Math.Max(0, maxOffset);
        double next = Math.Clamp(Offset, 0, limit);
        if (Math.Abs(next - Offset) > 0.01)
        {
            Offset = next;
            return true;
        }
        return false;
    }

    public bool ScrollByDeltaX(double deltaX, double maxOffset)
    {
        double limit = Math.Max(0, maxOffset);
        if (limit <= 0)
        {
            if (Offset != 0)
            {
                Offset = 0;
                return true;
            }
            return false;
        }
        double next = Math.Clamp(Offset - deltaX, 0, limit);
        if (Math.Abs(next - Offset) > 0.01)
        {
            Offset = next;
            return true;
        }
        return false;
    }

    public bool ScrollBy(double offsetDelta, double maxOffset) =>
        ScrollByDeltaX(-offsetDelta, maxOffset);

    public bool SetOffset(double value, double maxOffset)
    {
        double limit = Math.Max(0, maxOffset);
        double next = Math.Clamp(value, 0, limit);
        if (Math.Abs(next - Offset) > 0.01)
        {
            Offset = next;
            return true;
        }
        return false;
    }

    public bool Reset()
    {
        if (Offset == 0) return false;
        Offset = 0;
        return true;
    }
}
