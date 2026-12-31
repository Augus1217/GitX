namespace GitX.Client;

public static class AIPrivacyPreset
{
    public static readonly string[] CommonSensitivePatterns =
    [
        ".env",
        ".env.*",
        "*.pem",
        "*.key",
        "*.p12",
        "*.pfx",
        "id_rsa*",
        "*secret*",
        "credentials*.json"
    ];

    public static string AppendCommonSensitivePatterns(string? existing)
    {
        var current = (existing ?? "").ReplaceLineEndings("\n");
        var seen = current.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

        var toAdd = CommonSensitivePatterns.Where(p => seen.Add(p)).ToArray();
        if (toAdd.Length == 0) return existing ?? "";

        var trimmed = current.Trim();
        return trimmed.Length == 0
            ? string.Join("\n", toAdd)
            : trimmed + "\n" + string.Join("\n", toAdd);
    }
}

public enum AIPrivacyRuleSourceKind
{
    GlobalRules,
    RepoFile,
    RepositoryRules,
    ProtectedChangelist
}

public sealed record AIPrivacyRuleMatch(
    AIPrivacyRuleSourceKind SourceKind,
    string SourceLabel,
    int LineNumber,
    string Pattern,
    string MatchedPath)
{
    public string BadgeText()
    {
        if (SourceKind == AIPrivacyRuleSourceKind.ProtectedChangelist)
            return SourceLabel;
        var loc = LineNumber > 0 ? $"{SourceLabel}:{LineNumber}" : SourceLabel;
        return $"{loc} · {Pattern}";
    }
}

public sealed record AIPrivacyRuleSourceSummary(
    AIPrivacyRuleSourceKind SourceKind,
    string SourceLabel,
    int RuleCount);

public sealed record AIPrivacyRuleSet(
    AIPrivacyRuleSourceKind SourceKind,
    string SourceLabel,
    string BaseDirectory,
    string Content);

public sealed record AIPrivacyCandidate(string Path, string? OriginalPath = null);

public sealed record AIExcludedFile(
    string Path,
    string? OriginalPath,
    Change? Change,
    AIPrivacyRuleMatch Match)
{
    public bool MatchedOriginalPath
    {
        get
        {
            if (string.IsNullOrEmpty(OriginalPath)) return false;
            var oldNorm = AIPrivacyRules.NormalizePath(OriginalPath);
            var matchedNorm = AIPrivacyRules.NormalizePath(Match.MatchedPath);
            var currentNorm = AIPrivacyRules.NormalizePath(Path);
            return string.Equals(matchedNorm, oldNorm, StringComparison.Ordinal)
                && !string.Equals(oldNorm, currentNorm, StringComparison.Ordinal);
        }
    }
}

public sealed record AIPrivacyEvaluation(
    int TotalCount,
    string[] IncludedPaths,
    AIExcludedFile[] ExcludedFiles,
    AIPrivacyRuleSourceSummary[] LoadedSources,
    string[] Warnings);

public enum ResolvedAssistantStatus
{
    Global,
    RepositoryProfile,
    MissingRepositoryProfile
}

public sealed record ResolvedAssistantService(
    ResolvedAssistantStatus Status,
    Assistant? Assistant,
    string? ProfileName,
    string? MissingProfileName)
{
    public bool IsMissingProfile => Status == ResolvedAssistantStatus.MissingRepositoryProfile;

    public string SourceBadge(bool zh) => Status switch
    {
        ResolvedAssistantStatus.RepositoryProfile => zh ? "仓库专属" : "Repo Profile",
        ResolvedAssistantStatus.MissingRepositoryProfile => zh ? "配置已失效" : "Profile Missing",
        _ => zh ? "跟随全局" : "Global"
    };

    public string DisplayTitle(bool zh) => Status switch
    {
        ResolvedAssistantStatus.RepositoryProfile => ProfileName ?? "",
        ResolvedAssistantStatus.MissingRepositoryProfile => zh ? $"缺失配置：{MissingProfileName}" : $"Missing profile: {MissingProfileName}",
        _ => !string.IsNullOrEmpty(ProfileName)
            ? (zh ? $"全局 · {ProfileName}" : $"Global · {ProfileName}")
            : (zh ? "全局默认服务" : "Global default")
    };
}

public sealed record AssistantPayloadPreview(
    string ScopeLabel,
    string? ListName,
    Change[] AllCandidates,
    Change[] IncludedCandidates,
    Change[] ActiveIncluded,
    AIExcludedFile[] ExcludedFiles,
    AIPrivacyRuleSourceSummary[] LoadedSources,
    string[] Warnings,
    string Diff,
    bool IsTruncated,
    int OriginalCharCount,
    int MaxChars);

public static class AIPrivacyRules
{
    public static readonly string[] SupportedIgnoreFileNames = [".aiignore", ".cursorignore", ".aiexclude"];
    public const int MaxIgnoreFileBytes = 1_048_576;

    public static string NormalizePath(string raw)
    {
        var path = (raw ?? "").Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        path = path.Trim('/');
        return path;
    }

    public static (string Name, bool Exists)[] DetectRootIgnoreFiles(string repoRoot)
    {
        return SupportedIgnoreFileNames.Select(name =>
        {
            try
            {
                var full = Path.Combine(repoRoot, name);
                return (name, File.Exists(full));
            }
            catch
            {
                return (name, false);
            }
        }).ToArray();
    }

    public static AIPrivacyEvaluation EvaluateChanges(
        IEnumerable<Change> changes,
        string repoRoot,
        string? globalPatterns,
        string? repoPatterns,
        bool ignoreCase = false,
        bool zh = true)
    {
        var list = changes.ToArray();
        var byPath = new Dictionary<string, Change>(StringComparer.Ordinal);
        foreach (var c in list)
            byPath.TryAdd(c.Path, c);

        var candidates = list.Select(c => new AIPrivacyCandidate(c.Path, c.Original)).ToArray();
        var raw = Evaluate(candidates, repoRoot, globalPatterns, repoPatterns, ignoreCase, zh);
        var enriched = raw.ExcludedFiles
            .Select(e => e with { Change = byPath.GetValueOrDefault(e.Path) })
            .ToArray();
        return raw with { ExcludedFiles = enriched };
    }

    public static AIPrivacyEvaluation Evaluate(
        IReadOnlyList<AIPrivacyCandidate> candidates,
        string repoRoot,
        string? globalPatterns,
        string? repoPatterns,
        bool ignoreCase = false,
        bool zh = true)
    {
        var ruleSets = new List<AIPrivacyRuleSet>();
        var warnings = new List<string>();

        if (!string.IsNullOrWhiteSpace(globalPatterns))
        {
            ruleSets.Add(new AIPrivacyRuleSet(
                AIPrivacyRuleSourceKind.GlobalRules,
                zh ? "全局规则" : "Global rules",
                "",
                globalPatterns));
        }

        foreach (var dir in CollectAncestorDirectories(candidates))
        {
            foreach (var fileName in SupportedIgnoreFileNames)
            {
                var rel = dir.Length == 0 ? fileName : $"{dir}/{fileName}";
                var full = dir.Length == 0
                    ? Path.Combine(repoRoot, fileName)
                    : Path.Combine(repoRoot, dir.Replace('/', Path.DirectorySeparatorChar), fileName);
                try
                {
                    if (!File.Exists(full)) continue;
                    var info = new FileInfo(full);
                    if (info.Length > MaxIgnoreFileBytes)
                    {
                        warnings.Add(zh
                            ? $"排除文件 {rel} 超过 1 MB 上限，未能加载。请精简规则后重试。"
                            : $"Exclusion file {rel} exceeds the 1 MB limit and could not be loaded.");
                        continue;
                    }
                    var content = File.ReadAllText(full);
                    ruleSets.Add(new AIPrivacyRuleSet(AIPrivacyRuleSourceKind.RepoFile, rel, dir, content));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add(zh
                        ? $"无法读取排除文件 {rel}：{ex.Message}"
                        : $"Failed to read exclusion file {rel}: {ex.Message}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(repoPatterns))
        {
            ruleSets.Add(new AIPrivacyRuleSet(
                AIPrivacyRuleSourceKind.RepositoryRules,
                zh ? "仓库规则" : "Repo rules",
                "",
                repoPatterns));
        }

        var eval = Evaluate(candidates, ruleSets, ignoreCase);
        return eval with { Warnings = [.. warnings, .. eval.Warnings] };
    }

    public static AIPrivacyEvaluation Evaluate(
        IReadOnlyList<AIPrivacyCandidate> candidates,
        IReadOnlyList<AIPrivacyRuleSet> ruleSets,
        bool ignoreCase = false)
    {
        var rules = new List<CompiledRule>();
        var loaded = new List<AIPrivacyRuleSourceSummary>();

        foreach (var ruleSet in ruleSets)
        {
            var parsed = ParseRules(ruleSet);
            if (parsed.Count > 0)
            {
                rules.AddRange(parsed);
                loaded.Add(new AIPrivacyRuleSourceSummary(ruleSet.SourceKind, ruleSet.SourceLabel, parsed.Count));
            }
        }

        var included = new List<string>();
        var excluded = new List<AIExcludedFile>();

        foreach (var candidate in candidates)
        {
            var normPath = NormalizePath(candidate.Path);
            var normOld = string.IsNullOrEmpty(candidate.OriginalPath) ? null : NormalizePath(candidate.OriginalPath);

            var hit = MatchPath(normPath, rules, ignoreCase)
                ?? (normOld != null && !string.Equals(normOld, normPath, StringComparison.Ordinal)
                    ? MatchPath(normOld, rules, ignoreCase)
                    : null);

            if (hit != null)
                excluded.Add(new AIExcludedFile(candidate.Path, candidate.OriginalPath, null, hit));
            else
                included.Add(candidate.Path);
        }

        return new AIPrivacyEvaluation(candidates.Count, [.. included], [.. excluded], [.. loaded], []);
    }

    private static string[] CollectAncestorDirectories(IReadOnlyList<AIPrivacyCandidate> candidates)
    {
        var dirs = new HashSet<string>(StringComparer.Ordinal) { "" };
        foreach (var candidate in candidates)
        {
            foreach (var raw in new[] { candidate.Path, candidate.OriginalPath })
            {
                if (string.IsNullOrEmpty(raw)) continue;
                var parts = NormalizePath(raw).Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length <= 1) continue;
                var running = "";
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    running = running.Length == 0 ? parts[i] : $"{running}/{parts[i]}";
                    dirs.Add(running);
                }
            }
        }
        return dirs
            .OrderBy(d => d.Length == 0 ? 0 : d.Count(c => c == '/') + 1)
            .ThenBy(d => d, StringComparer.Ordinal)
            .ToArray();
    }

    private sealed record CompiledRule(
        AIPrivacyRuleSourceKind SourceKind,
        string SourceLabel,
        string BaseDirectory,
        int LineNumber,
        string RawPattern,
        bool IsNegated,
        bool DirectoryOnly,
        bool Anchored,
        bool RequiresChildAfterDoubleStar,
        string[] Segments);

    private static AIPrivacyRuleMatch? MatchPath(string normalizedPath, List<CompiledRule> rules, bool ignoreCase)
    {
        if (normalizedPath.Length == 0) return null;
        AIPrivacyRuleMatch? active = null;
        foreach (var rule in rules)
        {
            if (!MatchesRule(rule, normalizedPath, ignoreCase)) continue;
            active = rule.IsNegated
                ? null
                : new AIPrivacyRuleMatch(rule.SourceKind, rule.SourceLabel, rule.LineNumber, rule.RawPattern, normalizedPath);
        }
        return active;
    }

    private static List<CompiledRule> ParseRules(AIPrivacyRuleSet ruleSet)
    {
        var baseDir = NormalizePath(ruleSet.BaseDirectory);
        var lines = (ruleSet.Content ?? "").ReplaceLineEndings("\n").Split('\n');
        var rules = new List<CompiledRule>();

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith('#')) continue;
            line = TrimTrailingUnescapedSpaces(line);
            if (line.Length == 0) continue;

            var rawPattern = line;
            bool isNegated = false;
            if (line.StartsWith('!'))
            {
                isNegated = true;
                line = line[1..];
                if (line.Length == 0) continue;
            }

            bool directoryOnly = false;
            while (HasTrailingUnescapedSlash(line))
            {
                directoryOnly = true;
                line = line[..^1];
            }
            if (line.Length == 0) continue;

            bool anchored = false;
            if (line.StartsWith('/'))
            {
                anchored = true;
                line = line.TrimStart('/');
            }
            else if (ContainsUnescapedSlash(line))
            {
                anchored = true;
            }
            if (line.Length == 0) continue;

            bool requiresChild = line.EndsWith("/**", StringComparison.Ordinal) && !IsTrailingDoubleStarEscaped(line);
            var segments = SplitUnescapedSlashes(line);
            if (segments.Length == 0) continue;

            rules.Add(new CompiledRule(
                ruleSet.SourceKind,
                ruleSet.SourceLabel,
                baseDir,
                i + 1,
                rawPattern,
                isNegated,
                directoryOnly,
                anchored,
                requiresChild,
                segments));
        }

        return rules;
    }

    private static bool MatchesRule(CompiledRule rule, string normalizedPath, bool ignoreCase)
    {
        string relPath;
        if (rule.BaseDirectory.Length == 0)
        {
            relPath = normalizedPath;
        }
        else
        {
            var prefix = rule.BaseDirectory + "/";
            var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!normalizedPath.StartsWith(prefix, comparison)) return false;
            relPath = normalizedPath[prefix.Length..];
        }
        if (relPath.Length == 0) return false;

        var pathSegments = relPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (pathSegments.Length == 0) return false;
        int parentCount = Math.Max(0, pathSegments.Length - 1);

        if (!rule.Anchored)
        {
            var pat = rule.Segments[0];
            int limit = rule.DirectoryOnly ? parentCount : pathSegments.Length;
            for (int i = 0; i < limit; i++)
                if (MatchSegment(pat, pathSegments[i], ignoreCase)) return true;
            return false;
        }

        int maxPrefixLen = rule.DirectoryOnly ? parentCount : pathSegments.Length;
        if (maxPrefixLen < 1) return false;

        if (rule.RequiresChildAfterDoubleStar)
        {
            if (rule.Segments.Length == 1) return true;
            var prefixPattern = rule.Segments[..^1];
            for (int len = 1; len <= parentCount; len++)
                if (MatchSegments(prefixPattern, pathSegments[..len], ignoreCase)) return true;
            return false;
        }

        for (int len = 1; len <= maxPrefixLen; len++)
        {
            if (len == pathSegments.Length && rule.DirectoryOnly) continue;
            if (MatchSegments(rule.Segments, pathSegments[..len], ignoreCase)) return true;
        }
        return false;
    }

    private static bool MatchSegments(string[] pattern, string[] path, bool ignoreCase)
    {
        var memo = new HashSet<int>();
        int pLen = pattern.Length;
        int sLen = path.Length;

        bool Dp(int pi, int si)
        {
            if (pi == pLen) return si == sLen;
            int key = pi * (sLen + 1) + si;
            if (memo.Contains(key)) return false;

            if (pattern[pi] == "**")
            {
                int nextPi = pi + 1;
                while (nextPi < pLen && pattern[nextPi] == "**") nextPi++;
                if (nextPi == pLen) return true;
                for (int k = si; k <= sLen; k++)
                    if (Dp(nextPi, k)) return true;
                memo.Add(key);
                return false;
            }

            if (si < sLen && MatchSegment(pattern[pi], path[si], ignoreCase) && Dp(pi + 1, si + 1))
                return true;
            memo.Add(key);
            return false;
        }

        return Dp(0, 0);
    }

    private static bool MatchSegment(string pattern, string text, bool ignoreCase)
    {
        var memo = new HashSet<int>();
        int pLen = pattern.Length;
        int tLen = text.Length;

        bool EqualChar(char a, char b) =>
            ignoreCase ? char.ToLowerInvariant(a) == char.ToLowerInvariant(b) : a == b;

        bool InRange(char c, char lo, char hi)
        {
            if (ignoreCase)
            {
                c = char.ToLowerInvariant(c);
                lo = char.ToLowerInvariant(lo);
                hi = char.ToLowerInvariant(hi);
            }
            return c >= lo && c <= hi;
        }

        bool Dp(int pi, int ti)
        {
            if (pi == pLen) return ti == tLen;
            int key = pi * (tLen + 1) + ti;
            if (memo.Contains(key)) return false;

            char ch = pattern[pi];
            if (ch == '*')
            {
                int nextPi = pi + 1;
                while (nextPi < pLen && pattern[nextPi] == '*') nextPi++;
                for (int k = ti; k <= tLen; k++)
                    if (Dp(nextPi, k)) return true;
                memo.Add(key);
                return false;
            }

            if (ch == '?')
            {
                bool ok = ti < tLen && Dp(pi + 1, ti + 1);
                if (!ok) memo.Add(key);
                return ok;
            }

            if (ch == '\\')
            {
                char literal = pi + 1 < pLen ? pattern[pi + 1] : '\\';
                int step = pi + 1 < pLen ? 2 : 1;
                bool ok = ti < tLen && EqualChar(literal, text[ti]) && Dp(pi + step, ti + 1);
                if (!ok) memo.Add(key);
                return ok;
            }

            if (ch == '[')
            {
                var cls = MatchCharClass(pattern, pi, ti < tLen ? text[ti] : null, EqualChar, InRange);
                if (cls is { } res)
                {
                    bool ok = res.Matched && ti < tLen && Dp(res.NextIndex, ti + 1);
                    if (!ok) memo.Add(key);
                    return ok;
                }
            }

            bool matched = ti < tLen && EqualChar(ch, text[ti]) && Dp(pi + 1, ti + 1);
            if (!matched) memo.Add(key);
            return matched;
        }

        return Dp(0, 0);
    }

    private static (bool Matched, int NextIndex)? MatchCharClass(
        string pattern,
        int start,
        char? target,
        Func<char, char, bool> equalChar,
        Func<char, char, char, bool> inRange)
    {
        int idx = start + 1;
        if (idx >= pattern.Length) return null;
        bool negated = false;
        if (pattern[idx] is '!' or '^')
        {
            negated = true;
            idx++;
        }
        if (idx >= pattern.Length) return null;

        bool matched = false;
        bool first = true;
        while (idx < pattern.Length)
        {
            if (pattern[idx] == ']' && !first)
            {
                if (target == null) return (false, idx + 1);
                return (negated ? !matched : matched, idx + 1);
            }
            first = false;

            char c1;
            if (pattern[idx] == '\\' && idx + 1 < pattern.Length) { c1 = pattern[idx + 1]; idx += 2; }
            else { c1 = pattern[idx++]; }

            if (idx + 1 < pattern.Length && pattern[idx] == '-' && pattern[idx + 1] != ']')
            {
                idx++;
                char c2;
                if (pattern[idx] == '\\' && idx + 1 < pattern.Length) { c2 = pattern[idx + 1]; idx += 2; }
                else { c2 = pattern[idx++]; }
                if (target is char t && inRange(t, c1, c2)) matched = true;
            }
            else if (target is char t && equalChar(c1, t))
            {
                matched = true;
            }
        }
        return null;
    }

    private static string TrimTrailingUnescapedSpaces(string line)
    {
        int end = line.Length;
        while (end > 0 && line[end - 1] is ' ' or '\t')
        {
            int backslashes = 0;
            for (int i = end - 2; i >= 0 && line[i] == '\\'; i--) backslashes++;
            if (backslashes % 2 == 1) break;
            end--;
        }
        return line[..end];
    }

    private static bool HasTrailingUnescapedSlash(string line)
    {
        if (!line.EndsWith('/')) return false;
        int backslashes = 0;
        for (int i = line.Length - 2; i >= 0 && line[i] == '\\'; i--) backslashes++;
        return backslashes % 2 == 0;
    }

    private static bool IsTrailingDoubleStarEscaped(string line)
    {
        if (!line.EndsWith("/**", StringComparison.Ordinal)) return true;
        int slashIdx = line.Length - 3;
        int backslashes = 0;
        for (int i = slashIdx - 1; i >= 0 && line[i] == '\\'; i--) backslashes++;
        return backslashes % 2 == 1;
    }

    private static bool ContainsUnescapedSlash(string line)
    {
        bool escaped = false;
        foreach (var ch in line)
        {
            if (escaped) { escaped = false; continue; }
            if (ch == '\\') { escaped = true; continue; }
            if (ch == '/') return true;
        }
        return false;
    }

    private static string[] SplitUnescapedSlashes(string line)
    {
        var segments = new List<string>();
        var current = new System.Text.StringBuilder();
        bool escaped = false;
        foreach (var ch in line)
        {
            if (escaped)
            {
                current.Append('\\').Append(ch);
                escaped = false;
                continue;
            }
            if (ch == '\\') { escaped = true; continue; }
            if (ch == '/')
            {
                if (current.Length > 0)
                {
                    segments.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(ch);
        }
        if (escaped) current.Append('\\');
        if (current.Length > 0) segments.Add(current.ToString());
        return [.. segments];
    }
}
