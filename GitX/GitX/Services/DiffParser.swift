import Foundation

enum DiffParser {
    static func parse(diffText: String, maxLines: Int = 6000) -> [DiffFile] {
        guard !diffText.isEmpty else { return [] }

        let rawLines = diffText.split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
        var files: [DiffFile] = []

        var currentOldPath: String?
        var currentNewPath: String?
        var currentIsBinary = false
        var currentIsTruncated = false
        var currentHunks: [DiffHunk] = []
        var currentRawLines: [String] = []

        var hunkHeader: String?
        var hunkOldStart = 0
        var hunkOldCount = 0
        var hunkNewStart = 0
        var hunkNewCount = 0
        var oldCursor = 0
        var newCursor = 0
        var hunkLines: [DiffLine] = []

        var nextLineID = 1
        var nextHunkID = 1
        var totalParsedLines = 0

        func flushHunk() {
            guard let header = hunkHeader else { return }
            let highlighted = applyInlineHighlights(to: hunkLines)
            currentHunks.append(DiffHunk(
                id: nextHunkID,
                header: header,
                oldStart: hunkOldStart,
                oldCount: hunkOldCount,
                newStart: hunkNewStart,
                newCount: hunkNewCount,
                lines: highlighted
            ))
            nextHunkID += 1
            hunkHeader = nil
            hunkLines.removeAll(keepingCapacity: true)
        }

        func flushFile() {
            flushHunk()
            if let newPath = currentNewPath ?? currentOldPath {
                files.append(DiffFile(
                    oldPath: currentOldPath,
                    newPath: newPath,
                    isBinary: currentIsBinary,
                    isTruncated: currentIsTruncated,
                    hunks: currentHunks,
                    rawText: currentRawLines.joined(separator: "\n")
                ))
            }
            currentOldPath = nil
            currentNewPath = nil
            currentIsBinary = false
            currentIsTruncated = false
            currentHunks.removeAll(keepingCapacity: true)
            currentRawLines.removeAll(keepingCapacity: true)
        }

        for (idx, line) in rawLines.enumerated() {
            if idx == rawLines.count - 1 && line.isEmpty {
                continue
            }

            if line.hasPrefix("diff --git ") {
                flushFile()
                currentRawLines.append(line)
                let pair = parseGitHeaderPaths(line)
                currentOldPath = pair.old
                currentNewPath = pair.new
                continue
            }

            if totalParsedLines >= maxLines {
                currentIsTruncated = true
                continue
            }

            currentRawLines.append(line)

            if line.hasPrefix("Binary files ") || line.hasPrefix("GIT binary patch") {
                currentIsBinary = true
                continue
            }

            if line.hasPrefix("--- ") && hunkHeader == nil {
                if let path = parseFileHeaderPath(line.dropFirst(4), prefix: "a/"), path != "/dev/null" {
                    currentOldPath = path
                }
                continue
            }

            if line.hasPrefix("+++ ") && hunkHeader == nil {
                if let path = parseFileHeaderPath(line.dropFirst(4), prefix: "b/"), path != "/dev/null" {
                    currentNewPath = path
                }
                continue
            }

            if hunkHeader == nil {
                // 纯重命名和复制没有正文路径，用扩展头确定各自的完整文件名。
                if line.hasPrefix("rename from ") || line.hasPrefix("copy from ") {
                    let prefix = line.hasPrefix("rename") ? "rename from " : "copy from "
                    currentOldPath = decodePath(line.dropFirst(prefix.count))
                    continue
                }
                if line.hasPrefix("rename to ") || line.hasPrefix("copy to ") {
                    let prefix = line.hasPrefix("rename") ? "rename to " : "copy to "
                    currentNewPath = decodePath(line.dropFirst(prefix.count))
                    continue
                }
            }

            if line.hasPrefix("@@ ") {
                flushHunk()
                hunkHeader = line
                if let range = parseHunkHeader(line) {
                    hunkOldStart = range.oldStart
                    hunkOldCount = range.oldCount
                    hunkNewStart = range.newStart
                    hunkNewCount = range.newCount
                    oldCursor = range.oldStart
                    newCursor = range.newStart
                }
                continue
            }

            guard hunkHeader != nil else { continue }

            totalParsedLines += 1
            if line.hasPrefix("+") {
                hunkLines.append(DiffLine(
                    id: nextLineID,
                    kind: .addition,
                    oldLineNumber: nil,
                    newLineNumber: newCursor,
                    content: String(line.dropFirst())
                ))
                newCursor += 1
            } else if line.hasPrefix("-") {
                hunkLines.append(DiffLine(
                    id: nextLineID,
                    kind: .deletion,
                    oldLineNumber: oldCursor,
                    newLineNumber: nil,
                    content: String(line.dropFirst())
                ))
                oldCursor += 1
            } else if line.hasPrefix(" ") {
                hunkLines.append(DiffLine(
                    id: nextLineID,
                    kind: .context,
                    oldLineNumber: oldCursor,
                    newLineNumber: newCursor,
                    content: String(line.dropFirst())
                ))
                oldCursor += 1
                newCursor += 1
            } else if line.hasPrefix("\\") {
                hunkLines.append(DiffLine(
                    id: nextLineID,
                    kind: .meta,
                    oldLineNumber: nil,
                    newLineNumber: nil,
                    content: line
                ))
            } else {
                hunkLines.append(DiffLine(
                    id: nextLineID,
                    kind: .context,
                    oldLineNumber: oldCursor,
                    newLineNumber: newCursor,
                    content: line
                ))
                oldCursor += 1
                newCursor += 1
            }
            nextLineID += 1
        }

        flushFile()
        return files
    }

    /// 为单个差异块生成可由 git apply 应用的补丁。
    static func buildHunkPatch(filePath: String, oldPath: String? = nil, hunk: DiffHunk) -> String {
        var lines = patchHeader(oldPath: oldPath ?? filePath, newPath: filePath)
        lines.append(hunk.header)

        for line in hunk.lines {
            switch line.kind {
            case .context:
                lines.append(" " + line.content)
            case .addition:
                lines.append("+" + line.content)
            case .deletion:
                lines.append("-" + line.content)
            case .meta:
                lines.append(line.content)
            }
        }
        return lines.joined(separator: "\n") + "\n"
    }

    /// Pairs hunk lines into aligned left/right rows for side-by-side rendering.
    static func buildSideBySideRows(for hunk: DiffHunk) -> [SideBySideDiffRow] {
        var rows: [SideBySideDiffRow] = []
        rows.reserveCapacity(hunk.lines.count)
        let lines = hunk.lines
        var i = 0
        var nextID = 1
        var lastKind: DiffLineKind? = nil

        while i < lines.count {
            let line = lines[i]
            switch line.kind {
            case .context:
                rows.append(SideBySideDiffRow(id: nextID, left: line, right: line))
                nextID += 1
                lastKind = .context
                i += 1

            case .deletion:
                var deletions: [DiffLine] = []
                while i < lines.count && lines[i].kind == .deletion {
                    deletions.append(lines[i])
                    i += 1
                }
                var delMeta: DiffLine? = nil
                if i < lines.count && lines[i].kind == .meta {
                    delMeta = lines[i]
                    i += 1
                }

                var additions: [DiffLine] = []
                while i < lines.count && lines[i].kind == .addition {
                    additions.append(lines[i])
                    i += 1
                }
                var addMeta: DiffLine? = nil
                if i < lines.count && lines[i].kind == .meta {
                    addMeta = lines[i]
                    i += 1
                }

                let pairCount = max(deletions.count, additions.count)
                for k in 0..<pairCount {
                    let left = k < deletions.count ? deletions[k] : nil
                    let right = k < additions.count ? additions[k] : nil
                    rows.append(SideBySideDiffRow(id: nextID, left: left, right: right))
                    nextID += 1
                }
                if delMeta != nil || addMeta != nil {
                    rows.append(SideBySideDiffRow(id: nextID, left: delMeta, right: addMeta))
                    nextID += 1
                }
                lastKind = additions.isEmpty ? .deletion : .addition

            case .addition:
                rows.append(SideBySideDiffRow(id: nextID, left: nil, right: line))
                nextID += 1
                lastKind = .addition
                i += 1

            case .meta:
                switch lastKind {
                case .deletion:
                    rows.append(SideBySideDiffRow(id: nextID, left: line, right: nil))
                case .addition:
                    rows.append(SideBySideDiffRow(id: nextID, left: nil, right: line))
                default:
                    rows.append(SideBySideDiffRow(id: nextID, left: line, right: line))
                }
                nextID += 1
                i += 1
            }
        }

        return rows
    }

    /// Generates a valid unified diff patch containing only the selected addition/deletion lines.
    /// Supports single-line, multi-line, and cross-hunk selections within a single file.
    static func buildLinesPatch(
        file: DiffFile,
        selectedLineIDs: Set<Int>,
        action: DiffLinePatchAction
    ) -> String? {
        guard !selectedLineIDs.isEmpty else { return nil }
        let isReverse = (action == .unstage || action == .discard)
        var hunkPatches: [String] = []
        var runningDelta = 0

        for hunk in file.hunks {
            let hasSelectedChange = hunk.lines.contains {
                ($0.kind == .addition || $0.kind == .deletion) && selectedLineIDs.contains($0.id)
            }
            guard hasSelectedChange else { continue }

            var bodyLines: [String] = []
            var oldCount = 0
            var newCount = 0
            var lastLineEmitted = false

            for line in hunk.lines {
                let isSelected = selectedLineIDs.contains(line.id)
                switch line.kind {
                case .context:
                    bodyLines.append(" " + line.content)
                    oldCount += 1
                    newCount += 1
                    lastLineEmitted = true

                case .deletion:
                    if isReverse {
                        if isSelected {
                            bodyLines.append("-" + line.content)
                            oldCount += 1
                            lastLineEmitted = true
                        } else {
                            lastLineEmitted = false
                        }
                    } else {
                        if isSelected {
                            bodyLines.append("-" + line.content)
                            oldCount += 1
                        } else {
                            bodyLines.append(" " + line.content)
                            oldCount += 1
                            newCount += 1
                        }
                        lastLineEmitted = true
                    }

                case .addition:
                    if isReverse {
                        if isSelected {
                            bodyLines.append("+" + line.content)
                            newCount += 1
                        } else {
                            bodyLines.append(" " + line.content)
                            oldCount += 1
                            newCount += 1
                        }
                        lastLineEmitted = true
                    } else {
                        if isSelected {
                            bodyLines.append("+" + line.content)
                            newCount += 1
                            lastLineEmitted = true
                        } else {
                            lastLineEmitted = false
                        }
                    }

                case .meta:
                    if lastLineEmitted {
                        bodyLines.append(line.content)
                    }
                }
            }

            guard !bodyLines.isEmpty else { continue }

            let oldStart: Int
            let newStart: Int
            if isReverse {
                newStart = hunk.newStart
                if newCount == 0 && oldCount > 0 {
                    oldStart = hunk.newStart == 0 ? 1 : (hunk.newStart + 1 + runningDelta)
                } else {
                    oldStart = hunk.newStart + runningDelta
                }
                runningDelta += (oldCount - newCount)
            } else {
                oldStart = hunk.oldStart
                if oldCount == 0 && newCount > 0 {
                    newStart = hunk.oldStart == 0 ? 1 : (hunk.oldStart + 1 + runningDelta)
                } else {
                    newStart = hunk.oldStart + runningDelta
                }
                runningDelta += (newCount - oldCount)
            }

            hunkPatches.append("@@ -\(oldStart),\(oldCount) +\(newStart),\(newCount) @@")
            hunkPatches.append(contentsOf: bodyLines)
        }

        guard !hunkPatches.isEmpty else { return nil }

        var lines = patchHeader(oldPath: file.oldPath ?? file.newPath, newPath: file.newPath)
        lines.append(contentsOf: hunkPatches)
        return lines.joined(separator: "\n") + "\n"
    }

    /// Computes paired deletion/addition inline character highlight ranges using common prefix/suffix.
    private static func applyInlineHighlights(to lines: [DiffLine]) -> [DiffLine] {
        var result = lines
        var i = 0
        while i < result.count {
            if result[i].kind == .deletion {
                let delStart = i
                while i < result.count && result[i].kind == .deletion { i += 1 }
                let delEnd = i
                let addStart = i
                while i < result.count && result[i].kind == .addition { i += 1 }
                let addEnd = i

                let pairCount = min(delEnd - delStart, addEnd - addStart)
                for p in 0..<pairCount {
                    let dIdx = delStart + p
                    let aIdx = addStart + p
                    let (dRanges, aRanges) = diffCharacterRanges(
                        old: result[dIdx].content,
                        new: result[aIdx].content
                    )
                    result[dIdx].highlightRanges = dRanges
                    result[aIdx].highlightRanges = aRanges
                }
            } else {
                i += 1
            }
        }
        return result
    }

    private static func diffCharacterRanges(old: String, new: String) -> ([Range<Int>], [Range<Int>]) {
        let oldChars = Array(old)
        let newChars = Array(new)
        let oldLen = oldChars.count
        let newLen = newChars.count

        if oldLen == 0 || newLen == 0 || oldLen > 500 || newLen > 500 {
            return ([], [])
        }

        var prefix = 0
        let minLen = min(oldLen, newLen)
        while prefix < minLen && oldChars[prefix] == newChars[prefix] {
            prefix += 1
        }

        var suffix = 0
        while suffix < (minLen - prefix) && oldChars[oldLen - 1 - suffix] == newChars[newLen - 1 - suffix] {
            suffix += 1
        }

        let oldChangedEnd = oldLen - suffix
        let newChangedEnd = newLen - suffix

        // Only highlight when the lines share meaningful similarity
        let shared = prefix + suffix
        let maxLen = max(oldLen, newLen)
        guard shared > 0 && Double(shared) / Double(maxLen) >= 0.2 else {
            return ([], [])
        }

        let oldRange = prefix < oldChangedEnd ? [prefix..<oldChangedEnd] : []
        let newRange = prefix < newChangedEnd ? [prefix..<newChangedEnd] : []
        return (oldRange, newRange)
    }

    /// 解析文件级差异头。未加引号的路径也可能含空格。
    private static func parseGitHeaderPaths(_ line: String) -> (old: String?, new: String?) {
        let paths = line.dropFirst("diff --git ".count)
        guard let firstSpace = paths.firstIndex(of: " ") else { return (nil, decodePath(paths)) }

        // 保留没有标准前缀的差异头原有的分隔方式。
        var pair = (
            old: parseFileHeaderPath(paths[..<firstSpace], prefix: "a/"),
            new: parseFileHeaderPath(paths[paths.index(after: firstSpace)...], prefix: "b/")
        )
        for separator in paths.indices where paths[separator] == " " {
            let right = paths[paths.index(after: separator)...]
            guard right.hasPrefix("b/") || right.hasPrefix("\"b/"),
                  let old = parseFileHeaderPath(paths[..<separator], prefix: "a/"),
                  let new = parseFileHeaderPath(right, prefix: "b/") else { continue }
            // 同名路径可以消除文件名含「 b/」时的歧义。不同名路径稍后由扩展头确认。
            if old == new { return (old, new) }
            pair = (old, new)
        }
        return pair
    }

    /// 读取正文文件头，移除 Git 在路径后添加的制表符及差异前缀。
    private static func parseFileHeaderPath(_ field: Substring, prefix: String) -> String? {
        let token = field.prefix { $0 != "\t" }
        guard let path = decodePath(token) else { return nil }
        return path.hasPrefix(prefix) ? String(path.dropFirst(prefix.count)) : path
    }

    /// Git 的八进制转义表示字节，必须拼回 UTF-8 后再解码。
    private static func decodePath(_ token: Substring) -> String? {
        guard token.first == "\"" else { return String(token) }
        guard token.count >= 2, token.last == "\"" else { return nil }
        var input = token.dropFirst().dropLast().utf8.makeIterator()
        var bytes: [UInt8] = []
        while let byte = input.next() {
            if byte != UInt8(ascii: "\\") {
                guard byte != UInt8(ascii: "\"") else { return nil }
                bytes.append(byte)
                continue
            }
            guard let escape = input.next() else { return nil }
            switch escape {
            case UInt8(ascii: "a"): bytes.append(7)
            case UInt8(ascii: "b"): bytes.append(8)
            case UInt8(ascii: "t"): bytes.append(9)
            case UInt8(ascii: "n"): bytes.append(10)
            case UInt8(ascii: "v"): bytes.append(11)
            case UInt8(ascii: "f"): bytes.append(12)
            case UInt8(ascii: "r"): bytes.append(13)
            case UInt8(ascii: "\""), UInt8(ascii: "\\"): bytes.append(escape)
            case 48...51:
                guard let middle = input.next(), (48...55).contains(middle),
                      let last = input.next(), (48...55).contains(last) else { return nil }
                bytes.append((escape - 48) * 64 + (middle - 48) * 8 + (last - 48))
            default:
                return nil
            }
        }
        return String(bytes: bytes, encoding: .utf8)
    }

    /// 两种暂存方式共用同一种路径编码，避免补丁把转义误当成文件名。
    private static func patchHeader(oldPath: String, newPath: String) -> [String] {
        let before = quotePatchPath("a/" + oldPath)
        let after = quotePatchPath("b/" + newPath)
        return ["diff --git \(before) \(after)", "--- \(before)", "+++ \(after)"]
    }

    /// 补丁路径含空白或特殊字节时加引号，并按 Git 的格式转义。
    private static func quotePatchPath(_ path: String) -> String {
        // 空格可留在引号内，其余特殊字符用三位八进制字节表示。
        func needsEscape(_ byte: UInt8) -> Bool {
            byte < 32 || byte >= 127 || byte == UInt8(ascii: "\"") || byte == UInt8(ascii: "\\")
        }
        guard path.utf8.contains(where: { $0 == 32 || needsEscape($0) }) else { return path }
        var quoted = "\""
        for byte in path.utf8 {
            if needsEscape(byte) {
                quoted += "\\\(byte >> 6)\((byte >> 3) & 7)\(byte & 7)"
            } else {
                quoted.unicodeScalars.append(UnicodeScalar(byte))
            }
        }
        return quoted + "\""
    }

    private static func parseHunkHeader(_ header: String) -> (oldStart: Int, oldCount: Int, newStart: Int, newCount: Int)? {
        // @@ -oldStart,oldCount +newStart,newCount @@
        let scanner = header.split(separator: " ")
        guard scanner.count >= 3 else { return nil }
        let oldPart = scanner[1].dropFirst() // drop '-'
        let newPart = scanner[2].dropFirst() // drop '+'

        let oldNums = oldPart.split(separator: ",").compactMap { Int($0) }
        let newNums = newPart.split(separator: ",").compactMap { Int($0) }
        guard let oldStart = oldNums.first, let newStart = newNums.first else { return nil }
        let oldCount = oldNums.count > 1 ? oldNums[1] : 1
        let newCount = newNums.count > 1 ? newNums[1] : 1
        return (oldStart, oldCount, newStart, newCount)
    }
}
