import Foundation
import SwiftUI
import Testing
@testable import GitX

struct GitTrackingBranchTests {
    @Test @MainActor func onlyUnmergedBranchesOfferForceDeletion() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let path = root.appendingPathComponent("repo").path
        try FileManager.default.createDirectory(atPath: path, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        for args in [
            ["init", "-b", "main"], ["config", "user.name", "Tester"],
            ["config", "user.email", "tester@example.com"], ["config", "commit.gpgsign", "false"],
            ["commit", "--allow-empty", "-m", "base"], ["branch", "merged"],
            ["checkout", "-b", "feat/demo"], ["commit", "--allow-empty", "-m", "unique"],
            ["checkout", "main"]
        ] {
            _ = try await GitRunner.shared.run(args: args, in: path)
        }
        let store = AppStore(persistence: RepoStorePersistence(baseDirectory: root.appendingPathComponent("store")))
        let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
        defer { model.stopWatching() }

        await model.deleteBranch("merged")
        #expect(model.pendingForceDeleteBranch == nil)
        #expect(model.errorMessage == nil)
        await model.deleteBranch("feat/demo")
        #expect(model.pendingForceDeleteBranch == "feat/demo")
        #expect(model.errorMessage == nil)
        model.pendingForceDeleteBranch = nil
        let remaining = try await GitService.branches(at: path)
        #expect(remaining.contains { $0.name == "feat/demo" })
        #expect(!remaining.contains { $0.name == "merged" })

        await model.deleteBranch("feat/demo", force: true)
        let afterDelete = try await GitService.branches(at: path)
        #expect(!afterDelete.contains { $0.name == "feat/demo" })
        await model.deleteBranch("missing")
        #expect(model.pendingForceDeleteBranch == nil)
        #expect(model.errorMessage != nil)
    }

    @Test(arguments: [true, false])
    func createsBranchWithSelectedUpstream(checkout: Bool) async throws {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("GitXTrackingBranch-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }

        let path = directory.path
        let remoteRef = "refs/remotes/origin/feat/demo"
        _ = try await GitRunner.shared.run(args: ["init", "-b", "main"], in: path)
        _ = try await GitRunner.shared.run(args: ["remote", "add", "origin", "."], in: path)
        _ = try await GitRunner.shared.run(args: ["config", "branch.autoSetupMerge", "false"], in: path)
        try await GitService.writeLocalConfig(at: path, key: "user.name", value: "GitX Tester")
        try await GitService.writeLocalConfig(at: path, key: "user.email", value: "tester@example.com")
        _ = try await GitRunner.shared.run(args: ["commit", "--allow-empty", "-m", "remote tip"], in: path)
        _ = try await GitRunner.shared.run(args: ["update-ref", remoteRef, "HEAD"], in: path)
        _ = try await GitRunner.shared.run(args: ["commit", "--allow-empty", "-m", "local tip"], in: path)

        // A local branch with the same shorthand must not override the selected remote ref.
        _ = try await GitRunner.shared.run(args: ["branch", "origin/feat/demo"], in: path)
        let branches = try await GitService.branches(at: path)
        let remote = try #require(branches.first { $0.isRemote && $0.fullRef == remoteRef })
        let source = BranchCreationSource.remote(remote)
        #expect(source.suggestedName == "feat/demo")

        let name = checkout ? source.suggestedName : "custom/demo"
        try await GitService.createBranch(at: path, name: name, source: source, checkout: checkout)

        let updated = try await GitService.branches(at: path)
        let created = try #require(updated.first { $0.fullRef == "refs/heads/\(name)" })
        let upstream = try await GitRunner.shared.run(
            args: ["for-each-ref", "--format=%(upstream)", created.fullRef], in: path
        )
        #expect(upstream.stdout.trimmingCharacters(in: .whitespacesAndNewlines) == remoteRef)
        #expect(created.lastCommitHash == remote.lastCommitHash)
        #expect(updated.first(where: \.isCurrent)?.name == (checkout ? name : "main"))
    }
}

extension GitTrackingBranchTests {
    private func withRepo(_ test: (String) async throws -> Void) async throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("GitX Branch \(UUID())")
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: url) }
        let path = url.path
        for args in [["init", "-b", "main"], ["config", "user.name", "Tester"],
                     ["config", "user.email", "test@example.invalid"], ["config", "commit.gpgsign", "false"],
                     ["commit", "--allow-empty", "-m", "base"]] {
            try await GitRunner.shared.run(args: args, in: path)
        }
        try await test(path)
    }

    @Test func validatesLiteralNamesAndPrefixCollisions() async throws {
        try await withRepo { path in
            try await GitRunner.shared.run(args: ["branch", "feat/demo"], in: path)
            let branches = try await GitService.branches(at: path)
            for name in ["", "main", "feat", "feat/demo/child", "main/sub", "a..b", "a b", "HEAD", "-x", "@{-1}"] {
                await #expect(throws: BranchActionError.self) {
                    try await GitService.validateBranchName(at: path, name: name, branches: branches)
                }
            }
            try await GitService.validateBranchName(at: path, name: "feat/测试", branches: branches)
        }
    }

    @Test func handlesSlashInRemoteNameAndSkipsSymbolicHead() async throws {
        try await withRepo { path in
            for args in [["remote", "add", "origin", "."], ["remote", "add", "team/fork", "."],
                         ["update-ref", "refs/remotes/team/fork/feat/demo", "HEAD"],
                         ["symbolic-ref", "refs/remotes/team/fork/HEAD", "refs/remotes/team/fork/feat/demo"]] {
                try await GitRunner.shared.run(args: args, in: path)
            }
            let branches = try await GitService.branches(at: path)
            #expect(branches.filter(\.isRemote).count == 1)
            let branch = try #require(branches.first { $0.isRemote })
            #expect(branch.remoteName == "team/fork")
            #expect(BranchCreationSource.remote(branch).suggestedName == "feat/demo")
        }
    }

    @MainActor @Test func failedCreationKeepsSheetOpenAndAllowsRetry() async throws {
        try await withRepo { path in
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path).appendingPathComponent("config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            model.openCreateBranchSheet()
            let error = await model.createBranch(name: "main", source: .current, checkout: true)
            #expect(error != nil)
            #expect(model.showCreateBranchSheet)
            #expect(!model.isBusy)
            let retry = await model.createBranch(name: "retry", source: .current, checkout: false)
            #expect(retry == nil)
            #expect(model.localBranches.contains { $0.localName == "retry" })
        }
    }
}

extension GitTrackingBranchTests {
    @Test func routesTrackingBranchesByFullRefAndNeverReplacesAnUpstream() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            for remote in ["origin", "fork"] {
                try await git.run(args: ["remote", "add", remote, "."], in: path)
                try await git.run(args: ["update-ref", "refs/remotes/\(remote)/feature", "HEAD"], in: path)
            }
            let initial = try await GitService.branches(at: path)
            let origin = try #require(initial.first { $0.remoteName == "origin" })
            let fork = try #require(initial.first { $0.remoteName == "fork" })
            func route(_ branches: [GitBranch], _ trees: [String: GitWorktree] = [:]) -> RemoteBranchRoute {
                RemoteBranchRoute.resolve(origin, locals: branches.filter { !$0.isRemote }, worktrees: trees)
            }
            #expect(route(initial) == .create)
            try await git.run(args: ["branch", "feature"], in: path)
            let existing = try await GitService.branches(at: path)
            let feature = try #require(existing.first { $0.name == "feature" })
            #expect(route(existing) == .choose)
            try await GitService.setMissingUpstream(at: path, local: feature, remote: origin)
            await #expect(throws: BranchActionError.self) {
                try await GitService.setMissingUpstream(at: path, local: feature, remote: fork)
            }
            let tracked = try await GitService.branches(at: path)
            let linked = try #require(tracked.first { $0.name == "feature" })
            #expect(linked.upstreamRef == origin.fullRef)
            #expect(route(tracked) == .switchLocal(linked))
            #expect(RemoteBranchRoute.resolve(fork, locals: [linked], worktrees: [:]) == .choose)
            try await git.run(args: ["worktree", "add", "other", "feature"], in: path)
            let trees = try await GitService.worktrees(at: path)
            let other = try #require(trees.first { $0.branch == "feature" })
            #expect(route(tracked, ["feature": other]) == .openWorktree(other))
            try await git.run(args: ["worktree", "remove", "other"], in: path)
            try await git.run(args: ["switch", "--no-guess", "--", "feature"], in: path)
            let active = try await GitService.branches(at: path)
            #expect(route(active) == .current)
            try await GitService.createBranch(at: path, name: "alias", source: .remote(origin), checkout: false)
            let multiple = try await GitService.branches(at: path)
            #expect(route(multiple) == .choose)
        }
    }
}

extension GitTrackingBranchTests {
    @Test func explicitPushTargetsAreIndependentAndStaleChoicesAreRejected() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            for args in [["init", "--bare", "upstream.git"], ["remote", "add", "team/fork", "upstream.git"],
                         ["push", "-u", "team/fork", "HEAD:refs/heads/feat/demo"],
                         ["commit", "--allow-empty", "-m", "local"]] {
                try await git.run(args: args, in: path)
            }
            let pending = try await GitService.pushChoice(at: path)
            let choice = try #require(pending)
            #expect(choice.upstreamLabel == "team/fork/feat/demo")
            #expect(choice.sameNameLabel == "team/fork/main")
            try await GitService.push(at: path, choice: choice, target: .upstream)
            try await GitService.push(at: path, choice: choice, target: .sameName)
            let refs = try await git.run(args: ["--git-dir=upstream.git", "rev-parse", "refs/heads/main", "refs/heads/feat/demo"], in: path)
            #expect(refs.stdout.split(separator: "\n").map(String.init) == [choice.tip, choice.tip])
            let upstream = try await git.run(args: ["rev-parse", "--symbolic-full-name", "@{u}"], in: path)
            #expect(upstream.stdout.trimmingCharacters(in: .newlines) == "refs/remotes/team/fork/feat/demo")
            try await git.run(args: ["commit", "--allow-empty", "-m", "later"], in: path)
            await #expect(throws: BranchActionError.self) {
                try await GitService.push(at: path, choice: choice, target: .upstream)
            }
            let updated = try await GitService.pushChoice(at: path)
            let next = try #require(updated)
            await #expect(throws: GitError.self) {
                try await GitService.push(at: path, choice: next, target: .sameName)
            }
        }
    }
}

extension GitTrackingBranchTests {
    @Test func sourceSelectionAndTrackingOptOut() async throws {
        try await withRepo { path in
            for args in [["config", "branch.autoSetupMerge", "always"], ["remote", "add", "origin", "."],
                         ["update-ref", "refs/remotes/origin/feat/a", "HEAD"],
                         ["update-ref", "refs/remotes/origin/feat/b", "HEAD"],
                         ["commit", "--allow-empty", "-m", "newer"]] {
                try await GitRunner.shared.run(args: args, in: path)
            }
            let branches = try await GitService.branches(at: path)
            let a = try #require(branches.first { $0.remoteBranchName == "feat/a" })
            let b = try #require(branches.first { $0.remoteBranchName == "feat/b" })
            var draft = BranchDraft(.remote(a))
            #expect(draft.name == "feat/a")
            draft.select(b)
            #expect(draft.name == "feat/b")
            draft.name = "my-work"
            draft.select(a)
            #expect(draft.name == "my-work")
            draft.changeRemote("fork")
            #expect(draft.ref.isEmpty && draft.name == "my-work")
            try await GitService.createBranch(at: path, name: "no-track", source: .remote(a), checkout: false, track: false)
            try await GitService.createBranch(at: path, name: "pinned", source: .commit(a.lastCommitHash), checkout: true)
            let after = try await GitService.branches(at: path)
            let noTrack = try #require(after.first { $0.localName == "no-track" })
            #expect(noTrack.upstreamRef == nil)
            #expect(noTrack.lastCommitHash == a.lastCommitHash)
            #expect(after.first { $0.isCurrent }?.localName == "pinned")
            #expect(after.first { $0.isCurrent }?.lastCommitHash == a.lastCommitHash)
            await #expect(throws: BranchActionError.self) {
                _ = try await GitService.branchStartCommit(at: path, input: "HEAD~1")
            }
        }
    }
}

extension GitTrackingBranchTests {
    @Test func fetchesSelectedTipWithoutPruningAndRejectsDeletedSource() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            #expect(GitService.lastFetchDate(at: path) == nil)
            for args in [["init", "--bare", "server.git"], ["remote", "add", "team/fork", "server.git"],
                         ["push", "server.git", "HEAD:refs/heads/feat/demo"],
                         ["update-ref", "refs/remotes/team/fork/pr/14", "HEAD"]] {
                try await git.run(args: args, in: path)
            }
            try await GitService.fetchBranchSource(at: path, remote: "team/fork")
            #expect(GitService.lastFetchDate(at: path) != nil)
            let initial = try await GitService.branches(at: path)
            let source = try #require(initial.first { $0.remoteBranchName == "feat/demo" })
            #expect(!BranchDraft(.remote(source)).fetchBeforeCreating)
            try await git.run(args: ["commit", "--allow-empty", "-m", "new tip"], in: path)
            try await git.run(args: ["push", "server.git", "HEAD:refs/heads/feat/demo"], in: path)
            try await GitService.fetchBranchSource(at: path, remote: "team/fork", selected: source)
            let updated = try await GitService.branches(at: path)
            let latest = try #require(updated.first { $0.fullRef == source.fullRef })
            #expect(latest.lastCommitSubject == "new tip")
            #expect(latest.lastCommitHash != source.lastCommitHash)
            #expect(updated.contains { $0.remoteBranchName == "pr/14" })
            try await GitService.createBranch(at: path, name: "test", source: .remote(latest), checkout: false)
            let created = try await GitService.branches(at: path)
            #expect(created.first { $0.fullRef == "refs/heads/test" }?.lastCommitHash == latest.lastCommitHash)
            let server = URL(fileURLWithPath: path).appendingPathComponent("server.git").path
            try await git.run(args: ["update-ref", "-d", "refs/heads/feat/demo"], in: server)
            await #expect(throws: GitError.self) {
                try await GitService.fetchBranchSource(at: path, remote: "team/fork", selected: latest)
            }
        }
    }
}

extension GitTrackingBranchTests {
    @MainActor @Test func checkoutConflictPreservesEditsAndAllowsCreationWithoutSwitching() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            let file = URL(fileURLWithPath: path).appendingPathComponent("file.txt")
            try "old".write(to: file, atomically: true, encoding: .utf8)
            for args in [["remote", "add", "origin", "."], ["add", "file.txt"], ["commit", "-m", "old"],
                         ["update-ref", "refs/remotes/origin/feature", "HEAD"]] {
                try await git.run(args: args, in: path)
            }
            try "new".write(to: file, atomically: true, encoding: .utf8)
            try await git.run(args: ["commit", "-am", "new"], in: path)
            try "unsaved".write(to: file, atomically: true, encoding: .utf8)

            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path).appendingPathComponent("config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            let branches = try await GitService.branches(at: path)
            let remote = try #require(branches.first { $0.isRemote })
            model.openCreateBranchSheet(from: .remote(remote))
            let failure = await model.createBranch(name: "feature", source: .remote(remote), checkout: true)
            #expect(failure != nil)
            #expect(model.showCreateBranchSheet)
            let retry = await model.createBranch(name: "feature", source: .remote(remote), checkout: false)
            #expect(retry == nil)
            let after = try await GitService.branches(at: path)
            #expect(after.first { $0.isCurrent }?.localName == "main")
            #expect(after.first { $0.fullRef == "refs/heads/feature" }?.upstreamRef == remote.fullRef)
            #expect(try String(contentsOf: file, encoding: .utf8) == "unsaved")
        }
    }

    @MainActor @Test func cancellingPushLeavesRemoteUnchanged() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            for args in [["init", "--bare", "server.git"], ["remote", "add", "origin", "server.git"],
                         ["push", "-u", "origin", "HEAD:refs/heads/feat/demo"],
                         ["commit", "--allow-empty", "-m", "local"]] {
                try await git.run(args: args, in: path)
            }
            let refs = ["--git-dir=server.git", "for-each-ref", "--format=%(refname) %(objectname)"]
            let before = try await git.run(args: refs, in: path)
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path).appendingPathComponent("config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            await model.push(tags: true, forceWithLease: true)
            guard case .destination(let choice) = model.pushPrompt else { Issue.record("Expected push destination"); return }
            #expect(choice.tags && choice.forceWithLease)
            #expect(!before.stdout.contains(choice.tip))
            model.pushPrompt = nil
            let after = try await git.run(args: refs, in: path)
            #expect(before.stdout == after.stdout)
        }
    }

    @MainActor @Test func branchSheetsFitInBothLanguages() async throws {
        try await withRepo { path in
            for args in [["remote", "add", "origin", "."], ["update-ref", "refs/remotes/origin/feat/demo", "HEAD"],
                         ["branch", "--set-upstream-to=origin/feat/demo", "main"]] {
                try await GitRunner.shared.run(args: args, in: path)
            }
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path).appendingPathComponent("config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            model.branches = try await GitService.branches(at: path)
            model.remotes = try await GitService.remotes(at: path)
            let remote = try #require(model.branches.first { $0.isRemote })
            let pending = try await GitService.pushChoice(at: path)
            let choice = try #require(pending)
            for lang in AppLanguage.allCases {
                let push = NSHostingView(rootView: BranchPushSheet(model: model, choice: choice).environment(\.appLanguage, lang))
                let size = push.fittingSize
                #expect(size.width == 460)
                #expect((180...650).contains(size.height))
                for source in [BranchCreationSource.current, .remote(remote), .commit(choice.tip)] {
                    model.openCreateBranchSheet(from: source)
                    let sheet = NSHostingView(rootView: CreateBranchSheet(model: model).environment(\.appLanguage, lang))
                    let layout = sheet.fittingSize
                    #expect(layout.width == 492)
                    #expect((180...650).contains(layout.height))
                }
            }
        }
    }
}

struct BranchSearchTests {
    @Test func filtersNamesAndPreservesGroupsAndOrder() {
        func branch(_ name: String, remote: Bool = false) -> GitBranch {
            GitBranch(
                name: name, shortName: name, fullRef: (remote ? "refs/remotes/" : "refs/heads/") + name,
                isRemote: remote, isCurrent: name == "main", upstream: nil, upstreamRef: nil, remoteName: remote ? "origin" : nil,
                ahead: 0, behind: 0, lastCommitHash: "", lastCommitSubject: "", lastCommitDate: nil
            )
        }
        let main = branch("main")
        let local = branch("feat/Demo")
        let remote = branch("origin/feat/demo", remote: true)
        let branches = [main, remote, local]
        let result = GitBranch.search(branches, query: "  AT/DEMO ")
        #expect(result.local == [local])
        #expect(result.remote == [remote])
        let qualified = GitBranch.search(branches, query: "origin/")
        #expect(qualified.local.isEmpty)
        #expect(qualified.remote == [remote])
        let empty = GitBranch.search(branches, query: "missing")
        #expect(empty.local.isEmpty && empty.remote.isEmpty)
        let cleared = GitBranch.search(branches, query: "")
        #expect(cleared.local == [main, local])
        #expect(cleared.remote == [remote])
    }

    @Test func keyboardNavigationAndSubmitTarget() {
        func branch(_ name: String, remote: Bool = false) -> GitBranch {
            GitBranch(
                name: name, shortName: name, fullRef: (remote ? "refs/remotes/" : "refs/heads/") + name,
                isRemote: remote, isCurrent: name == "main", upstream: nil, upstreamRef: nil, remoteName: remote ? "origin" : nil,
                ahead: 0, behind: 0, lastCommitHash: "", lastCommitSubject: "", lastCommitDate: nil
            )
        }
        let main = branch("main")
        let feat = branch("feat/demo")
        let remote = branch("origin/feat/demo", remote: true)
        let matches = BranchTreeRow.rows([main, feat, remote], expansion: [:], grouped: false)

        // submitTarget
        #expect(BranchTreeRow.submitTarget(in: matches, query: "", highlightedID: nil) == nil)
        #expect(BranchTreeRow.submitTarget(in: matches, query: "   ", highlightedID: feat.id)?.id == feat.id)
        #expect(BranchTreeRow.submitTarget(in: matches, query: "feat", highlightedID: nil)?.id == main.id)
        #expect(BranchTreeRow.submitTarget(in: matches, query: "feat", highlightedID: remote.id)?.id == remote.id)
        #expect(BranchTreeRow.submitTarget(in: matches, query: "feat", highlightedID: "local:stale")?.id == main.id)
        #expect(BranchTreeRow.submitTarget(in: matches, query: "", highlightedID: "local:stale") == nil)
        #expect(BranchTreeRow.submitTarget(in: [], query: "missing", highlightedID: nil) == nil)

        // stepHighlight
        #expect(BranchTreeRow.stepHighlight(in: [], currentID: nil, delta: 1) == nil)
        #expect(BranchTreeRow.stepHighlight(in: matches, currentID: nil, delta: 1) == main.id)
        #expect(BranchTreeRow.stepHighlight(in: matches, currentID: nil, delta: -1) == remote.id)
        #expect(BranchTreeRow.stepHighlight(in: matches, currentID: main.id, delta: 1) == feat.id)
        #expect(BranchTreeRow.stepHighlight(in: matches, currentID: main.id, delta: -1) == main.id)
        #expect(BranchTreeRow.stepHighlight(in: matches, currentID: remote.id, delta: 1) == remote.id)
        #expect(BranchTreeRow.stepHighlight(in: matches, currentID: remote.id, delta: -1) == feat.id)
    }
}

extension GitTrackingBranchTests {
    @MainActor @Test func directoryRowsPreserveFullRefsAndRevealNewCurrentBranch() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            for args in [["branch", "feature/account/login"], ["branch", "feature/account/logout"],
                         ["branch", "feature/payment/login"], ["remote", "add", "team/fork", "."],
                         ["update-ref", "refs/remotes/team/fork/feature/account/login", "HEAD"]] {
                try await git.run(args: args, in: path)
            }
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path).appendingPathComponent("config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            model.branches = try await GitService.branches(at: path)
            let initial = model.branchRows(model.localBranches)
            #expect(initial.map(\.title) == ["main", "feature"])
            let target = try #require(BranchTreeRow.submitTarget(in: initial, query: "", highlightedID: initial.last?.id))
            guard case let .folder(folder) = target.item else { Issue.record("Expected a directory"); return }
            #expect(folder.count == 3)
            #expect(!folder.expanded)
            model.branchFolderExpansion[folder.path] = true
            let nested = model.branchRows(model.localBranches)
            #expect(nested.map(\.title) == ["main", "feature", "account", "payment"])
            model.branchFolderExpansion[nested[2].id] = true
            model.branchFolderExpansion[nested[3].id] = true
            let expanded = model.branchRows(model.localBranches)
            let logins = expanded.filter { $0.title == "login" }
            #expect(logins.count == 2)
            #expect(Set(logins.map(\.id)).count == 2)
            #expect(logins.allSatisfy { $0.depth == 2 })
            let remotes = model.branchRows(model.remoteBranches)
            #expect(remotes.map(\.title) == ["team/fork"])
            model.branchFolderExpansion[remotes[0].id] = true
            #expect(model.branchRows(model.remoteBranches).map(\.title) == ["team/fork", "feature"])

            model.branchFolderExpansion[folder.path] = false
            let matches = GitBranch.search(model.localBranches, query: "login")
            #expect(model.branchRows(matches.local, searching: true).map(\.title) == ["feature/account/login", "feature/payment/login"])
            #expect(model.branchRows(model.localBranches).count == 2)
            model.groupBranchesByDirectory = false
            #expect(model.branchRows(model.localBranches).map(\.title) == model.localBranches.map(\.name))
            model.groupBranchesByDirectory = true
            try await git.run(args: ["switch", "feature/payment/login"], in: path)
            model.branches = try await GitService.branches(at: path)
            let visible = model.branchRows(model.localBranches)
            #expect(visible.contains { $0.id == "local:feature/payment/login" })
            #expect(model.branchFolderExpansion[remotes[0].id] == true)
        }
    }
}

extension GitTrackingBranchTests {
    @MainActor @Test(arguments: [true, false])
    func pullFromExplicitRemoteOnlyTracksWhenRequested(track: Bool) async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            for args in [["init", "--bare", "source.git"], ["remote", "add", "team/fork", "source.git"],
                         ["switch", "-c", "source"], ["commit", "--allow-empty", "-m", "incoming"],
                         ["push", "team/fork", "HEAD:refs/heads/feature/demo"], ["switch", "main"]] {
                try await git.run(args: args, in: path)
            }
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path).appendingPathComponent("config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            await model.pull(rebase: track)
            let choice = try #require(model.pendingPull)
            let source = try #require(model.remoteBranches.first)
            await model.syncUntrackedBranch(choice: choice, remote: "team/fork",
                action: .pull(source: source, rebase: choice.rebase, track: track))
            #expect(model.pendingPull == nil)
            #expect(model.errorMessage == nil)
            let updated = model.localBranches
            let local = try #require(updated.first { $0.isCurrent })
            #expect(local.tipOID == source.tipOID)
            #expect(local.upstreamRef == (track ? source.fullRef : nil))
            await model.pull()
            #expect(model.errorMessage == nil)
            #expect((model.pendingPull == nil) == track)
        }
    }

    @Test func failedPullAndStaleSelectionDoNotChangeTracking() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            for args in [["remote", "add", "origin", "."], ["update-ref", "refs/remotes/origin/missing", "HEAD"]] {
                try await git.run(args: args, in: path)
            }
            let pending = try await GitService.pullChoice(at: path, rebase: false)
            let choice = try #require(pending)
            let branches = try await GitService.branches(at: path)
            let source = try #require(branches.first { $0.isRemote })
            let action = BranchPull.Action.pull(source: source, rebase: false, track: true)
            await #expect(throws: GitError.self) {
                try await GitService.syncUntrackedBranch(at: path, choice: choice, remote: "origin", action: action)
            }
            let unchanged = try await GitService.pullChoice(at: path, rebase: false)
            #expect(unchanged?.id == choice.id)
            try await git.run(args: ["switch", "-c", "other"], in: path)
            await #expect(throws: BranchActionError.self) {
                try await GitService.syncUntrackedBranch(at: path, choice: choice, remote: "origin", action: action)
            }
        }
    }

    @MainActor @Test func untrackedPullPromptsBeforePublishingAndSupportsCancellation() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            for args in [["init", "--bare", "fork.git"], ["remote", "add", "fork", "fork.git"],
                         ["remote", "add", "origin", "."], ["update-ref", "refs/remotes/fork/main", "HEAD"]] {
                try await git.run(args: args, in: path)
            }
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path).appendingPathComponent("config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            await model.pull(rebase: true)
            let choice = try #require(model.pendingPull)
            #expect(choice.rebase)
            #expect(choice.preferredRemote(branches: model.remoteBranches) == "fork")
            for lang in AppLanguage.allCases {
                let sheet = NSHostingView(rootView: BranchPullSheet(model: model, choice: choice).environment(\.appLanguage, lang))
                #expect(sheet.fittingSize.width == 480)
                #expect((180...600).contains(sheet.fittingSize.height))
            }
            model.pendingPull = nil
            let cancelled = try await GitService.pullChoice(at: path, rebase: false)
            #expect(cancelled?.id == choice.id)
            try await git.run(args: ["update-ref", "-d", "refs/remotes/fork/main"], in: path)
            try await GitService.syncUntrackedBranch(at: path, choice: choice, remote: "fork", action: .publish)
            let refs = try await GitService.branches(at: path)
            #expect(refs.first(where: \.isCurrent)?.upstreamRef == "refs/remotes/fork/main")
            #expect(refs.first { $0.fullRef == "refs/remotes/fork/main" }?.tipOID == choice.local.tipOID)
        }
    }
}

extension GitTrackingBranchTests {
    @Test func publishRejectsChangedRemoteAndDoesNotOverwriteExistingBranch() async throws {
        try await withRepo { path in
            let git = GitRunner.shared
            await #expect(throws: BranchActionError.self) {
                _ = try await GitService.pullChoice(at: path, rebase: false)
            }
            for args in [["init", "--bare", "destination.git"], ["remote", "add", "origin", "destination.git"],
                         ["commit", "--allow-empty", "-m", "second"]] {
                try await git.run(args: args, in: path)
            }
            let pending = try await GitService.pullChoice(at: path, rebase: false)
            let choice = try #require(pending)
            try await git.run(args: ["remote", "set-url", "origin", "."], in: path)
            await #expect(throws: BranchActionError.self) {
                try await GitService.syncUntrackedBranch(at: path, choice: choice, remote: "origin", action: .publish)
            }
            try await git.run(args: ["remote", "set-url", "origin", "destination.git"], in: path)
            try await git.run(args: ["push", "origin", "HEAD~1:refs/heads/main"], in: path)
            await #expect(throws: GitError.self) {
                try await GitService.syncUntrackedBranch(at: path, choice: choice, remote: "origin", action: .publish)
            }
            let remote = try await git.run(args: ["--git-dir=destination.git", "rev-parse", "refs/heads/main"], in: path)
            let before = try await git.run(args: ["rev-parse", "HEAD~1"], in: path)
            #expect(remote.stdout == before.stdout)
        }
    }
}

extension GitTrackingBranchTests {
    @Test func onlyOffersRecoveryForDivergentBranchRefs() {
        let ref = "refs/heads/develop"
        func parse(_ status: String, to: String = "refs/heads/team/dev") -> String? {
            RejectedPush.rejectedBranch(in: "!\t\(ref):\(to)\t\(status)\n", from: ref)
        }
        #expect(parse("[rejected] (fetch first)") == "team/dev")
        #expect(parse("[rejected] (non-fast-forward)") == "team/dev")
        #expect(parse("[rejected] (stale info)") == nil)
        #expect(parse("[remote rejected] (pre-receive hook declined)") == nil)
        #expect(parse("[rejected] (fetch first)", to: "refs/tags/v1") == nil)
        #expect(RejectedPush.rejectedBranch(in: "Authentication failed", from: ref) == nil)
    }

    private func diverge(_ path: String, conflict: Bool = false) async throws {
        let git = GitRunner.shared
        for args in [["init", "--bare", "server.git"], ["remote", "add", "origin", "server.git"],
                     ["push", "-u", "origin", "main"], ["clone", "-b", "main", "server.git", "peer"]] {
            try await git.run(args: args, in: path)
        }
        for side in ["peer", "local"] {
            let directory = side == "peer" ? path + "/peer" : path
            let file = conflict ? "same.txt" : side + ".txt"
            try side.write(toFile: directory + "/" + file, atomically: true, encoding: .utf8)
            try await git.run(args: ["add", file], in: directory)
            try await git.run(args: ["-c", "user.name=Tester", "-c", "user.email=test@example.invalid",
                                     "-c", "commit.gpgsign=false", "commit", "-m", side], in: directory)
        }
        try await git.run(args: ["push", "origin", "main"], in: path + "/peer")
    }

    @MainActor @Test(arguments: [true, false], [true, false])
    func rejectedPushUpdatesAndOptionallyRetries(rebase: Bool, retry: Bool) async throws {
        try await withRepo { path in
            try await diverge(path)
            let git = GitRunner.shared
            if rebase { try await git.run(args: ["fetch", "origin"], in: path) }
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path + "/config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            let before = try await git.run(args: ["--git-dir=server.git", "rev-parse", "main"], in: path)
            await model.push()
            guard case .rejected(let rejection) = model.pushPrompt else {
                Issue.record("Expected rejected push prompt: \(model.errorMessage ?? "")")
                return
            }
            #expect(rejection.destination == "origin/main")
            #expect(model.errorMessage == nil)
            for language in AppLanguage.allCases {
                let sheet = NSHostingView(rootView: RejectedPushSheet(model: model, rejection: rejection).environment(\.appLanguage, language))
                #expect(sheet.fittingSize.width == 480)
                #expect((150...500).contains(sheet.fittingSize.height))
            }
            await model.updateRejectedPush(rejection, rebase: rebase, retry: retry)
            #expect(model.errorMessage == nil)
            #expect(model.pushPrompt == nil)
            let remote = try await git.run(args: ["--git-dir=server.git", "rev-parse", "main"], in: path)
            let local = try await git.run(args: ["rev-parse", "HEAD"], in: path)
            #expect(remote.stdout == (retry ? local.stdout : before.stdout))
            let parents = try await git.run(args: ["log", "-1", "--format=%P"], in: path)
            #expect(parents.stdout.split(separator: " ").count == (rebase ? 1 : 2))
            #expect(FileManager.default.fileExists(atPath: path + "/peer.txt"))
            #expect(FileManager.default.fileExists(atPath: path + "/local.txt"))
        }
    }

    @MainActor @Test func rejectedPushStopsOnConflictAndRejectsStaleChoices() async throws {
        try await withRepo { path in
            try await diverge(path, conflict: true)
            let git = GitRunner.shared
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path + "/config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            let before = try await git.run(args: ["--git-dir=server.git", "rev-parse", "main"], in: path)
            await model.push()
            guard case .rejected(let rejection) = model.pushPrompt else { Issue.record("Expected push rejection"); return }
            model.pushPrompt = nil
            await model.updateRejectedPush(rejection, rebase: false, retry: true)
            #expect(!model.hasConflicts)
            try await git.run(args: ["switch", "-c", "other"], in: path)
            await #expect(throws: BranchActionError.self) {
                try await GitService.updateRejectedPush(at: path, rejection: rejection, rebase: false, retry: true)
            }
            try await git.run(args: ["switch", "main"], in: path)
            await model.push()
            guard case .rejected(let next) = model.pushPrompt else { Issue.record("Expected retry prompt"); return }
            await model.updateRejectedPush(next, rebase: false, retry: true)
            #expect(model.hasConflicts)
            #expect(model.selectedTab == .changes)
            let after = try await git.run(args: ["--git-dir=server.git", "rev-parse", "main"], in: path)
            #expect(before.stdout == after.stdout)
        }
    }
}

extension GitTrackingBranchTests {
    @MainActor @Test func rejectedPushToDifferentlyNamedUpstreamRetainsDestination() async throws {
        try await withRepo { path in
            try await diverge(path)
            let git = GitRunner.shared
            try await git.run(args: ["branch", "-m", "feature/local"], in: path)
            let store = AppStore(persistence: RepoStorePersistence(baseDirectory: URL(fileURLWithPath: path + "/config")))
            let model = RepositoryWorkspaceModel(repository: SavedRepository(name: "Test", path: path), appStore: store)
            await model.push()
            guard case .destination(let choice) = model.pushPrompt else { Issue.record("Expected target choice"); return }
            let failure = await model.push(choice: choice, target: .upstream)
            #expect(failure == nil)
            guard case .rejected(let rejection) = model.pushPrompt else { Issue.record("Expected rejected push"); return }
            #expect(rejection.destination == "origin/main")
            #expect(rejection.source.local == "feature/local")
            try await git.run(args: ["remote", "set-url", "origin", "peer"], in: path)
            await #expect(throws: BranchActionError.self) {
                try await GitService.updateRejectedPush(at: path, rejection: rejection, rebase: false, retry: true)
            }
            try await git.run(args: ["remote", "set-url", "origin", "server.git"], in: path)
            await model.updateRejectedPush(rejection, rebase: false, retry: true)
            #expect(model.errorMessage == nil)
            let remote = try await git.run(args: ["--git-dir=server.git", "for-each-ref", "--format=%(refname) %(objectname)", "refs/heads"], in: path)
            let head = try await git.run(args: ["rev-parse", "HEAD"], in: path)
            #expect(remote.stdout == "refs/heads/main " + head.stdout)
        }
    }
}
