import AppKit
import Foundation
import SwiftUI
import Testing
@testable import GitX

struct AIPrivacyRuleEngineTests {
    @Test func evaluatesGitignoreSyntaxAndPrecedence() {
        let ruleSets = [
            AIPrivacyRuleSet(source: .globalRules, baseDirectory: "", content: """
            # global comment
            *.key
            dist/
            config.txt\\ 
            \\#hashfile.txt
            !important.key
            """),
            AIPrivacyRuleSet(source: .repoFile(relativePath: ".aiignore"), baseDirectory: "", content: """
            /root-only.json
            a/**/b.txt
            **/secret/**
            log-?.txt
            data-[0-9].csv
            keep-me.key
            """),
            AIPrivacyRuleSet(source: .repoFile(relativePath: ".cursorignore"), baseDirectory: "", content: """
            !keep-me.key
            cursor-only.md
            """),
            AIPrivacyRuleSet(source: .repoFile(relativePath: "packages/api/.aiexclude"), baseDirectory: "packages/api", content: """
            local.cfg
            !nested/public.key
            """),
            AIPrivacyRuleSet(source: .repositoryRules, baseDirectory: "", content: """
            !packages/api/local.cfg
            """)
        ]

        let candidates: [AIPrivacyCandidate] = [
            .init(path: "server.key"),
            .init(path: "important.key"),
            .init(path: "dist/app.js"),
            .init(path: "dist"),
            .init(path: "config.txt "),
            .init(path: "#hashfile.txt"),
            .init(path: "root-only.json"),
            .init(path: "sub/root-only.json"),
            .init(path: "a/b.txt"),
            .init(path: "a/x/y/b.txt"),
            .init(path: "foo/secret/bar.txt"),
            .init(path: "secret/top.txt"),
            .init(path: "log-1.txt"),
            .init(path: "log-12.txt"),
            .init(path: "data-5.csv"),
            .init(path: "data-a.csv"),
            .init(path: "keep-me.key"),
            .init(path: "cursor-only.md"),
            .init(path: "packages/api/local.cfg"),
            .init(path: "packages/api/nested/public.key"),
            .init(path: "packages/web/local.cfg")
        ]

        let eval = AIPrivacyRuleEngine.evaluate(candidates: candidates, ruleSets: ruleSets, ignoreCase: false)
        let excluded = Set(eval.excludedFiles.map(\.path))
        let included = Set(eval.includedPaths)

        #expect(excluded.contains("server.key"))
        #expect(included.contains("important.key"))
        #expect(excluded.contains("dist/app.js"))
        #expect(included.contains("dist")) // dir-only must not exclude file named `dist`
        #expect(excluded.contains("config.txt "))
        #expect(excluded.contains("#hashfile.txt"))
        #expect(excluded.contains("root-only.json"))
        #expect(included.contains("sub/root-only.json")) // anchored
        #expect(excluded.contains("a/b.txt"))
        #expect(excluded.contains("a/x/y/b.txt"))
        #expect(excluded.contains("foo/secret/bar.txt"))
        #expect(excluded.contains("secret/top.txt"))
        #expect(excluded.contains("log-1.txt"))
        #expect(included.contains("log-12.txt"))
        #expect(excluded.contains("data-5.csv"))
        #expect(included.contains("data-a.csv"))
        #expect(included.contains("keep-me.key")) // negated by .cursorignore
        #expect(excluded.contains("cursor-only.md"))
        #expect(included.contains("packages/api/local.cfg")) // negated by repoRules (highest priority)
        #expect(included.contains("packages/api/nested/public.key")) // negated in subdir
        #expect(included.contains("packages/web/local.cfg")) // outside packages/api scope
    }

    @Test func meetsG02Acceptance18Exclude5Leave13AndReportsReasons() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("gitx-g02-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        try ".env\n*.pem\n".write(to: dir.appendingPathComponent(".aiignore"), atomically: true, encoding: .utf8)
        try "build/\n".write(to: dir.appendingPathComponent(".cursorignore"), atomically: true, encoding: .utf8)
        let sub = dir.appendingPathComponent("tests", isDirectory: true)
        try FileManager.default.createDirectory(at: sub, withIntermediateDirectories: true)
        try "local.secret.json\n".write(to: sub.appendingPathComponent(".aiexclude"), atomically: true, encoding: .utf8)

        let candidates: [AIPrivacyCandidate] = [
            // 5 excluded
            .init(path: ".env"),
            .init(path: "certs/prod.pem"),
            .init(path: "build/bundle.js"),
            .init(path: "tests/local.secret.json"),
            .init(path: "config/token.key"),
            // 13 included
            .init(path: "src/App.swift"),
            .init(path: "src/Model.swift"),
            .init(path: "src/Service.swift"),
            .init(path: "src/View.swift"),
            .init(path: "src/Router.swift"),
            .init(path: "src/Utils.swift"),
            .init(path: "src/Theme.swift"),
            .init(path: "src/Store.swift"),
            .init(path: "src/Worker.swift"),
            .init(path: "tests/UnitTests.swift"),
            .init(path: "README.md"),
            .init(path: "Package.swift"),
            .init(path: "docs/guide.md")
        ]

        let eval = AIPrivacyRuleEngine.evaluate(
            candidates: candidates,
            repoPath: dir.path,
            globalPatterns: "*.key",
            repoPatterns: "",
            ignoreCase: false
        )

        #expect(eval.totalCount == 18)
        #expect(eval.excludedCount == 5)
        #expect(eval.includedCount == 13)
        #expect(eval.warnings.isEmpty)

        let byPath = Dictionary(uniqueKeysWithValues: eval.excludedFiles.map { ($0.path, $0.match) })
        #expect(byPath[".env"]?.source == .repoFile(relativePath: ".aiignore"))
        #expect(byPath[".env"]?.lineNumber == 1)
        #expect(byPath["certs/prod.pem"]?.lineNumber == 2)
        #expect(byPath["build/bundle.js"]?.source == .repoFile(relativePath: ".cursorignore"))
        #expect(byPath["tests/local.secret.json"]?.source == .repoFile(relativePath: "tests/.aiexclude"))
        #expect(byPath["config/token.key"]?.source == .globalRules)
    }

    @Test func excludesRenamedFileWhenOldPathMatches() {
        let ruleSets = [
            AIPrivacyRuleSet(source: .repoFile(relativePath: ".aiignore"), baseDirectory: "", content: ".env.secret")
        ]
        let eval = AIPrivacyRuleEngine.evaluate(
            candidates: [AIPrivacyCandidate(path: "docs/renamed.txt", oldPath: ".env.secret")],
            ruleSets: ruleSets
        )
        #expect(eval.includedCount == 0)
        #expect(eval.excludedCount == 1)
        #expect(eval.excludedFiles.first?.matchedOldPath == true)
    }

    @Test func reportsWarningWhenIgnoreFileExceedsSizeLimit() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("gitx-oversize-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let huge = String(repeating: "a\n", count: 600_000) // > 1 MiB
        try huge.write(to: dir.appendingPathComponent(".aiignore"), atomically: true, encoding: .utf8)

        let eval = AIPrivacyRuleEngine.evaluate(
            candidates: [.init(path: "src/main.swift")],
            repoPath: dir.path,
            globalPatterns: "",
            repoPatterns: ""
        )
        #expect(!eval.warnings.isEmpty)
        #expect(eval.warnings.first?.contains(".aiignore") == true)
    }

    @Test func respectsIgnoreCaseFlagAndAppendsPresetWithoutDuplicates() {
        let rules = [AIPrivacyRuleSet(source: .globalRules, baseDirectory: "", content: "*.KEY")]
        let sensitive = AIPrivacyRuleEngine.evaluate(candidates: [.init(path: "a.key")], ruleSets: rules, ignoreCase: false)
        let insensitive = AIPrivacyRuleEngine.evaluate(candidates: [.init(path: "a.key")], ruleSets: rules, ignoreCase: true)
        #expect(sensitive.excludedCount == 0)
        #expect(insensitive.excludedCount == 1)

        let appended = AIPrivacyPreset.appendCommonSensitivePatterns(to: ".env\ncustom.log")
        let lines = appended.split(separator: "\n").map(String.init)
        #expect(lines.filter { $0 == ".env" }.count == 1)
        #expect(lines.contains("custom.log"))
        #expect(lines.contains("*.pem"))
        #expect(lines.contains("credentials*.json"))
    }

    @Test func settingsAndRepositoryCodableStayBackwardCompatible() throws {
        let oldSettingsJSON = Data(#"{"themeMode":"light"}"#.utf8)
        let decodedSettings = try JSONDecoder().decode(AppSettings.self, from: oldSettingsJSON)
        #expect(decodedSettings.aiExcludePatterns.isEmpty)
        #expect(decodedSettings.confirmAISendPreview == true)

        let oldRepoJSON = Data(#"{"name":"demo","path":"/tmp/demo"}"#.utf8)
        let decodedRepo = try JSONDecoder().decode(SavedRepository.self, from: oldRepoJSON)
        #expect(decodedRepo.aiProfileName == nil)
        #expect(decodedRepo.aiExcludePatterns.isEmpty)

        var settings = AppSettings()
        settings.aiExcludePatterns = "*.secret"
        settings.confirmAISendPreview = false
        let roundTripped = try JSONDecoder().decode(AppSettings.self, from: JSONEncoder().encode(settings))
        #expect(roundTripped.aiExcludePatterns == "*.secret")
        #expect(roundTripped.confirmAISendPreview == false)
    }
}

@MainActor
struct AIPrivacyIntegrationTests {
    private func makeTempRepo() throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("gitx-ai-repo-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        try runGit(["init", "-b", "main"], in: dir)
        try runGit(["config", "user.name", "GitX Test"], in: dir)
        try runGit(["config", "user.email", "test@example.com"], in: dir)
        try "hello\n".write(to: dir.appendingPathComponent("app.txt"), atomically: true, encoding: .utf8)
        try "initial\n".write(to: dir.appendingPathComponent("secrets.env"), atomically: true, encoding: .utf8)
        try runGit(["add", "."], in: dir)
        try runGit(["commit", "-m", "init"], in: dir)
        return dir
    }

    private func runGit(_ args: [String], in dir: URL) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/git")
        process.arguments = args
        process.currentDirectoryURL = dir
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe
        try process.run()
        process.waitUntilExit()
        if process.terminationStatus != 0 {
            let output = String(decoding: pipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
            throw NSError(domain: "GitTest", code: Int(process.terminationStatus), userInfo: [NSLocalizedDescriptionKey: output])
        }
    }

    @Test func filtersDiffAtSourceAndPreventsEmptyPathspecOrWildcardLeakage() async throws {
        let repo = try makeTempRepo()
        defer { try? FileManager.default.removeItem(at: repo) }

        try "safe change\n".write(to: repo.appendingPathComponent("app.txt"), atomically: true, encoding: .utf8)
        try "API_SECRET=TOP_SECRET_DO_NOT_SEND\n".write(to: repo.appendingPathComponent("secrets.env"), atomically: true, encoding: .utf8)
        try "wildcard secret\n".write(to: repo.appendingPathComponent("file[1].secret"), atomically: true, encoding: .utf8)
        try "literal star\n".write(to: repo.appendingPathComponent("a*b.txt"), atomically: true, encoding: .utf8)
        try runGit(["--literal-pathspecs", "add", "--", "app.txt", "secrets.env", "file[1].secret", "a*b.txt"], in: repo)

        let safeChange = GitFileChange(
            path: "app.txt", oldPath: nil, indexKind: .modified, workTreeKind: nil,
            isStaged: true, isUnstaged: false, isUntracked: false, isConflicted: false
        )
        let starChange = GitFileChange(
            path: "a*b.txt", oldPath: nil, indexKind: .added, workTreeKind: nil,
            isStaged: true, isUnstaged: false, isUntracked: false, isConflicted: false
        )

        // Only safe files passed -> excluded secrets must never appear
        let staged = try await GitService.stagedDiffPayload(at: repo.path, files: [safeChange, starChange])
        #expect(staged.diff.contains("safe change"))
        #expect(staged.diff.contains("literal star"))
        #expect(!staged.diff.contains("TOP_SECRET_DO_NOT_SEND"))
        #expect(!staged.diff.contains("wildcard secret"))

        // Empty list guardrail -> must return empty, NOT dump full index
        let empty = try await GitService.stagedDiffPayload(at: repo.path, files: [])
        #expect(empty.diff.isEmpty)

        // Changelists diff guardrail
        let emptyCL = try await GitService.diffPayloadForFiles(at: repo.path, files: [])
        #expect(emptyCL.diff.isEmpty)

        let cl = try await GitService.diffPayloadForFiles(at: repo.path, files: [safeChange])
        #expect(cl.diff.contains("safe change"))
        #expect(!cl.diff.contains("TOP_SECRET_DO_NOT_SEND"))
    }

    @Test func endToEndPreviewCancelRepoRoutingAndMissingProfileBlock() async throws {
        let repoAURL = try makeTempRepo()
        let repoBURL = try makeTempRepo()
        let storeDir = FileManager.default.temporaryDirectory.appendingPathComponent("gitx-store-\(UUID().uuidString)")
        defer {
            try? FileManager.default.removeItem(at: repoAURL)
            try? FileManager.default.removeItem(at: repoBURL)
            try? FileManager.default.removeItem(at: storeDir)
        }

        // Repo A excludes secrets.env via .aiignore and stages both safe and secret edits
        try "secrets.env\n".write(to: repoAURL.appendingPathComponent(".aiignore"), atomically: true, encoding: .utf8)
        try "safe repo A feature\n".write(to: repoAURL.appendingPathComponent("app.txt"), atomically: true, encoding: .utf8)
        try "TOKEN=SUPER_SECRET_ALPHA\n".write(to: repoAURL.appendingPathComponent("secrets.env"), atomically: true, encoding: .utf8)
        try runGit(["add", "app.txt", "secrets.env"], in: repoAURL)

        // Repo B stages different edit
        try "repo B feature\n".write(to: repoBURL.appendingPathComponent("app.txt"), atomically: true, encoding: .utf8)
        try runGit(["add", "app.txt"], in: repoBURL)

        let store = AppStore(persistence: RepoStorePersistence(baseDirectory: storeDir))
        let globalConfig = AIConfig(
            isEnabled: true,
            preset: .custom,
            baseURL: "https://global-cloud.test/v1",
            apiKey: "global-key",
            model: "global-gpt",
            systemPrompt: "sys"
        )
        store.settings.aiConfig = globalConfig
        let localProfile = AIProfile(
            name: "Local Ollama",
            config: AIConfig(isEnabled: true, preset: .ollama, baseURL: "http://localhost:11434/v1", apiKey: "", model: "qwen2.5-coder")
        )
        store.settings.aiProfiles = [localProfile]
        store.settings.confirmAISendPreview = true

        let repoA = SavedRepository(name: "RepoA", path: repoAURL.path, aiProfileName: "Local Ollama")
        let repoB = SavedRepository(name: "RepoB", path: repoBURL.path, aiProfileName: nil)
        store.repositories = [repoA, repoB]

        let stubConfig = URLSessionConfiguration.ephemeral
        stubConfig.protocolClasses = [AIRecordingURLProtocol.self]
        let stubSession = URLSession(configuration: stubConfig)
        defer { stubSession.invalidateAndCancel() }
        AIRecordingURLProtocol.reset()

        let modelA = store.workspaceModel(for: repoA)
        modelA.aiURLSession = stubSession
        modelA.setChangesViewMode(.staging)
        await modelA.refreshStatusAndChanges()

        // 1. Preview opens without sending any network request
        await modelA.generateCommitMessageWithAI()
        let review = try #require(modelA.pendingAISendReview)
        #expect(AIRecordingURLProtocol.requests.isEmpty)
        #expect(review.excludedFiles.contains(where: { $0.path == "secrets.env" }))
        #expect(review.includedCandidates.contains(where: { $0.path == "app.txt" }))
        #expect(!review.payload.diff.contains("SUPER_SECRET_ALPHA"))
        if case let .repositoryProfile(profile, _) = review.resolvedService {
            #expect(profile.name == "Local Ollama")
        } else {
            Issue.record("Expected repositoryProfile for RepoA")
        }

        // 2. Cancelling sends zero requests
        modelA.cancelAISendReview()
        #expect(modelA.pendingAISendReview == nil)
        #expect(AIRecordingURLProtocol.requests.isEmpty)

        // 3. Confirming routes strictly to RepoA's profile and omits secret content
        await modelA.confirmAISendReview(
            service: review.resolvedService,
            payload: review.payload,
            excludedCount: review.excludedFiles.count,
            language: review.language,
            explicitLanguage: review.explicitLanguage
        )
        #expect(AIRecordingURLProtocol.requests.count == 1)
        let reqA = try #require(AIRecordingURLProtocol.requests.first)
        #expect(reqA.url == "http://localhost:11434/v1/chat/completions")
        #expect(reqA.body.contains("qwen2.5-coder"))
        #expect(reqA.body.contains("safe repo A feature"))
        #expect(!reqA.body.contains("SUPER_SECRET_ALPHA"))
        #expect(!reqA.body.contains("secrets.env"))

        // 4. RepoB resolves to Global cloud endpoint
        let modelB = store.workspaceModel(for: repoB)
        if case let .global(cfg, _) = modelB.resolvedCurrentAIService {
            #expect(cfg.baseURL == "https://global-cloud.test/v1")
            #expect(cfg.model == "global-gpt")
        } else {
            Issue.record("Expected global service for RepoB")
        }

        // 5. Deleting bound profile blocks fallback even when confirmAISendPreview == false
        AIRecordingURLProtocol.reset()
        store.settings.deleteAIProfile(localProfile)
        store.settings.aiConfig = globalConfig // restore global active config
        store.settings.confirmAISendPreview = false
        #expect(store.repositoriesUsingAIProfile(named: "Local Ollama").map(\.id) == [repoA.id])

        await modelA.generateCommitMessageWithAI()
        #expect(AIRecordingURLProtocol.requests.isEmpty)
        let blockedReview = try #require(modelA.pendingAISendReview)
        #expect(blockedReview.resolvedService.isMissingProfile)
        #expect(blockedReview.resolvedService.effectiveConfig == nil)
    }

    @Test func sheetsRenderInBothLanguagesAndThemes() throws {
        let storeDir = FileManager.default.temporaryDirectory.appendingPathComponent("gitx-render-\(UUID().uuidString)")
        let repoDir = FileManager.default.temporaryDirectory.appendingPathComponent("gitx-render-repo-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: repoDir, withIntermediateDirectories: true)
        defer {
            try? FileManager.default.removeItem(at: storeDir)
            try? FileManager.default.removeItem(at: repoDir)
        }

        let store = AppStore(persistence: RepoStorePersistence(baseDirectory: storeDir))
        let config = AIConfig(isEnabled: true, preset: .ollama, baseURL: "http://localhost:11434/v1", model: "qwen2.5-coder")
        store.settings.aiConfig = config
        store.settings.aiProfiles = [AIProfile(name: "Local Ollama", config: config)]
        let repo = SavedRepository(name: "RenderDemo", path: repoDir.path, aiProfileName: "Local Ollama")
        store.repositories = [repo]
        let model = store.workspaceModel(for: repo)

        let included = GitFileChange(
            path: "src/Feature.swift", oldPath: nil, indexKind: .modified, workTreeKind: nil,
            isStaged: true, isUnstaged: false, isUntracked: false, isConflicted: false
        )
        let excluded = AIExcludedFile(
            path: ".env",
            oldPath: nil,
            change: nil,
            match: AIPrivacyRuleMatch(source: .repoFile(relativePath: ".aiignore"), lineNumber: 1, pattern: ".env", matchedPath: ".env")
        )
        let review = PendingAISendReview(
            scopeLabel: "Staged",
            mode: .staging,
            allCandidates: [included],
            includedCandidates: [included],
            excludedFiles: [excluded],
            loadedSources: [AIPrivacyRuleSourceSummary(source: .repoFile(relativePath: ".aiignore"), ruleCount: 2)],
            warnings: [],
            resolvedService: store.settings.resolvedAIService(for: repo),
            payload: AIDiffPayload(diff: "diff --git a/src/Feature.swift b/src/Feature.swift\n+let ok = true\n", isTruncated: false, originalCharCount: 64, maxChars: 12_000),
            language: .zhHans,
            explicitLanguage: false
        )

        for language in AppLanguage.allCases {
            for scheme in [ColorScheme.light, .dark] {
                let sendSheet = AISendReviewSheet(model: model, review: review)
                    .environment(store)
                    .environment(\.appLanguage, language)
                    .environment(\.colorScheme, scheme)
                let sendSize = NSHostingView(rootView: sendSheet).fittingSize
                #expect(sendSize.width > 500 && sendSize.height > 400)

                let repoSheet = RepoSettingsSheet(model: model, initialSection: .aiPrivacy)
                    .environment(store)
                    .environment(\.appLanguage, language)
                    .environment(\.colorScheme, scheme)
                let repoSize = NSHostingView(rootView: repoSheet).fittingSize
                #expect(repoSize.width > 500 && repoSize.height > 400)
            }
        }
    }
}

private final class AIRecordingURLProtocol: URLProtocol, @unchecked Sendable {
    struct RecordedRequest: Sendable {
        let url: String
        let body: String
    }

    private static let lock = NSLock()
    private static var stored: [RecordedRequest] = []

    static var requests: [RecordedRequest] {
        lock.lock()
        defer { lock.unlock() }
        return stored
    }

    static func reset() {
        lock.lock()
        stored.removeAll()
        lock.unlock()
    }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        var bodyData = request.httpBody ?? Data()
        if bodyData.isEmpty, let stream = request.httpBodyStream {
            stream.open()
            defer { stream.close() }
            let buffer = UnsafeMutablePointer<UInt8>.allocate(capacity: 4096)
            defer { buffer.deallocate() }
            while stream.hasBytesAvailable {
                let read = stream.read(buffer, maxLength: 4096)
                if read > 0 { bodyData.append(buffer, count: read) }
                else { break }
            }
        }
        let record = RecordedRequest(
            url: request.url?.absoluteString ?? "",
            body: String(decoding: bodyData, as: UTF8.self)
        )
        Self.lock.lock()
        Self.stored.append(record)
        Self.lock.unlock()

        let json = #"{"choices":[{"message":{"role":"assistant","content":"feat: safe commit"}}]}"#
        let response = HTTPURLResponse(
            url: request.url ?? URL(string: "http://localhost")!,
            statusCode: 200,
            httpVersion: nil,
            headerFields: ["Content-Type": "application/json"]
        )!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(json.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}
