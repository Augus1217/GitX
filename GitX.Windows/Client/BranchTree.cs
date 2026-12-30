namespace GitX.Client;

public sealed record BranchTreeFolder(string Path, int Count, bool Expanded, bool ContainsCurrent);

public sealed record BranchTreeRow(string Id, string Title, int Depth, BranchTreeFolder? Folder, BranchRef? Branch)
{
    public bool IsFolder => Folder != null;

    public string DisplayPath
    {
        get
        {
            if (Folder == null) return Branch?.Label ?? Title;
            if (Folder.Path.StartsWith("refs/heads/", StringComparison.Ordinal))
                return Folder.Path["refs/heads/".Length..];
            if (Folder.Path.StartsWith("refs/remotes/", StringComparison.Ordinal))
                return Folder.Path["refs/remotes/".Length..];
            return Folder.Path;
        }
    }
}

public static class BranchTree
{
    // Limit after expanding folders so both the switcher buttons and navigation use the same rows.
    public static (BranchTreeRow[] Rows, int Hidden) SwitcherSection(
        IReadOnlyList<BranchRef> branches, IReadOnlyDictionary<string, bool> expansion, bool grouped)
    {
        const int limit = 250;
        var rows = BuildRows(branches, expansion, grouped);
        return rows.Length <= limit ? (rows, 0) : (rows[..limit], rows.Length - limit);
    }

    // Flatten only expanded directories so menu navigation follows the visible rows.
    public static BranchTreeRow[] BuildRows(
        IReadOnlyList<BranchRef> branches,
        IReadOnlyDictionary<string, bool> expansion,
        bool grouped)
    {
        if (branches.Count == 0) return [];
        if (!grouped)
            return branches.Select(b => new BranchTreeRow(b.FullRef, b.Label, 0, null, b)).ToArray();

        var rows = new List<BranchTreeRow>(branches.Count);

        void Append(IReadOnlyList<BranchRef> members, string prefix, int depth)
        {
            var folders = new Dictionary<string, List<BranchRef>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var branch in members)
            {
                var rest = branch.FullRef.StartsWith(prefix, StringComparison.Ordinal)
                    ? branch.FullRef[prefix.Length..]
                    : branch.Label;
                string? folder;
                if (depth == 0 && branch.Remote != null)
                {
                    // A remote name can itself contain slashes.
                    folder = branch.Remote;
                }
                else
                {
                    var slash = rest.IndexOf('/');
                    folder = slash >= 0 ? rest[..slash] : null;
                }

                if (folder != null)
                {
                    if (!folders.TryGetValue(folder, out var list))
                    {
                        list = [];
                        folders[folder] = list;
                        order.Add(folder);
                    }
                    list.Add(branch);
                }
                else
                {
                    rows.Add(new BranchTreeRow(branch.FullRef, rest, depth, null, branch));
                }
            }

            foreach (var name in order)
            {
                var children = folders[name];
                var path = prefix + name + "/";
                bool containsCurrent = children.Any(b => b.Current);
                bool expanded = expansion.TryGetValue(path, out var saved) ? saved : containsCurrent;
                var folder = new BranchTreeFolder(path, children.Count, expanded, containsCurrent);
                rows.Add(new BranchTreeRow(path, name, depth, folder, null));
                if (expanded) Append(children, path, depth + 1);
            }
        }

        string rootPrefix = branches[0].Remote != null ? "refs/remotes/" : "refs/heads/";
        Append(branches, rootPrefix, 0);
        return rows.ToArray();
    }

    public static void RevealCurrentBranch(
        IDictionary<string, bool> expansion,
        BranchCatalog? previous,
        BranchCatalog next)
    {
        if (expansion.Count == 0) return;
        var current = next.Local.FirstOrDefault(b => b.Current)?.FullRef;
        var previousCurrent = previous?.Local.FirstOrDefault(b => b.Current)?.FullRef;
        if (current == null || current == previousCurrent) return;
        foreach (var key in expansion.Keys.Where(k => current.StartsWith(k, StringComparison.Ordinal)).ToArray())
            expansion.Remove(key);
    }

    public static BranchTreeRow? SubmitTarget(IReadOnlyList<BranchTreeRow> matches, string? query, string? highlightedId)
    {
        if (!string.IsNullOrEmpty(highlightedId))
        {
            for (int i = 0; i < matches.Count; i++)
            {
                if (matches[i].Id == highlightedId)
                    return matches[i];
            }
        }
        var term = (query ?? "").Trim();
        return term.Length == 0 || matches.Count == 0 ? null : matches[0];
    }

    public static string? StepHighlight(IReadOnlyList<BranchTreeRow> matches, string? currentId, int delta)
    {
        if (matches.Count == 0 || delta == 0) return null;
        int index = -1;
        if (!string.IsNullOrEmpty(currentId))
        {
            for (int i = 0; i < matches.Count; i++)
            {
                if (matches[i].Id == currentId)
                {
                    index = i;
                    break;
                }
            }
        }
        if (index < 0)
            return delta > 0 ? matches[0].Id : matches[^1].Id;
        var next = Math.Clamp(index + delta, 0, matches.Count - 1);
        return matches[next].Id;
    }
}
