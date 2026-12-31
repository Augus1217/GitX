namespace GitX.Client;

/// <summary>
/// A one-shot confirmation snapshot for the file selection shown in the review dialog.
/// </summary>
public sealed record FilteredCommitReview(
    Change[] Files,
    string[] HiddenPaths,
    string Mode,
    string Branch,
    string Head,
    bool Amend,
    bool Push,
    bool IsDetachedHead = false,
    PreCommitRiskReport? Risks = null)
{
    public int TotalFileCount => Files.Select(c => c.Path).Distinct(StringComparer.Ordinal).Count();
    public bool HasHiddenFiles => HiddenPaths.Length > 0;
    public bool HasRisks => Risks is { IsEmpty: false };
    public bool HasAnythingToConfirm => HasHiddenFiles || HasRisks;

    public bool ScopeMatches(FilteredCommitReview other) =>
        Files.SequenceEqual(other.Files)
        && HiddenPaths.SequenceEqual(other.HiddenPaths, StringComparer.Ordinal)
        && string.Equals(Mode, other.Mode, StringComparison.Ordinal)
        && string.Equals(Branch, other.Branch, StringComparison.Ordinal)
        && string.Equals(Head, other.Head, StringComparison.Ordinal)
        && IsDetachedHead == other.IsDetachedHead
        && Amend == other.Amend
        && Push == other.Push;
}

public static class FilteredCommit
{
    public static bool MatchesFilter(Change change, string query, string groupDisplayName) =>
        query.Length == 0
        || change.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
        || change.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
        || groupDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase);

    public static FilteredCommitReview? Evaluate(
        Snapshot snapshot,
        string? filterText,
        IEnumerable<Change> scopeFiles,
        Func<Change, string> groupDisplayName,
        string mode,
        bool amend,
        bool push)
    {
        var query = (filterText ?? "").Trim();
        if (query.Length == 0) return null;
        var files = scopeFiles.ToArray();
        var hidden = files
            .Where(c => !MatchesFilter(c, query, groupDisplayName(c)))
            .Select(c => c.Path)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (hidden.Length == 0) return null;
        return new FilteredCommitReview(files, hidden, mode, snapshot.Branch, snapshot.Head, amend, push, snapshot.IsDetachedHead);
    }
}
