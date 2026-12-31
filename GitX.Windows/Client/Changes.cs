using System.Text;
using System.Text.RegularExpressions;

namespace GitX.Client;

public sealed partial class Project
{
    public const string Protected = "!";
    public List<string> Lists { get; init; } = [];
    public Dictionary<string, string> Assignments { get; init; } = [];
    public Dictionary<string, string> Drafts { get; init; } = [];
    public HashSet<string> CollapsedLists { get; init; } = [];
    public string GroupOf(Change c) => Assignments.GetValueOrDefault(c.Path)
        ?? (c.Original == null ? null : Assignments.GetValueOrDefault(c.Original)) ?? "";

    public bool IsPathProtected(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var normalized = path.Replace('\\', '/');
        if (Assignments.TryGetValue(normalized, out var group) && group == Protected) return true;
        if (normalized != path && Assignments.TryGetValue(path, out var rawGroup) && rawGroup == Protected) return true;
        foreach (var (key, value) in Assignments)
        {
            if (value != Protected || string.IsNullOrEmpty(key)) continue;
            var normalizedKey = key.Replace('\\', '/');
            if (normalizedKey.EndsWith('/') && normalized.StartsWith(normalizedKey, StringComparison.Ordinal))
                return true;
            if (string.Equals(normalizedKey, normalized, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public bool IsProtected(Change c) =>
        IsPathProtected(c.Path) || (c.Original != null && IsPathProtected(c.Original));

    public void AddList(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0 || trimmed == Protected) return;
        if (!Lists.Contains(trimmed, StringComparer.OrdinalIgnoreCase)) Lists.Add(trimmed);
    }

    public void RenameList(string oldName, string newName)
    {
        var from = oldName.Trim();
        var to = newName.Trim();
        if (from.Length == 0 || to.Length == 0 || from == Protected || to == Protected
            || string.Equals(from, to, StringComparison.Ordinal)) return;
        var idx = Lists.FindIndex(x => string.Equals(x, from, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) Lists[idx] = to;
        else if (!Lists.Contains(to, StringComparer.OrdinalIgnoreCase)) Lists.Add(to);
        for (int i = Lists.Count - 1; i >= 0; i--)
            if (idx >= 0 && i != idx && string.Equals(Lists[i], to, StringComparison.OrdinalIgnoreCase))
                Lists.RemoveAt(i);
        foreach (var key in Assignments.Keys.ToArray())
            if (string.Equals(Assignments[key], from, StringComparison.OrdinalIgnoreCase))
                Assignments[key] = to;
        var matchedDraft = Drafts.Keys.FirstOrDefault(k => string.Equals(k, from, StringComparison.OrdinalIgnoreCase));
        if (matchedDraft != null)
        {
            var draftVal = Drafts[matchedDraft];
            Drafts.Remove(matchedDraft);
            Drafts[to] = draftVal;
        }
        if (CollapsedLists.RemoveWhere(k => string.Equals(k, from, StringComparison.OrdinalIgnoreCase)) > 0)
            CollapsedLists.Add(to);
    }

    public void DeleteList(string name)
    {
        var target = name.Trim();
        if (target.Length == 0 || target == Protected) return;
        Lists.RemoveAll(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase));
        foreach (var key in Assignments.Keys.ToArray())
            if (string.Equals(Assignments[key], target, StringComparison.OrdinalIgnoreCase))
                Assignments.Remove(key);
        foreach (var key in Drafts.Keys.ToArray())
            if (string.Equals(key, target, StringComparison.OrdinalIgnoreCase))
                Drafts.Remove(key);
        CollapsedLists.RemoveWhere(k => string.Equals(k, target, StringComparison.OrdinalIgnoreCase));
    }

    public void Assign(Change c, string list)
    {
        if (list.Length > 0 && list != Protected && !Lists.Contains(list, StringComparer.OrdinalIgnoreCase)) Lists.Add(list);
        if (list == "") Assignments.Remove(c.Path);
        else Assignments[c.Path] = list;
        if (c.Code == 'R' && c.Original != null) Assignments.Remove(c.Original);
    }
}

public sealed record Hunk(string Header, string Patch);

public sealed partial class Repository
{
    private static string[] Paths(IEnumerable<Change> changes) => changes
        .SelectMany(c => c is { Code: 'R', Original: not null } ? new[] { c.Original, c.Path } : [c.Path])
        .Distinct().ToArray();

    public async Task CommitList(Project project, string list, string message, Snapshot shown)
    {
        if (list == Project.Protected || string.IsNullOrWhiteSpace(message)) throw new ArgumentException(nameof(list));
        var current = await Status(default);
        Change[] Selected(Snapshot snapshot) => snapshot.Changes.Where(c => project.GroupOf(c) == list && !project.IsProtected(c)).ToArray();
        var changes = Selected(current);
        if (changes.Length == 0 || current.Head != shown.Head || current.Branch != shown.Branch ||
            current.Changes.Any(c => c.Conflict) || !changes.SequenceEqual(Selected(shown)))
            throw new InvalidOperationException("请重新检查分组。 / Review the changelist again.");
        foreach (var change in changes)
        {
            var removed = change.Code == 'R' ? change.Original : change.Code == 'D' ? change.Path : null;
            if (removed != null && (File.Exists(Path.Combine(Root, removed)) || Directory.Exists(Path.Combine(Root, removed))))
                throw new InvalidOperationException($"原路径已被占用，请检查暂存区。 / Original path is occupied. Review staging: {removed}");
            if (change.Path.EndsWith('/'))
                throw new InvalidOperationException($"请展开目录选择文件。 / Select individual files: {change.Path}");
        }

        var added = changes.Where(c => c.Code == '?').Select(c => c.Path).ToArray();
        try
        {
            if (added.Length > 0) await Git(["add", "--intent-to-add", "--", .. added], default);
            await Git(["commit", "--only", "-F", "-", "--", .. Paths(changes)], default, message);
        }
        catch (Exception commitError) when (added.Length > 0)
        {
            try { await ClearCommitIntents(added); }
            catch (Exception cleanupError)
            {
                throw new IOException($"{commitError.Message}\n清理待添加条目失败 / Failed to clear intent-to-add entries: {cleanupError.Message}",
                    new AggregateException(commitError, cleanupError));
            }
            throw;
        }
    }

    private async Task ClearCommitIntents(string[] added)
    {
        // A hook can stage a real version. Only remove entries still marked intent-to-add.
        async Task<string[]> Cached(string mode) =>
            (await Git(["diff", "--cached", "--name-only", "-z", "--no-renames", mode, "--", .. added], default))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);

        var visible = await Cached("--ita-visible-in-index");
        var staged = await Cached("--ita-invisible-in-index");
        var pending = visible.Intersect(added).Except(staged).ToArray();
        if (pending.Length > 0) await Git(["rm", "--cached", "--", .. pending], default);
    }

    public async Task<string> Patch(IEnumerable<Change> selection, bool staged = false, bool binary = true)
    {
        var files = selection.ToArray();
        if (files.Length == 0) return "";
        var patch = new StringBuilder();
        var tracked = files.Where(c => c.Code != '?').ToArray();
        string[] options = [.. (binary ? new[] { "--binary" } : Array.Empty<string>()), "--no-color", "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/"];
        if (tracked.Length > 0)
        {
            string[] basis = staged || (await Status(default)).Unborn ? ["--cached"] : ["HEAD"];
            patch.Append(await Git(["--literal-pathspecs", "diff", .. options, .. basis, "--", .. Paths(tracked)], default));
        }
        if (!staged)
            foreach (var c in files.Where(c => c.Code == '?'))
                patch.Append(await Git(["--literal-pathspecs", "diff", "--no-index", .. options, "--", "/dev/null", c.Path], default, allowDifference: true));
        if (patch.ToString().Contains('\uFFFD')) throw new InvalidDataException("仅支持 UTF-8 补丁。 / UTF-8 patches only.");
        return patch.ToString();
    }

    public async Task<Hunk[]> Hunks(Change change)
    {
        if (change.Code != 'M') return [];
        var args = new List<string> { "diff", "--no-ext-diff", "--no-textconv", "--no-color", "--src-prefix=a/", "--dst-prefix=b/" };
        if (change.Staged) args.Add("--cached");
        args.AddRange(["--", change.Path]);
        var text = await Git(args.ToArray(), default, limit: 2_000_000);
        if (text.Contains('\uFFFD') || text.Contains("\nold mode ")) return [];
        var matches = Regex.Matches(text, "^@@ [^\\n]*", RegexOptions.Multiline);
        if (matches.Count == 0) return [];
        string header = text[..matches[0].Index];
        return matches.Select((m, i) => new Hunk(m.Value, header +
            text[m.Index..(i + 1 < matches.Count ? matches[i + 1].Index : text.Length)])).ToArray();
    }

    public async Task ApplyHunk(Change change, Hunk hunk, bool discard)
    {
        if ((discard && change.Staged) || !(await Hunks(change)).Contains(hunk))
            throw new InvalidOperationException("差异已变化，请刷新。 / Refresh the diff.");
        List<string> args = ["apply", "--whitespace=nowarn"];
        if (!discard) args.Add("--cached");
        if (discard || change.Staged) args.Add("--reverse");
        args.Add("-");
        await Git(args.ToArray(), default, input: hunk.Patch);
    }

    public Task<string> Discard(Change change)
    {
        if (change.Staged || change.Conflict || change.Code == '?') throw new InvalidOperationException();
        return Git(["restore", "--worktree", "--", change.Path], default);
    }
}
