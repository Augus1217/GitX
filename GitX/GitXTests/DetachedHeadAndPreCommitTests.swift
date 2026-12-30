import AppKit
import Foundation
import SwiftUI
import Testing
@testable import GitX

struct DetachedHeadAndPreCommitTests {
    private let root = FileManager.default.temporaryDirectory
        .appendingPathComponent("GitX-detached-risks-\(UUID().uuidString)")
    private var path: String { root.appendingPathComponent("repo").path }

    @discardableResult
    private func git(_ args: String...) async throws -> String {
        try await GitRunner.shared.run(args: args, in: path).stdout
    }

    private func write(_ name: String, _ text: String) throws {
        let url = URL(fileURLWithPath: path).appendingPathComponent(name)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try text.write(to: url, atomically: true, encoding: .utf8)
    }

    private func writeData(_ name: String, _ data: Data) throws {
        let url = URL(fileURLWithPath: path).appendingPathComponent(name)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: url)
    }

    private func prepareBaseRepo() async throws -> String {
        try write("base.txt", "hello\n")
        try await git("init", "-b", "main")
        try await git("config", "user.name", "Tester")
        try await git("config", "user.email", "tester@example.invalid")
        try await git("config", "commit.gpgsign", "false")
        try await git("config", "core.hooksPath", ".git/no-hooks")
        try await git("config", "core.autocrlf", "false")
        try await git("add", "-A")
        try await git("commit", "-m", "base commit")
        return try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)
    }

    // MARK: - P0-B-01 (S01): Containing Refs

    @Test func parsesContainingRefsSkippingSymbolicRefsAndPrioritizingCurrentBranch() {
        let raw = [
            "refs/heads/zeta\0",
            "refs/heads/feature/login\0",
            "refs/heads/main\0",
            "refs/heads/main\0",
            "refs/remotes/origin/HEAD\0refs/remotes/origin/main",
            "refs/remotes/origin/main\0",
            "refs/remotes/upstream/develop\0",
            "refs/tags/v1.2.0\0",
            "refs/tags/v1.1.0\0"
        ].joined(separator: "\n")

        let parsed = CommitContainingRefs.parse(
            commitHash: "abc1234",
            raw: raw,
            currentBranch: "feature/login",
            lastFetchDate: nil
        )
        #expect(parsed.localBranches == ["feature/login", "main", "zeta"])
        #expect(parsed.remoteBranches == ["origin/main", "upstream/develop"])
        #expect(parsed.tags == ["v1.2.0", "v1.1.0"])
        #expect(parsed.totalCount == 7)
        #expect(!parsed.isEmpty)
    }

    @Test func queriesContainingBranchesTagsAndDistinguishesOrphanFromFailure() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let fixHash = try await prepareBaseRepo()

        // Create two more commits and both lightweight + annotated tags + local + remote tracking ref.
        try write("step1.txt", "1\n")
        try await git("add", "step1.txt")
        try await git("commit", "-m", "step 1")
        try await git("tag", "v0.1.0-light")

        try write("step2.txt", "2\n")
        try await git("add", "step2.txt")
        try await git("commit", "-m", "step 2")
        try await git("tag", "-a", "v0.2.0-ann", "-m", "release")
        let tipHash = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)

        try await git("update-ref", "refs/remotes/origin/main", tipHash)
        try await git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main")
        try await git("branch", "release/1.0", tipHash)

        // Containing refs for fixHash include main, release/1.0, origin/main (not origin/HEAD), and both tags.
        let foundResult = await GitService.containingRefs(at: path, commitHash: fixHash, currentBranch: "main")
        guard case .loaded(let found) = foundResult else {
            Issue.record("Expected loaded containing refs for valid commit")
            return
        }
        #expect(found.localBranches == ["main", "release/1.0"])
        #expect(found.remoteBranches == ["origin/main"])
        #expect(Set(found.tags) == ["v0.1.0-light", "v0.2.0-ann"])

        // Detached orphan commit returns .loaded empty (NOT .failed).
        try await git("checkout", "--detach", fixHash)
        try write("orphan.txt", "orphan\n")
        try await git("add", "orphan.txt")
        try await git("commit", "-m", "orphan work")
        let orphanHash = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)

        let orphanResult = await GitService.containingRefs(at: path, commitHash: orphanHash)
        guard case .loaded(let orphanRefs) = orphanResult else {
            Issue.record("Expected loaded empty refs for orphan commit")
            return
        }
        #expect(orphanRefs.isEmpty)

        // Non-existent / invalid hash returns .failed with explicit reason (NOT empty).
        let missingResult = await GitService.containingRefs(
            at: path,
            commitHash: "deadbeefdeadbeefdeadbeefdeadbeefdeadbeef"
        )
        guard case .failed(_, let reason) = missingResult else {
            Issue.record("Expected failure result for non-existent commit")
            return
        }
        #expect(!reason.isEmpty)

        let invalidResult = await GitService.containingRefs(at: path, commitHash: "--bad")
        guard case .failed = invalidResult else {
            Issue.record("Expected failure result for invalid hash")
            return
        }
    }

    // MARK: - P0-A-02 (S03): Detached HEAD Leave Guard

    @Test func evaluatesDetachedHeadLeaveAndSavesBranchSafely() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let baseHash = try await prepareBaseRepo()

        // Attached branch is always safe.
        let attachedEval = await GitService.evaluateDetachedHeadLeave(at: path, targetDescription: "other", targetRevision: "HEAD")
        #expect(attachedEval == .safeToProceed)

        // Detached HEAD at a commit already referenced by main is safe.
        try await git("checkout", "--detach", baseHash)
        let referencedEval = await GitService.evaluateDetachedHeadLeave(at: path, targetDescription: "main", targetRevision: "main")
        #expect(referencedEval == .safeToProceed)

        // Detached HEAD at a commit referenced only by a tag is also safe.
        try write("tagged.txt", "tagged\n")
        try await git("add", "tagged.txt")
        try await git("commit", "-m", "tagged commit")
        let taggedHash = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)
        try await git("tag", "keep-me", taggedHash)
        let tagEval = await GitService.evaluateDetachedHeadLeave(at: path, targetDescription: "main", targetRevision: "main")
        #expect(tagEval == .safeToProceed)

        // New unreferenced commit on detached HEAD triggers warning.
        try write("wip.txt", "important\n")
        try await git("add", "wip.txt")
        try await git("commit", "-m", "important detached commit")
        let orphanHash = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)

        // Checking out the exact same commit does not leave it.
        let sameEval = await GitService.evaluateDetachedHeadLeave(at: path, targetDescription: "same", targetRevision: orphanHash)
        #expect(sameEval == .safeToProceed)

        let orphanEval = await GitService.evaluateDetachedHeadLeave(at: path, targetDescription: "main", targetRevision: "main")
        guard case .orphanedCommit(let prompt) = orphanEval else {
            Issue.record("Expected orphanedCommit warning")
            return
        }
        #expect(prompt.headOID == orphanHash)
        #expect(prompt.shortHash == String(orphanHash.prefix(7)))
        #expect(prompt.subject == "important detached commit")
        #expect(!prompt.isQueryFailure)

        // Reject invalid branch name and stale expectedHeadOID.
        await #expect(throws: Error.self) {
            try await GitService.saveDetachedCommitAsBranch(
                at: path,
                branchName: "bad branch name",
                expectedHeadOID: orphanHash,
                checkout: false
            )
        }
        await #expect(throws: Error.self) {
            try await GitService.saveDetachedCommitAsBranch(
                at: path,
                branchName: "saved/stale",
                expectedHeadOID: baseHash,
                checkout: false
            )
        }

        // Save without checkout preserves detached HEAD and creates branch pointing to orphanHash.
        try await GitService.saveDetachedCommitAsBranch(
            at: path,
            branchName: "saved/orphan-1",
            expectedHeadOID: orphanHash,
            checkout: false
        )
        let savedTip = try await git("rev-parse", "refs/heads/saved/orphan-1").trimmingCharacters(in: .whitespacesAndNewlines)
        #expect(savedTip == orphanHash)

        // Now that saved/orphan-1 contains orphanHash, leaving is safe.
        let afterSaveEval = await GitService.evaluateDetachedHeadLeave(at: path, targetDescription: "main", targetRevision: "main")
        #expect(afterSaveEval == .safeToProceed)
    }

    @Test @MainActor func workspaceCheckoutGuardCancelSaveOnlyAndSaveAndSwitch() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        _ = try await prepareBaseRepo()

        try await git("checkout", "--detach", "HEAD")
        try write("detached.txt", "work\n")
        try await git("add", "detached.txt")
        try await git("commit", "-m", "detached work")
        let orphanHash = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)

        let store = AppStore(persistence: RepoStorePersistence(baseDirectory: root.appendingPathComponent("store")))
        let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
        defer { model.stopWatching() }
        await model.refreshStatusAndChanges()
        await model.loadBranchesAndMeta(force: true)

        // Switching to main intercepts and presents prompt.
        await model.checkoutBranch("main")
        let firstPrompt = try #require(model.pendingDetachedHeadLeave)
        #expect(firstPrompt.prompt.headOID == orphanHash)

        // Cancel leaves HEAD untouched at orphanHash.
        model.pendingDetachedHeadLeave = nil
        let stillHere = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)
        #expect(stillHere == orphanHash)

        // Save and switch creates branch at orphanHash AND switches to main.
        await model.checkoutBranch("main")
        let secondPrompt = try #require(model.pendingDetachedHeadLeave)
        let err = await model.confirmDetachedHeadLeave(secondPrompt, saveBranchName: "keep-detached", continueToTarget: true)
        #expect(err == nil)
        #expect(model.pendingDetachedHeadLeave == nil)
        let keepTip = try await git("rev-parse", "refs/heads/keep-detached").trimmingCharacters(in: .whitespacesAndNewlines)
        let currentBranch = try await git("rev-parse", "--abbrev-ref", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)
        #expect(keepTip == orphanHash)
        #expect(currentBranch == "main")

        // Detached again with another orphan commit: save without switching attaches HEAD to new branch.
        try await git("checkout", "--detach", "main")
        try write("detached2.txt", "work2\n")
        try await git("add", "detached2.txt")
        try await git("commit", "-m", "detached work 2")
        let orphan2Hash = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)

        await model.checkoutBranch("main")
        let thirdPrompt = try #require(model.pendingDetachedHeadLeave)
        let err2 = await model.confirmDetachedHeadLeave(thirdPrompt, saveBranchName: "stay-here", continueToTarget: false)
        #expect(err2 == nil)
        #expect(model.pendingDetachedHeadLeave == nil)
        let stayedBranch = try await git("rev-parse", "--abbrev-ref", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)
        let stayedTip = try await git("rev-parse", "HEAD").trimmingCharacters(in: .whitespacesAndNewlines)
        #expect(stayedBranch == "stay-here")
        #expect(stayedTip == orphan2Hash)
    }

    // MARK: - P1-A-03 (15): Pre-Commit Risk Check

    @Test func analyzesIncompatiblePathsAndCRLFDetection() {
        let risks = PreCommitRiskAnalyzer.checkIncompatiblePaths(
            [
                "normal/含 空格 [1].txt",
                "bad:name?.txt",
                "sub/CON.txt",
                "nul",
                "trail.",
                "space /ok.txt",
                "Foo.txt",
                "src/Bar.swift"
            ],
            existingTrackedPaths: ["foo.txt", "src/bar.swift"]
        )
        let byPath = Dictionary(uniqueKeysWithValues: risks.map { ($0.path, $0.reasons) })
        #expect(byPath["normal/含 空格 [1].txt"] == nil)
        #expect(byPath["bad:name?.txt"]?.contains(where: { if case .invalidCharacter = $0 { return true }; return false }) == true)
        #expect(byPath["sub/CON.txt"]?.contains(.reservedWindowsName("CON.txt")) == true)
        #expect(byPath["nul"]?.contains(.reservedWindowsName("nul")) == true)
        #expect(byPath["trail."]?.contains(.trailingSpaceOrDot) == true)
        #expect(byPath["space /ok.txt"]?.contains(.trailingSpaceOrDot) == true)
        #expect(byPath["Foo.txt"]?.contains(.caseCollision(conflictingPath: "foo.txt")) == true)
        #expect(byPath["src/Bar.swift"]?.contains(.caseCollision(conflictingPath: "src/bar.swift")) == true)

        #expect(PreCommitRiskAnalyzer.containsCRLFText(Data("a\r\nb\r\n".utf8)))
        #expect(!PreCommitRiskAnalyzer.containsCRLFText(Data("a\nb\n".utf8)))
        #expect(!PreCommitRiskAnalyzer.containsCRLFText(Data([0x61, 0x00, 0x0D, 0x0A, 0x62])))
    }

    @Test func inspectsStagingBlobsVsChangelistWorkingTreeRisks() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        _ = try await prepareBaseRepo()

        // Stage a small LF version of tracked.txt, then write a large CRLF version unstaged.
        try write("tracked.txt", "small\n")
        try write("win-crlf.txt", "line1\r\nline2\r\n")
        try writeData("binary.bin", Data([0x89, 0x50, 0x00, 0x0D, 0x0A, 0x1A, 0x0A]))
        try write("CON.txt", "reserved\n")
        try write("-special [1].txt", "ok\n")
        try await git("--literal-pathspecs", "add", "--", "tracked.txt", "win-crlf.txt", "binary.bin", "CON.txt", "-special [1].txt")
        try write("tracked.txt", String(repeating: "x", count: 2048) + "\r\n")

        let status = try await GitService.workingChanges(at: path)
        let stagedFiles = status.changes.filter { $0.isStaged && !$0.isConflicted }

        // Staging mode checks index blobs: tracked.txt is small LF in index!
        let stagingReport = await GitService.inspectPreCommitRisks(
            at: path,
            files: stagedFiles,
            mode: .staging,
            isDetachedHead: false,
            headOID: status.headOID,
            largeFileThresholdBytes: 1024
        )
        #expect(stagingReport.largeFiles.isEmpty)
        #expect(stagingReport.crlfFiles.map(\.path) == ["win-crlf.txt"])
        #expect(stagingReport.incompatiblePaths.map(\.path) == ["CON.txt"])

        // Changelists mode checks working tree: tracked.txt IS large and CRLF on disk!
        try write("untracked-crlf.txt", "u1\r\nu2\r\n")
        let clStatus = try await GitService.workingChanges(at: path)
        let clReport = await GitService.inspectPreCommitRisks(
            at: path,
            files: clStatus.changes,
            mode: .changelists,
            isDetachedHead: true,
            headOID: clStatus.headOID,
            largeFileThresholdBytes: 1024
        )
        #expect(clReport.isDetachedHead)
        #expect(clReport.largeFiles.map(\.path) == ["tracked.txt"])
        #expect(Set(clReport.crlfFiles.map(\.path)) == ["tracked.txt", "win-crlf.txt", "untracked-crlf.txt"])
        #expect(clReport.incompatiblePaths.map(\.path) == ["CON.txt"])
    }

    @Test @MainActor func submitCommitCombinesHiddenAndRisksAndHonorsSetting() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        _ = try await prepareBaseRepo()

        try await git("checkout", "--detach", "HEAD")
        try write("hidden-crlf.txt", "a\r\nb\r\n")
        try write("visible.txt", "ok\n")
        try await git("add", "hidden-crlf.txt", "visible.txt")

        let legacy = try JSONDecoder().decode(AppSettings.self, from: Data("{}".utf8))
        #expect(legacy.confirmPreCommitRisks)

        let persistence = RepoStorePersistence(baseDirectory: root.appendingPathComponent("store"))
        let store = AppStore(persistence: persistence)
        store.settings.changesViewMode = .staging
        let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
        defer { model.stopWatching() }
        await model.refreshStatusAndChanges()
        model.fileFilterText = "visible"
        model.commitSummary = "keep me"
        model.pushAfterCommit = false

        await model.submitCommit()
        let pending = try #require(model.pendingFilteredCommit)
        #expect(pending.hiddenPaths == ["hidden-crlf.txt"])
        #expect(pending.risks.isDetachedHead)
        #expect(pending.risks.crlfFiles.map(\.path) == ["hidden-crlf.txt"])

        // Create branch before commit preserves drafts and opens CreateBranchSheet.
        model.createBranchBeforeCommit()
        #expect(model.pendingFilteredCommit == nil)
        #expect(model.showCreateBranchSheet)
        #expect(model.commitSummary == "keep me")
        #expect(model.fileFilterText == "visible")

        // Turning off both confirmations commits cleanly and persists across launches.
        store.settings.confirmFilteredCommit = false
        store.settings.confirmPreCommitRisks = false
        store.saveSettings()
        let reloaded = AppStore(persistence: persistence)
        #expect(!reloaded.settings.confirmPreCommitRisks)
        await model.submitCommit()
        #expect(model.pendingFilteredCommit == nil && model.errorMessage == nil)
        #expect(try await git("log", "-1", "--format=%s") == "keep me\n")
    }

    @Test @MainActor func newSheetsRenderAndFitWithinBounds() {
        defer { try? FileManager.default.removeItem(at: root) }
        let store = AppStore(persistence: RepoStorePersistence(baseDirectory: root.appendingPathComponent("store")))
        let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)

        let refReq = CommitContainingRefsRequest(commitHash: "1234567890", shortHash: "1234567", subject: "fix: sample")
        let pendingLeave = PendingDetachedHeadLeave(
            prompt: DetachedHeadLeavePrompt(
                headOID: "1234567890abcdef1234567890abcdef12345678",
                shortHash: "1234567",
                subject: "detached sample",
                targetDescription: "main"
            ),
            proceed: { nil }
        )
        let riskReport = PreCommitRiskReport(
            isDetachedHead: true,
            detachedHeadOID: "1234567890abcdef1234567890abcdef12345678",
            largeFiles: [LargeFileRisk(path: "assets/huge.bin", byteSize: 15 * 1024 * 1024)],
            crlfFiles: [CRLFFileRisk(path: "scripts/run.sh")],
            incompatiblePaths: [IncompatiblePathRisk(path: "CON.txt", reasons: [.reservedWindowsName("CON.txt")])],
            largeFileThresholdBytes: PreCommitRiskReport.defaultLargeFileThresholdBytes
        )
        let combinedReview = FilteredCommitReview(
            files: [],
            hiddenPaths: ["hidden.txt"],
            mode: .staging,
            branch: "HEAD (Detached)",
            head: "1234567890",
            isDetachedHead: true,
            amend: false,
            push: false,
            risks: riskReport
        )

        for language in AppLanguage.allCases {
            for scheme in [ColorScheme.light, .dark] {
                let refSheet = CommitContainingRefsSheet(model: model, request: refReq)
                    .environment(\.appLanguage, language)
                    .environment(\.colorScheme, scheme)
                let refSize = NSHostingView(rootView: refSheet).fittingSize
                #expect(refSize.width == 540 && refSize.height == 500)

                let leaveSheet = DetachedHeadLeaveSheet(model: model, pending: pendingLeave, onDismiss: {})
                    .environment(\.appLanguage, language)
                    .environment(\.colorScheme, scheme)
                let leaveSize = NSHostingView(rootView: leaveSheet).fittingSize
                #expect(leaveSize.width == 510 && leaveSize.height > 200)

                let riskSheet = FilteredCommitSheet(model: model, review: combinedReview)
                    .environment(\.appLanguage, language)
                    .environment(\.colorScheme, scheme)
                let riskSize = NSHostingView(rootView: riskSheet).fittingSize
                #expect(riskSize.width == 480 && riskSize.height <= 450)
            }
        }
    }
}
