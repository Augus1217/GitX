import Foundation

// MARK: - Presets

enum RepoSettingsSection: String, CaseIterable, Identifiable, Sendable {
    case identity
    case gitignore
    case aiPrivacy

    var id: String { rawValue }

    var icon: String {
        switch self {
        case .identity: return "person.crop.circle.fill"
        case .gitignore: return "eye.slash.fill"
        case .aiPrivacy: return "sparkles"
        }
    }

    func title(in lang: AppLanguage) -> String {
        switch self {
        case .identity: return lang.t("身份与远端", "Identity & Remote")
        case .gitignore: return ".gitignore"
        case .aiPrivacy: return lang.t("AI 与隐私", "AI & Privacy")
        }
    }
}

enum AIPrivacyPreset {
    static let commonSensitivePatterns: [String] = [
        ".env",
        ".env.*",
        "*.pem",
        "*.key",
        "*.p12",
        "*.pfx",
        "id_rsa*",
        "*secret*",
        "credentials*.json"
    ]

    static func appendCommonSensitivePatterns(to existing: String) -> String {
        let lines = existing
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
            .split(separator: "\n", omittingEmptySubsequences: false)
            .map { $0.trimmingCharacters(in: .whitespaces) }

        var seen = Set(lines.filter { !$0.isEmpty && !$0.hasPrefix("#") })
        let result = existing.trimmingCharacters(in: .whitespacesAndNewlines)
        var toAdd: [String] = []
        for pattern in commonSensitivePatterns where !seen.contains(pattern) {
            seen.insert(pattern)
            toAdd.append(pattern)
        }
        guard !toAdd.isEmpty else { return existing }
        if result.isEmpty {
            return toAdd.joined(separator: "\n")
        }
        return result + "\n" + toAdd.joined(separator: "\n")
    }
}

// MARK: - Rule Models

enum AIPrivacyRuleSource: Equatable, Hashable, Sendable {
    case globalRules
    case repoFile(relativePath: String)
    case repositoryRules
    case protectedChangeList

    func displayLabel(in lang: AppLanguage = L10n.current) -> String {
        switch self {
        case .globalRules:
            return lang.t("全局规则", "Global rules")
        case let .repoFile(relativePath):
            return relativePath
        case .repositoryRules:
            return lang.t("仓库规则", "Repo rules")
        case .protectedChangeList:
            return lang.t("保护变更列表", "Protected changelist")
        }
    }
}

struct AIPrivacyRuleMatch: Equatable, Hashable, Sendable {
    let source: AIPrivacyRuleSource
    let lineNumber: Int
    let pattern: String
    let matchedPath: String

    func badgeText(in lang: AppLanguage = L10n.current) -> String {
        if source == .protectedChangeList {
            return source.displayLabel(in: lang)
        }
        let loc = lineNumber > 0 ? "\(source.displayLabel(in: lang)):\(lineNumber)" : source.displayLabel(in: lang)
        return "\(loc) · \(pattern)"
    }
}

struct AIPrivacyRuleSourceSummary: Identifiable, Equatable, Sendable {
    let source: AIPrivacyRuleSource
    let ruleCount: Int

    var id: String {
        switch source {
        case .globalRules: return "global"
        case let .repoFile(relativePath): return "file:\(relativePath)"
        case .repositoryRules: return "repo"
        case .protectedChangeList: return "protected"
        }
    }
}

struct AIPrivacyRuleSet: Equatable, Sendable {
    let source: AIPrivacyRuleSource
    let baseDirectory: String
    let content: String
}

struct AIPrivacyCandidate: Equatable, Sendable {
    let path: String
    let oldPath: String?

    init(path: String, oldPath: String? = nil) {
        self.path = path
        self.oldPath = oldPath
    }

    init(_ change: GitFileChange) {
        self.path = change.path
        self.oldPath = change.oldPath
    }
}

struct AIExcludedFile: Identifiable, Equatable, Sendable {
    let path: String
    let oldPath: String?
    let change: GitFileChange?
    let match: AIPrivacyRuleMatch

    var id: String {
        if let oldPath, !oldPath.isEmpty {
            return "\(oldPath)->\(path)"
        }
        return path
    }

    var matchedOldPath: Bool {
        guard let oldPath, !oldPath.isEmpty else { return false }
        let normalizedOld = AIPrivacyRuleEngine.normalizePath(oldPath)
        let normalizedMatched = AIPrivacyRuleEngine.normalizePath(match.matchedPath)
        let normalizedCurrent = AIPrivacyRuleEngine.normalizePath(path)
        return normalizedMatched == normalizedOld && normalizedOld != normalizedCurrent
    }
}

struct AIPrivacyEvaluation: Equatable, Sendable {
    let totalCount: Int
    let includedPaths: [String]
    let excludedFiles: [AIExcludedFile]
    let loadedSources: [AIPrivacyRuleSourceSummary]
    let warnings: [String]

    var excludedCount: Int { excludedFiles.count }
    var includedCount: Int { includedPaths.count }
}

// MARK: - Resolved Service & Preview Payload

enum ResolvedAIService: Equatable, Sendable {
    case global(config: AIConfig, profileName: String?)
    case repositoryProfile(profile: AIProfile, config: AIConfig)
    case missingRepositoryProfile(name: String)

    var effectiveConfig: AIConfig? {
        switch self {
        case let .global(config, _): return config
        case let .repositoryProfile(_, config): return config
        case .missingRepositoryProfile: return nil
        }
    }

    var isMissingProfile: Bool {
        if case .missingRepositoryProfile = self { return true }
        return false
    }

    var selectedProfileName: String? {
        switch self {
        case .global: return nil
        case let .repositoryProfile(profile, _): return profile.name
        case let .missingRepositoryProfile(name): return name
        }
    }

    var endpointHost: String {
        effectiveConfig?.validEndpoint?.host ?? ""
    }

    var modelName: String {
        effectiveConfig?.model.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
    }

    func sourceBadgeTitle(in lang: AppLanguage) -> String {
        switch self {
        case .global:
            return lang.t("跟随全局", "Global")
        case .repositoryProfile:
            return lang.t("仓库专属", "Repo Profile")
        case .missingRepositoryProfile:
            return lang.t("配置已失效", "Profile Missing")
        }
    }

    func displayTitle(in lang: AppLanguage) -> String {
        switch self {
        case let .global(config, profileName):
            if let profileName, !profileName.isEmpty {
                return lang.t("全局 · \(profileName)", "Global · \(profileName)")
            }
            if let host = config.validEndpoint?.host {
                return lang.t("全局 · \(host)", "Global · \(host)")
            }
            return lang.t("全局默认服务", "Global default")
        case let .repositoryProfile(profile, _):
            return profile.name
        case let .missingRepositoryProfile(name):
            return lang.t("缺失配置：\(name)", "Missing profile: \(name)")
        }
    }
}

struct AIDiffPayload: Equatable, Sendable {
    let diff: String
    let isTruncated: Bool
    let originalCharCount: Int
    let maxChars: Int

    static let defaultMaxChars = 12_000
    static let empty = AIDiffPayload(diff: "", isTruncated: false, originalCharCount: 0, maxChars: defaultMaxChars)
}

struct PendingAISendReview: Identifiable, Equatable {
    let id: UUID
    let scopeLabel: String
    let mode: ChangesViewMode
    let allCandidates: [GitFileChange]
    let includedCandidates: [GitFileChange]
    let excludedFiles: [AIExcludedFile]
    let loadedSources: [AIPrivacyRuleSourceSummary]
    let warnings: [String]
    let resolvedService: ResolvedAIService
    let payload: AIDiffPayload
    let language: AppLanguage
    let explicitLanguage: Bool

    init(
        id: UUID = UUID(),
        scopeLabel: String,
        mode: ChangesViewMode,
        allCandidates: [GitFileChange],
        includedCandidates: [GitFileChange],
        excludedFiles: [AIExcludedFile],
        loadedSources: [AIPrivacyRuleSourceSummary],
        warnings: [String],
        resolvedService: ResolvedAIService,
        payload: AIDiffPayload,
        language: AppLanguage,
        explicitLanguage: Bool
    ) {
        self.id = id
        self.scopeLabel = scopeLabel
        self.mode = mode
        self.allCandidates = allCandidates
        self.includedCandidates = includedCandidates
        self.excludedFiles = excludedFiles
        self.loadedSources = loadedSources
        self.warnings = warnings
        self.resolvedService = resolvedService
        self.payload = payload
        self.language = language
        self.explicitLanguage = explicitLanguage
    }
}

// MARK: - Rule Engine (gitignore compatible)

enum AIPrivacyRuleEngine {
    static let supportedIgnoreFileNames = [".aiignore", ".cursorignore", ".aiexclude"]
    static let maxIgnoreFileBytes = 1_048_576

    static func normalizePath(_ raw: String) -> String {
        var path = raw.replacingOccurrences(of: "\\", with: "/")
        while path.hasPrefix("./") {
            path.removeFirst(2)
        }
        while path.hasPrefix("/") {
            path.removeFirst()
        }
        while path.hasSuffix("/") {
            path.removeLast()
        }
        return path
    }

    static func detectRootIgnoreFiles(at repoPath: String) -> [(name: String, exists: Bool)] {
        let fm = FileManager.default
        let rootURL = URL(fileURLWithPath: repoPath, isDirectory: true)
        return supportedIgnoreFileNames.map { name in
            let fileURL = rootURL.appendingPathComponent(name)
            var isDir: ObjCBool = false
            let exists = fm.fileExists(atPath: fileURL.path, isDirectory: &isDir) && !isDir.boolValue
            return (name: name, exists: exists)
        }
    }

    static func evaluate(
        changes: [GitFileChange],
        repoPath: String,
        globalPatterns: String,
        repoPatterns: String,
        ignoreCase: Bool = false
    ) -> AIPrivacyEvaluation {
        let candidates = changes.map(AIPrivacyCandidate.init)
        let byPath = Dictionary(changes.map { ($0.path, $0) }, uniquingKeysWith: { first, _ in first })
        let rawEval = evaluate(
            candidates: candidates,
            repoPath: repoPath,
            globalPatterns: globalPatterns,
            repoPatterns: repoPatterns,
            ignoreCase: ignoreCase
        )
        let enrichedExcluded = rawEval.excludedFiles.map { item in
            AIExcludedFile(
                path: item.path,
                oldPath: item.oldPath,
                change: byPath[item.path],
                match: item.match
            )
        }
        return AIPrivacyEvaluation(
            totalCount: rawEval.totalCount,
            includedPaths: rawEval.includedPaths,
            excludedFiles: enrichedExcluded,
            loadedSources: rawEval.loadedSources,
            warnings: rawEval.warnings
        )
    }

    static func evaluate(
        candidates: [AIPrivacyCandidate],
        repoPath: String,
        globalPatterns: String,
        repoPatterns: String,
        ignoreCase: Bool = false
    ) -> AIPrivacyEvaluation {
        var ruleSets: [AIPrivacyRuleSet] = []
        var warnings: [String] = []

        // 1. Global extra patterns (lowest priority)
        if !globalPatterns.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            ruleSets.append(AIPrivacyRuleSet(source: .globalRules, baseDirectory: "", content: globalPatterns))
        }

        // 2. Repo ignore files discovered strictly along root + candidate ancestor directories
        let ancestorDirs = collectAncestorDirectories(for: candidates)
        let fm = FileManager.default
        let rootURL = URL(fileURLWithPath: repoPath, isDirectory: true)
        for dir in ancestorDirs {
            for fileName in supportedIgnoreFileNames {
                let relativePath = dir.isEmpty ? fileName : "\(dir)/\(fileName)"
                let fileURL = rootURL.appendingPathComponent(relativePath)
                var isDir: ObjCBool = false
                guard fm.fileExists(atPath: fileURL.path, isDirectory: &isDir), !isDir.boolValue else {
                    continue
                }
                do {
                    let attrs = try fm.attributesOfItem(atPath: fileURL.path)
                    if let fileSize = attrs[.size] as? NSNumber, fileSize.int64Value > Int64(maxIgnoreFileBytes) {
                        warnings.append(L10n.t(
                            "排除文件 \(relativePath) 超过 1 MB 上限，未能加载。请精简规则后重试。",
                            "Exclusion file \(relativePath) exceeds the 1 MB limit and could not be loaded."
                        ))
                        continue
                    }
                    let data = try Data(contentsOf: fileURL)
                    if data.count > maxIgnoreFileBytes {
                        warnings.append(L10n.t(
                            "排除文件 \(relativePath) 超过 1 MB 上限，未能加载。请精简规则后重试。",
                            "Exclusion file \(relativePath) exceeds the 1 MB limit and could not be loaded."
                        ))
                        continue
                    }
                    let content = String(data: data, encoding: .utf8) ?? String(decoding: data, as: UTF8.self)
                    ruleSets.append(AIPrivacyRuleSet(
                        source: .repoFile(relativePath: relativePath),
                        baseDirectory: dir,
                        content: content
                    ))
                } catch {
                    warnings.append(L10n.t(
                        "无法读取排除文件 \(relativePath)：\(error.localizedDescription)",
                        "Failed to read exclusion file \(relativePath): \(error.localizedDescription)"
                    ))
                }
            }
        }

        // 3. Repository extra patterns (highest priority)
        if !repoPatterns.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            ruleSets.append(AIPrivacyRuleSet(source: .repositoryRules, baseDirectory: "", content: repoPatterns))
        }

        let evaluated = evaluate(candidates: candidates, ruleSets: ruleSets, ignoreCase: ignoreCase)
        return AIPrivacyEvaluation(
            totalCount: evaluated.totalCount,
            includedPaths: evaluated.includedPaths,
            excludedFiles: evaluated.excludedFiles,
            loadedSources: evaluated.loadedSources,
            warnings: warnings + evaluated.warnings
        )
    }

    static func evaluate(
        candidates: [AIPrivacyCandidate],
        ruleSets: [AIPrivacyRuleSet],
        ignoreCase: Bool = false
    ) -> AIPrivacyEvaluation {
        var compiledRules: [CompiledRule] = []
        var loadedSources: [AIPrivacyRuleSourceSummary] = []

        for ruleSet in ruleSets {
            let parsed = parseRules(from: ruleSet, ignoreCase: ignoreCase)
            if !parsed.isEmpty {
                compiledRules.append(contentsOf: parsed)
                loadedSources.append(AIPrivacyRuleSourceSummary(source: ruleSet.source, ruleCount: parsed.count))
            }
        }

        var includedPaths: [String] = []
        var excludedFiles: [AIExcludedFile] = []

        for candidate in candidates {
            let normalizedPath = normalizePath(candidate.path)
            let normalizedOld = candidate.oldPath.map(normalizePath).flatMap { $0.isEmpty ? nil : $0 }

            let pathMatch = match(path: normalizedPath, against: compiledRules, ignoreCase: ignoreCase)
            let oldMatch = normalizedOld.flatMap { old in
                old == normalizedPath ? nil : match(path: old, against: compiledRules, ignoreCase: ignoreCase)
            }

            if let hit = pathMatch ?? oldMatch {
                excludedFiles.append(AIExcludedFile(
                    path: candidate.path,
                    oldPath: candidate.oldPath,
                    change: nil,
                    match: hit
                ))
            } else {
                includedPaths.append(candidate.path)
            }
        }

        return AIPrivacyEvaluation(
            totalCount: candidates.count,
            includedPaths: includedPaths,
            excludedFiles: excludedFiles,
            loadedSources: loadedSources,
            warnings: []
        )
    }

    private static func collectAncestorDirectories(for candidates: [AIPrivacyCandidate]) -> [String] {
        var dirs = Set<String>([""])
        for candidate in candidates {
            for raw in [candidate.path, candidate.oldPath].compactMap({ $0 }) {
                let normalized = normalizePath(raw)
                let components = normalized.split(separator: "/").map(String.init)
                if components.count <= 1 { continue }
                var running = ""
                for idx in 0..<(components.count - 1) {
                    running = running.isEmpty ? components[idx] : "\(running)/\(components[idx])"
                    dirs.insert(running)
                }
            }
        }
        return dirs.sorted { lhs, rhs in
            let lhsDepth = lhs.isEmpty ? 0 : lhs.split(separator: "/").count
            let rhsDepth = rhs.isEmpty ? 0 : rhs.split(separator: "/").count
            if lhsDepth != rhsDepth { return lhsDepth < rhsDepth }
            return lhs < rhs
        }
    }

    // MARK: - Rule Parsing & Matching

    private struct CompiledRule {
        let source: AIPrivacyRuleSource
        let baseDirectory: String
        let lineNumber: Int
        let rawPattern: String
        let isNegated: Bool
        let directoryOnly: Bool
        let anchored: Bool
        let requiresChildAfterDoubleStar: Bool
        let segments: [String]
    }

    private static func match(path normalizedPath: String, against rules: [CompiledRule], ignoreCase: Bool) -> AIPrivacyRuleMatch? {
        guard !normalizedPath.isEmpty else { return nil }
        var activeExclusion: AIPrivacyRuleMatch?

        for rule in rules {
            guard matches(rule: rule, normalizedPath: normalizedPath, ignoreCase: ignoreCase) else { continue }
            if rule.isNegated {
                activeExclusion = nil
            } else {
                activeExclusion = AIPrivacyRuleMatch(
                    source: rule.source,
                    lineNumber: rule.lineNumber,
                    pattern: rule.rawPattern,
                    matchedPath: normalizedPath
                )
            }
        }
        return activeExclusion
    }

    private static func parseRules(from ruleSet: AIPrivacyRuleSet, ignoreCase: Bool) -> [CompiledRule] {
        _ = ignoreCase
        let normalizedBase = normalizePath(ruleSet.baseDirectory)
        let normalizedContent = ruleSet.content
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
        let lines = normalizedContent.split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
        var rules: [CompiledRule] = []

        for (index, originalLine) in lines.enumerated() {
            var line = originalLine
            if line.hasPrefix("#") { continue }
            line = trimTrailingUnescapedSpaces(line)
            if line.isEmpty { continue }

            let rawPattern = line
            var isNegated = false
            if line.hasPrefix("!") {
                isNegated = true
                line.removeFirst()
                if line.isEmpty { continue }
            }

            // Detect trailing unescaped '/'
            var directoryOnly = false
            while hasTrailingUnescapedSlash(line) {
                directoryOnly = true
                line.removeLast()
            }
            if line.isEmpty { continue }

            var anchored = false
            if line.hasPrefix("/") {
                anchored = true
                while line.hasPrefix("/") { line.removeFirst() }
            } else if containsUnescapedSlash(line) {
                anchored = true
            }
            if line.isEmpty { continue }

            let requiresChildAfterDoubleStar = line.hasSuffix("/**") && !isTrailingDoubleStarEscaped(line)
            let segments = splitUnescapedSlashes(line)
            guard !segments.isEmpty else { continue }

            rules.append(CompiledRule(
                source: ruleSet.source,
                baseDirectory: normalizedBase,
                lineNumber: index + 1,
                rawPattern: rawPattern,
                isNegated: isNegated,
                directoryOnly: directoryOnly,
                anchored: anchored,
                requiresChildAfterDoubleStar: requiresChildAfterDoubleStar,
                segments: segments
            ))
        }
        return rules
    }

    private static func matches(rule: CompiledRule, normalizedPath: String, ignoreCase: Bool) -> Bool {
        let relPath: String
        if rule.baseDirectory.isEmpty {
            relPath = normalizedPath
        } else {
            let prefix = rule.baseDirectory + "/"
            if ignoreCase {
                guard normalizedPath.lowercased().hasPrefix(prefix.lowercased()) else { return false }
            } else {
                guard normalizedPath.hasPrefix(prefix) else { return false }
            }
            relPath = String(normalizedPath.dropFirst(prefix.count))
        }
        guard !relPath.isEmpty else { return false }

        let pathSegments = relPath.split(separator: "/").map(String.init)
        guard !pathSegments.isEmpty else { return false }

        let parentCount = max(0, pathSegments.count - 1)

        if !rule.anchored {
            let patternSeg = rule.segments[0]
            if rule.directoryOnly {
                for idx in 0..<parentCount {
                    if matchSegment(patternSeg, against: pathSegments[idx], ignoreCase: ignoreCase) {
                        return true
                    }
                }
                return false
            } else {
                for seg in pathSegments {
                    if matchSegment(patternSeg, against: seg, ignoreCase: ignoreCase) {
                        return true
                    }
                }
                return false
            }
        }

        // Anchored rule:
        // If directoryOnly, match strictly against ancestor directory prefixes (length 1...parentCount).
        // If not directoryOnly, match either the full path (length pathSegments.count) or any ancestor prefix.
        let maxPrefixLen = rule.directoryOnly ? parentCount : pathSegments.count
        guard maxPrefixLen >= 1 else { return false }

        if rule.requiresChildAfterDoubleStar {
            // `foo/**` must match at least one path segment under `foo`
            let prefixPattern = Array(rule.segments.dropLast())
            if prefixPattern.isEmpty {
                return true
            }
            guard parentCount >= 1 else { return false }
            for dirLen in 1...parentCount {
                let prefix = Array(pathSegments.prefix(dirLen))
                if matchSegments(prefixPattern, against: prefix, ignoreCase: ignoreCase) {
                    return true
                }
            }
            return false
        }

        for len in 1...maxPrefixLen {
            if len == pathSegments.count && rule.directoryOnly { continue }
            let slice = Array(pathSegments.prefix(len))
            if matchSegments(rule.segments, against: slice, ignoreCase: ignoreCase) {
                return true
            }
        }
        return false
    }

    private static func matchSegments(_ pattern: [String], against path: [String], ignoreCase: Bool) -> Bool {
        var memo = Set<Int>()
        let pCount = pattern.count
        let sCount = path.count

        func dp(_ pi: Int, _ si: Int) -> Bool {
            if pi == pCount { return si == sCount }
            let key = pi * (sCount + 1) + si
            if memo.contains(key) { return false }

            let seg = pattern[pi]
            if seg == "**" {
                // Skip consecutive `**`
                var nextPi = pi + 1
                while nextPi < pCount && pattern[nextPi] == "**" {
                    nextPi += 1
                }
                if nextPi == pCount { return true }
                for k in si...sCount {
                    if dp(nextPi, k) { return true }
                }
                memo.insert(key)
                return false
            }

            guard si < sCount else {
                memo.insert(key)
                return false
            }
            if matchSegment(seg, against: path[si], ignoreCase: ignoreCase) && dp(pi + 1, si + 1) {
                return true
            }
            memo.insert(key)
            return false
        }

        return dp(0, 0)
    }

    private static func matchSegment(_ pattern: String, against text: String, ignoreCase: Bool) -> Bool {
        let p = Array(pattern)
        let t = Array(text)
        let pCount = p.count
        let tCount = t.count

        func charsEqual(_ a: Character, _ b: Character) -> Bool {
            if ignoreCase {
                return String(a).lowercased() == String(b).lowercased()
            }
            return a == b
        }

        func charInRange(_ ch: Character, from start: Character, to end: Character) -> Bool {
            if ignoreCase {
                let c = String(ch).lowercased()
                let lo = String(start).lowercased()
                let hi = String(end).lowercased()
                return c >= lo && c <= hi
            }
            return ch >= start && ch <= end
        }

        var memo = Set<Int>()

        func dp(_ pi: Int, _ ti: Int) -> Bool {
            if pi == pCount { return ti == tCount }
            let key = pi * (tCount + 1) + ti
            if memo.contains(key) { return false }

            let ch = p[pi]
            if ch == "*" {
                var nextPi = pi + 1
                while nextPi < pCount && p[nextPi] == "*" { nextPi += 1 }
                for k in ti...tCount {
                    if dp(nextPi, k) { return true }
                }
                memo.insert(key)
                return false
            }

            if ch == "?" {
                let matched = ti < tCount && dp(pi + 1, ti + 1)
                if !matched { memo.insert(key) }
                return matched
            }

            if ch == "\\" {
                let nextPi = pi + 1
                let literal = nextPi < pCount ? p[nextPi] : "\\"
                let advance = nextPi < pCount ? 2 : 1
                let matched = ti < tCount && charsEqual(literal, t[ti]) && dp(pi + advance, ti + 1)
                if !matched { memo.insert(key) }
                return matched
            }

            if ch == "[" {
                if let (matchedClass, afterBracket) = matchCharClass(p, from: pi, target: ti < tCount ? t[ti] : nil, charsEqual: charsEqual, charInRange: charInRange) {
                    let ok = matchedClass && ti < tCount && dp(afterBracket, ti + 1)
                    if !ok { memo.insert(key) }
                    return ok
                }
            }

            let matched = ti < tCount && charsEqual(ch, t[ti]) && dp(pi + 1, ti + 1)
            if !matched { memo.insert(key) }
            return matched
        }

        return dp(0, 0)
    }

    private static func matchCharClass(
        _ p: [Character],
        from start: Int,
        target: Character?,
        charsEqual: (Character, Character) -> Bool,
        charInRange: (Character, Character, Character) -> Bool
    ) -> (matched: Bool, nextIndex: Int)? {
        var idx = start + 1
        guard idx < p.count else { return nil }
        var negated = false
        if p[idx] == "!" || p[idx] == "^" {
            negated = true
            idx += 1
        }
        guard idx < p.count else { return nil }

        var matched = false
        var first = true
        while idx < p.count {
            if p[idx] == "]" && !first {
                guard target != nil else { return (false, idx + 1) }
                return (negated ? !matched : matched, idx + 1)
            }
            first = false

            var c1: Character
            if p[idx] == "\\" && idx + 1 < p.count {
                c1 = p[idx + 1]
                idx += 2
            } else {
                c1 = p[idx]
                idx += 1
            }

            if idx + 1 < p.count && p[idx] == "-" && p[idx + 1] != "]" {
                idx += 1
                var c2: Character
                if p[idx] == "\\" && idx + 1 < p.count {
                    c2 = p[idx + 1]
                    idx += 2
                } else {
                    c2 = p[idx]
                    idx += 1
                }
                if let target, charInRange(target, c1, c2) {
                    matched = true
                }
            } else if let target, charsEqual(c1, target) {
                matched = true
            }
        }
        // Unclosed '[' -> treat literally
        return nil
    }

    private static func trimTrailingUnescapedSpaces(_ line: String) -> String {
        var chars = Array(line)
        while let last = chars.last, last == " " || last == "\t" {
            var backslashCount = 0
            var i = chars.count - 2
            while i >= 0 && chars[i] == "\\" {
                backslashCount += 1
                i -= 1
            }
            if backslashCount % 2 == 1 {
                break
            }
            chars.removeLast()
        }
        return String(chars)
    }

    private static func hasTrailingUnescapedSlash(_ line: String) -> Bool {
        let chars = Array(line)
        guard chars.last == "/" else { return false }
        var backslashCount = 0
        var i = chars.count - 2
        while i >= 0 && chars[i] == "\\" {
            backslashCount += 1
            i -= 1
        }
        return backslashCount % 2 == 0
    }

    private static func isTrailingDoubleStarEscaped(_ line: String) -> Bool {
        guard line.hasSuffix("/**") else { return true }
        let chars = Array(line)
        let slashIndex = chars.count - 3
        var backslashCount = 0
        var i = slashIndex - 1
        while i >= 0 && chars[i] == "\\" {
            backslashCount += 1
            i -= 1
        }
        return backslashCount % 2 == 1
    }

    private static func containsUnescapedSlash(_ line: String) -> Bool {
        let chars = Array(line)
        var escaped = false
        for ch in chars {
            if escaped {
                escaped = false
                continue
            }
            if ch == "\\" {
                escaped = true
                continue
            }
            if ch == "/" {
                return true
            }
        }
        return false
    }

    private static func splitUnescapedSlashes(_ line: String) -> [String] {
        var segments: [String] = []
        var current = ""
        var escaped = false
        for ch in line {
            if escaped {
                current.append("\\")
                current.append(ch)
                escaped = false
                continue
            }
            if ch == "\\" {
                escaped = true
                continue
            }
            if ch == "/" {
                if !current.isEmpty {
                    segments.append(current)
                    current = ""
                }
                continue
            }
            current.append(ch)
        }
        if escaped {
            current.append("\\")
        }
        if !current.isEmpty {
            segments.append(current)
        }
        return segments
    }
}
