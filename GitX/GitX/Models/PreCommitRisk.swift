import Foundation

struct LargeFileRisk: Equatable, Hashable, Sendable {
    let path: String
    let byteSize: Int64
}

struct CRLFFileRisk: Equatable, Hashable, Sendable {
    let path: String
}

enum IncompatiblePathReason: Equatable, Hashable, Sendable {
    case invalidCharacter(String)
    case reservedWindowsName(String)
    case trailingSpaceOrDot
    case caseCollision(conflictingPath: String)

    func localizedLabel(in lang: AppLanguage) -> String {
        switch self {
        case .invalidCharacter(let chars):
            return lang.t("包含非法字符：\(chars)", "Invalid chars: \(chars)")
        case .reservedWindowsName(let name):
            return lang.t("Windows 保留名称：\(name)", "Reserved Windows name: \(name)")
        case .trailingSpaceOrDot:
            return lang.t("末尾含空格或点", "Trailing space or dot")
        case .caseCollision(let conflictingPath):
            return lang.t("大小写冲突：\(conflictingPath)", "Case collision: \(conflictingPath)")
        }
    }
}

struct IncompatiblePathRisk: Equatable, Hashable, Sendable {
    let path: String
    let reasons: [IncompatiblePathReason]
}

struct PreCommitRiskReport: Equatable, Sendable {
    static let defaultLargeFileThresholdBytes: Int64 = 10 * 1024 * 1024

    static let empty = PreCommitRiskReport(
        isDetachedHead: false,
        detachedHeadOID: nil,
        largeFiles: [],
        crlfFiles: [],
        incompatiblePaths: [],
        largeFileThresholdBytes: defaultLargeFileThresholdBytes
    )

    let isDetachedHead: Bool
    let detachedHeadOID: String?
    let largeFiles: [LargeFileRisk]
    let crlfFiles: [CRLFFileRisk]
    let incompatiblePaths: [IncompatiblePathRisk]
    let largeFileThresholdBytes: Int64

    var hasFileRisks: Bool {
        !largeFiles.isEmpty || !crlfFiles.isEmpty || !incompatiblePaths.isEmpty
    }

    var isEmpty: Bool {
        !isDetachedHead && !hasFileRisks
    }

    var totalRiskCount: Int {
        (isDetachedHead ? 1 : 0) + largeFiles.count + crlfFiles.count + incompatiblePaths.count
    }
}

enum PreCommitRiskAnalyzer {
    private static let forbiddenWindowsChars: Set<Character> = ["<", ">", ":", "\"", "\\", "|", "?", "*"]
    private static let reservedDeviceNames: Set<String> = [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    ]

    static func checkIncompatiblePaths(
        _ candidatePaths: [String],
        existingTrackedPaths: [String] = []
    ) -> [IncompatiblePathRisk] {
        var uniqueCandidates: [String] = []
        var seenCandidates = Set<String>()
        for path in candidatePaths where !path.isEmpty {
            if seenCandidates.insert(path).inserted {
                uniqueCandidates.append(path)
            }
        }

        // Build case-folded lookup across both candidates and existing tracked paths.
        var byLower: [String: [String]] = [:]
        var seenAll = Set<String>()
        for path in existingTrackedPaths + uniqueCandidates where !path.isEmpty {
            guard seenAll.insert(path).inserted else { continue }
            byLower[path.lowercased(), default: []].append(path)
        }

        var risks: [IncompatiblePathRisk] = []
        for path in uniqueCandidates {
            var reasons: [IncompatiblePathReason] = []
            var invalidChars: [String] = []
            var seenInvalid = Set<String>()
            var reservedName: String?
            var hasTrailingSpaceOrDot = false

            for segmentSubstring in path.split(separator: "/", omittingEmptySubsequences: false) {
                let segment = String(segmentSubstring)
                guard !segment.isEmpty else { continue }

                for scalar in segment.unicodeScalars {
                    if scalar.value <= 0x1F {
                        let token = String(format: "0x%02X", scalar.value)
                        if seenInvalid.insert(token).inserted {
                            invalidChars.append(token)
                        }
                    }
                }
                for ch in segment where forbiddenWindowsChars.contains(ch) {
                    let token = String(ch)
                    if seenInvalid.insert(token).inserted {
                        invalidChars.append(token)
                    }
                }

                if segment.hasSuffix(" ") || segment.hasSuffix(".") {
                    hasTrailingSpaceOrDot = true
                }

                if reservedName == nil {
                    let base = segment.split(separator: ".", maxSplits: 1, omittingEmptySubsequences: false).first
                        .map { $0.uppercased() } ?? ""
                    if reservedDeviceNames.contains(base) {
                        reservedName = segment
                    }
                }
            }

            if !invalidChars.isEmpty {
                reasons.append(.invalidCharacter(invalidChars.joined(separator: " ")))
            }
            if let reservedName {
                reasons.append(.reservedWindowsName(reservedName))
            }
            if hasTrailingSpaceOrDot {
                reasons.append(.trailingSpaceOrDot)
            }
            if let colliding = byLower[path.lowercased()]?.first(where: { $0 != path }) {
                reasons.append(.caseCollision(conflictingPath: colliding))
            }

            if !reasons.isEmpty {
                risks.append(IncompatiblePathRisk(path: path, reasons: reasons))
            }
        }
        return risks
    }

    static func containsCRLFText(_ data: Data) -> Bool {
        guard data.count >= 2 else { return false }
        let binaryProbeCount = min(data.count, 8192)
        for index in 0..<binaryProbeCount {
            if data[data.index(data.startIndex, offsetBy: index)] == 0x00 {
                return false
            }
        }
        var previous: UInt8 = 0
        for byte in data {
            if previous == 0x0D && byte == 0x0A {
                return true
            }
            previous = byte
        }
        return false
    }

    static func parseLsFilesStageOutput(_ raw: String) -> [(mode: String, oid: String, path: String)] {
        var result: [(mode: String, oid: String, path: String)] = []
        for entry in raw.split(separator: "\0", omittingEmptySubsequences: true) {
            guard let tabIndex = entry.firstIndex(of: "\t") else { continue }
            let meta = entry[..<tabIndex].split(separator: " ")
            guard meta.count == 3 else { continue }
            let mode = String(meta[0])
            let oid = String(meta[1])
            let stage = meta[2]
            guard stage == "0", mode == "100644" || mode == "100755" else { continue }
            let filePath = String(entry[entry.index(after: tabIndex)...])
            guard !filePath.isEmpty else { continue }
            result.append((mode: mode, oid: oid, path: filePath))
        }
        return result
    }

    static func parseLsFilesEolOutput(_ raw: String) -> [String: (indexEol: String, worktreeEol: String, attr: String)] {
        var map: [String: (indexEol: String, worktreeEol: String, attr: String)] = [:]
        for entry in raw.split(separator: "\0", omittingEmptySubsequences: true) {
            guard let tabIndex = entry.firstIndex(of: "\t") else { continue }
            let filePath = String(entry[entry.index(after: tabIndex)...])
            guard !filePath.isEmpty else { continue }
            let meta = entry[..<tabIndex]
            var indexEol = ""
            var worktreeEol = ""
            var attr = ""
            for token in meta.split(separator: " ") {
                if token.hasPrefix("i/") {
                    indexEol = String(token.dropFirst(2))
                } else if token.hasPrefix("w/") {
                    worktreeEol = String(token.dropFirst(2))
                } else if token.hasPrefix("attr/") {
                    attr = String(token.dropFirst(5))
                }
            }
            map[filePath] = (indexEol: indexEol, worktreeEol: worktreeEol, attr: attr)
        }
        return map
    }

    static func parseBatchCheckSizes(_ raw: String) -> [String: Int64] {
        var sizes: [String: Int64] = [:]
        for line in raw.split(separator: "\n", omittingEmptySubsequences: true) {
            let parts = line.split(separator: " ")
            guard parts.count == 2, let size = Int64(parts[1]) else { continue }
            sizes[String(parts[0])] = size
        }
        return sizes
    }

    static func formatByteSize(_ bytes: Int64) -> String {
        let formatter = ByteCountFormatter()
        formatter.countStyle = .binary
        formatter.allowedUnits = bytes >= 1024 * 1024 ? [.useMB, .useGB] : [.useKB, .useBytes]
        return formatter.string(fromByteCount: max(0, bytes))
    }
}
