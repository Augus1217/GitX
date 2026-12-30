using System.Globalization;

namespace GitX.Client;

public sealed record LargeFileRisk(string Path, long ByteSize);
public sealed record CRLFFileRisk(string Path);

public enum IncompatiblePathKind
{
    InvalidCharacter,
    ReservedWindowsName,
    TrailingSpaceOrDot,
    CaseCollision
}

public sealed record IncompatiblePathReason(IncompatiblePathKind Kind, string Value)
{
    public string Format(bool chinese) => Kind switch
    {
        IncompatiblePathKind.InvalidCharacter => chinese ? $"包含非法字符：{Value}" : $"Invalid chars: {Value}",
        IncompatiblePathKind.ReservedWindowsName => chinese ? $"Windows 保留名称：{Value}" : $"Reserved Windows name: {Value}",
        IncompatiblePathKind.TrailingSpaceOrDot => chinese ? "末尾含空格或点" : "Trailing space or dot",
        IncompatiblePathKind.CaseCollision => chinese ? $"大小写冲突：{Value}" : $"Case collision: {Value}",
        _ => Value
    };
}

public sealed record IncompatiblePathRisk(string Path, IncompatiblePathReason[] Reasons);

public sealed record PreCommitRiskReport(
    bool IsDetachedHead,
    string? DetachedHeadOid,
    LargeFileRisk[] LargeFiles,
    CRLFFileRisk[] CrlfFiles,
    IncompatiblePathRisk[] IncompatiblePaths,
    long LargeFileThresholdBytes = PreCommitRiskReport.DefaultLargeFileThresholdBytes)
{
    public const long DefaultLargeFileThresholdBytes = 10L * 1024L * 1024L;

    public static PreCommitRiskReport Empty { get; } = new(false, null, [], [], []);

    public bool HasFileRisks => LargeFiles.Length > 0 || CrlfFiles.Length > 0 || IncompatiblePaths.Length > 0;
    public bool IsEmpty => !IsDetachedHead && !HasFileRisks;
    public int TotalRiskCount => (IsDetachedHead ? 1 : 0) + LargeFiles.Length + CrlfFiles.Length + IncompatiblePaths.Length;
}

public static class PreCommitRiskAnalyzer
{
    private static readonly HashSet<char> ForbiddenWindowsChars = ['<', '>', ':', '"', '\\', '|', '?', '*'];
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static IncompatiblePathRisk[] CheckIncompatiblePaths(
        IEnumerable<string> candidatePaths,
        IEnumerable<string>? existingTrackedPaths = null)
    {
        List<string> uniqueCandidates = [];
        HashSet<string> seenCandidates = new(StringComparer.Ordinal);
        foreach (var path in candidatePaths)
        {
            if (!string.IsNullOrEmpty(path) && seenCandidates.Add(path))
                uniqueCandidates.Add(path);
        }

        Dictionary<string, List<string>> byLower = new(StringComparer.Ordinal);
        HashSet<string> seenAll = new(StringComparer.Ordinal);
        void Register(string p)
        {
            if (string.IsNullOrEmpty(p) || !seenAll.Add(p)) return;
            var key = p.ToLowerInvariant();
            if (!byLower.TryGetValue(key, out var list))
                byLower[key] = list = [];
            list.Add(p);
        }

        if (existingTrackedPaths != null)
            foreach (var p in existingTrackedPaths)
                Register(p);
        foreach (var p in uniqueCandidates)
            Register(p);

        List<IncompatiblePathRisk> risks = [];
        foreach (var path in uniqueCandidates)
        {
            List<IncompatiblePathReason> reasons = [];
            List<string> invalidChars = [];
            HashSet<string> seenInvalid = new(StringComparer.Ordinal);
            string? reservedName = null;
            bool trailingSpaceOrDot = false;

            foreach (var segment in path.Split('/'))
            {
                if (segment.Length == 0) continue;
                foreach (var ch in segment)
                {
                    if (ch <= 0x1F)
                    {
                        var token = $"0x{(int)ch:X2}";
                        if (seenInvalid.Add(token)) invalidChars.Add(token);
                    }
                    else if (ForbiddenWindowsChars.Contains(ch))
                    {
                        var token = ch.ToString();
                        if (seenInvalid.Add(token)) invalidChars.Add(token);
                    }
                }
                if (segment.EndsWith(' ') || segment.EndsWith('.'))
                    trailingSpaceOrDot = true;

                if (reservedName == null)
                {
                    var dot = segment.IndexOf('.');
                    var stem = dot >= 0 ? segment[..dot] : segment;
                    if (ReservedDeviceNames.Contains(stem))
                        reservedName = segment;
                }
            }

            if (invalidChars.Count > 0)
                reasons.Add(new(IncompatiblePathKind.InvalidCharacter, string.Join(" ", invalidChars)));
            if (reservedName != null)
                reasons.Add(new(IncompatiblePathKind.ReservedWindowsName, reservedName));
            if (trailingSpaceOrDot)
                reasons.Add(new(IncompatiblePathKind.TrailingSpaceOrDot, ""));

            var key = path.ToLowerInvariant();
            if (byLower.TryGetValue(key, out var matches))
            {
                var colliding = matches.FirstOrDefault(m => !string.Equals(m, path, StringComparison.Ordinal));
                if (colliding != null)
                    reasons.Add(new(IncompatiblePathKind.CaseCollision, colliding));
            }

            if (reasons.Count > 0)
                risks.Add(new(path, [.. reasons]));
        }
        return [.. risks];
    }

    public static bool ContainsCRLFText(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return false;
        var probe = Math.Min(data.Length, 8192);
        for (int i = 0; i < probe; i++)
            if (data[i] == 0x00)
                return false;
        for (int i = 0; i < data.Length - 1; i++)
            if (data[i] == 0x0D && data[i + 1] == 0x0A)
                return true;
        return false;
    }

    public static (string Mode, string Oid, string Path)[] ParseLsFilesStageOutput(string raw)
    {
        List<(string, string, string)> result = [];
        foreach (var entry in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab <= 0) continue;
            var meta = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (meta.Length != 3) continue;
            if (meta[2] != "0" || meta[0] is not ("100644" or "100755")) continue;
            var filePath = entry[(tab + 1)..];
            if (filePath.Length > 0) result.Add((meta[0], meta[1], filePath));
        }
        return [.. result];
    }

    public static Dictionary<string, (string IndexEol, string WorktreeEol, string Attr)> ParseLsFilesEolOutput(string raw)
    {
        Dictionary<string, (string, string, string)> map = new(StringComparer.Ordinal);
        foreach (var entry in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab <= 0) continue;
            var filePath = entry[(tab + 1)..];
            if (filePath.Length == 0) continue;
            string indexEol = "", worktreeEol = "", attr = "";
            foreach (var token in entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("i/", StringComparison.Ordinal)) indexEol = token[2..];
                else if (token.StartsWith("w/", StringComparison.Ordinal)) worktreeEol = token[2..];
                else if (token.StartsWith("attr/", StringComparison.Ordinal)) attr = token[5..];
            }
            map[filePath] = (indexEol, worktreeEol, attr);
        }
        return map;
    }

    public static Dictionary<string, long> ParseBatchCheckSizes(string raw)
    {
        Dictionary<string, long> sizes = new(StringComparer.Ordinal);
        foreach (var rawLine in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.TrimEnd('\r');
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
                sizes[parts[0]] = size;
        }
        return sizes;
    }

    public static string FormatByteSize(long bytes)
    {
        var safe = Math.Max(0L, bytes);
        if (safe >= 1024L * 1024L * 1024L)
            return $"{safe / (1024.0 * 1024.0 * 1024.0):F2} GB";
        if (safe >= 1024L * 1024L)
            return $"{safe / (1024.0 * 1024.0):F1} MB";
        if (safe >= 1024L)
            return $"{safe / 1024.0:F1} KB";
        return $"{safe} B";
    }
}

public sealed partial class Repository
{
    public async Task<PreCommitRiskReport> InspectPreCommitRisksAsync(
        IEnumerable<Change> files,
        string mode,
        Snapshot snapshot,
        long largeFileThresholdBytes = PreCommitRiskReport.DefaultLargeFileThresholdBytes,
        CancellationToken token = default)
    {
        bool isDetached = snapshot.IsDetachedHead;
        string? headOid = isDetached ? snapshot.Head : null;

        List<string> candidatePaths = [];
        HashSet<string> seenPaths = new(StringComparer.Ordinal);
        HashSet<string> untrackedSet = new(StringComparer.Ordinal);

        foreach (var file in files)
        {
            if (file.Code == 'D') continue;
            if (seenPaths.Add(file.Path)) candidatePaths.Add(file.Path);
            if (file.Code == '?') untrackedSet.Add(file.Path);
        }

        if (candidatePaths.Count == 0)
            return new PreCommitRiskReport(isDetached, headOid, [], [], [], largeFileThresholdBytes);

        var (trackedCode, trackedOut, _) = await GitResult(["ls-files", "-z"], token).ConfigureAwait(false);
        string[] existingTracked = trackedCode == 0
            ? trackedOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : [];

        var incompatiblePaths = PreCommitRiskAnalyzer.CheckIncompatiblePaths(candidatePaths, existingTracked);

        List<LargeFileRisk> largeFiles = [];
        List<CRLFFileRisk> crlfFiles = [];
        const int chunkSize = 100;

        if (string.Equals(mode, "staging", StringComparison.OrdinalIgnoreCase))
        {
            List<(string Mode, string Oid, string Path)> stageEntries = [];
            Dictionary<string, (string IndexEol, string WorktreeEol, string Attr)> eolMap = new(StringComparer.Ordinal);

            foreach (var chunk in candidatePaths.Chunk(chunkSize))
            {
                var (stageCode, stageOut, _) = await GitResult(
                    ["ls-files", "--stage", "-z", "--", .. chunk], token).ConfigureAwait(false);
                if (stageCode == 0)
                    stageEntries.AddRange(PreCommitRiskAnalyzer.ParseLsFilesStageOutput(stageOut));

                var (eolCode, eolOut, _) = await GitResult(
                    ["ls-files", "--eol", "-z", "--", .. chunk], token).ConfigureAwait(false);
                if (eolCode == 0)
                    foreach (var kv in PreCommitRiskAnalyzer.ParseLsFilesEolOutput(eolOut))
                        eolMap[kv.Key] = kv.Value;
            }

            var uniqueOids = stageEntries.Select(e => e.Oid).Distinct(StringComparer.Ordinal).ToArray();
            if (uniqueOids.Length > 0)
            {
                var stdin = string.Join('\n', uniqueOids) + "\n";
                var (sizeCode, sizeOut, _) = await GitResult(
                    ["cat-file", "--batch-check=%(objectname) %(objectsize)"], token, input: stdin).ConfigureAwait(false);
                if (sizeCode == 0)
                {
                    var sizes = PreCommitRiskAnalyzer.ParseBatchCheckSizes(sizeOut);
                    foreach (var entry in stageEntries)
                        if (sizes.TryGetValue(entry.Oid, out var size) && size >= largeFileThresholdBytes)
                            largeFiles.Add(new(entry.Path, size));
                }
            }

            foreach (var path in candidatePaths)
                if (eolMap.TryGetValue(path, out var eol) && eol.IndexEol is "crlf" or "mixed")
                    crlfFiles.Add(new(path));
        }
        else
        {
            var (autoCode, autoOut, _) = await GitResult(
                ["config", "--get", "core.autocrlf"], token).ConfigureAwait(false);
            var autocrlf = autoCode == 0 ? autoOut.Trim().ToLowerInvariant() : "";
            bool gitAutoNormalizes = autocrlf is "true" or "input";

            Dictionary<string, (string IndexEol, string WorktreeEol, string Attr)> eolMap = new(StringComparer.Ordinal);
            var trackedCandidates = candidatePaths.Where(p => !untrackedSet.Contains(p)).ToArray();
            if (!gitAutoNormalizes && trackedCandidates.Length > 0)
            {
                foreach (var chunk in trackedCandidates.Chunk(chunkSize))
                {
                    var (eolCode, eolOut, _) = await GitResult(
                        ["ls-files", "--eol", "-z", "--", .. chunk], token).ConfigureAwait(false);
                    if (eolCode == 0)
                        foreach (var kv in PreCommitRiskAnalyzer.ParseLsFilesEolOutput(eolOut))
                            eolMap[kv.Key] = kv.Value;
                }
            }

            const int maxProbeBytes = 256 * 1024;
            foreach (var relPath in candidatePaths)
            {
                var fullPath = Path.Combine(Root, relPath);
                try
                {
                    var info = new FileInfo(fullPath);
                    if (!info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                        continue;
                    if (info.Length >= largeFileThresholdBytes)
                        largeFiles.Add(new(relPath, info.Length));

                    if (!gitAutoNormalizes)
                    {
                        if (eolMap.TryGetValue(relPath, out var eol))
                        {
                            if (eol.WorktreeEol is "crlf" or "mixed")
                                crlfFiles.Add(new(relPath));
                        }
                        else if (untrackedSet.Contains(relPath))
                        {
                            using var stream = File.OpenRead(fullPath);
                            var buffer = new byte[Math.Min(maxProbeBytes, (int)Math.Min(info.Length, maxProbeBytes))];
                            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                            if (read > 0 && PreCommitRiskAnalyzer.ContainsCRLFText(buffer.AsSpan(0, read)))
                                crlfFiles.Add(new(relPath));
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        return new PreCommitRiskReport(
            isDetached,
            headOid,
            [.. largeFiles],
            [.. crlfFiles],
            incompatiblePaths,
            largeFileThresholdBytes);
    }
}
