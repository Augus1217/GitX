import Foundation

struct BranchPull: Identifiable, Sendable {
    let local: GitBranch
    let rebase: Bool
    let remotes: [GitRemote]
    var id: String { local.fullRef + ":" + local.tipOID }

    enum Action: Sendable {
        case pull(source: GitBranch, rebase: Bool, track: Bool)
        case publish
    }

    func preferredRemote(branches: [GitBranch]) -> String {
        let names = remotes.map(\.name)
        let matches = names.filter { name in
            branches.contains { $0.remoteName == name && $0.remoteBranchName == local.localName }
        }
        let candidates = matches.isEmpty ? names : matches
        return candidates.contains("origin") ? "origin" : candidates.first ?? ""
    }
}

extension GitService {
    static func pullChoice(at path: String, rebase: Bool) async throws -> BranchPull? {
        guard let local = try await branches(at: path, localOnly: true).first(where: \.isCurrent) else {
            throw BranchActionError("请先切换到有提交的本地分支。", "Switch to a local branch with a commit first.")
        }
        guard local.upstreamRef == nil else { return nil }
        let sources = try await remotes(at: path)
        guard !sources.isEmpty else {
            throw BranchActionError("当前仓库没有远程仓库，请先添加远程仓库再拉取。",
                                    "No remote configured. Add a remote before pulling.")
        }
        return BranchPull(local: local, rebase: rebase, remotes: sources)
    }

    static func syncUntrackedBranch(at path: String, choice: BranchPull, remote: String,
                                    action: BranchPull.Action) async throws {
        let git = GitRunner.shared
        guard let current = try await pullChoice(at: path, rebase: choice.rebase),
              current.id == choice.id,
              let destination = choice.remotes.first(where: { $0.name == remote }),
              current.remotes.contains(destination) else {
            throw BranchActionError("分支、提交或远程配置已变化，请重新拉取。",
                                    "Branch, commit or remote settings changed. Start the pull again.")
        }
        let local = choice.local
        switch action {
        case .pull(let source, let rebase, let track):
            guard source.isRemote, source.remoteName == remote, !source.remoteBranchName.isEmpty else {
                throw BranchActionError("请重新选择远程分支。", "Select the remote branch again.")
            }
            try await git.run(args: ["pull", rebase ? "--rebase" : "--no-rebase", "--",
                                     remote, "refs/heads/" + source.remoteBranchName], in: path)
            if track {
                // A failed pull (including conflicts) must not change tracking.
                do {
                    try await setMissingUpstream(at: path, local: local, remote: source)
                } catch {
                    throw BranchActionError("拉取已完成，但设置上游失败：\(error.localizedDescription)",
                                            "Pull completed, but tracking failed: \(error.localizedDescription)")
                }
            }
        case .publish:
            // The empty lease only permits creating a new remote branch.
            let ref = local.fullRef
            try await git.run(args: ["push", "--set-upstream", "--force-with-lease=\(ref):",
                                     "--", remote, "\(ref):\(ref)"], in: path)
        }
    }
}
