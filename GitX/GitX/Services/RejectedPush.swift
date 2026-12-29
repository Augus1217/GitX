import Foundation

struct RejectedPush: LocalizedError, Identifiable, Sendable {
    let id = UUID()
    let source: BranchPush
    let remote: String
    let branch: String
    let setUpstream: Bool
    fileprivate let endpoint: String

    var destination: String { "\(remote)/\(branch)" }
    var errorDescription: String? {
        L10n.t("推送被拒绝，请先同步 \(destination)。", "Push rejected. Update from \(destination) first.")
    }

    // Git push --porcelain emits one tab-separated status line per ref.
    static func rejectedBranch(in output: String, from: String) -> String? {
        let rejected = output.split(separator: "\n").filter { $0.hasPrefix("!\t") }
        guard rejected.count == 1 else { return nil }
        let fields = rejected[0].split(separator: "\t")
        let prefix = from + ":refs/heads/"
        guard fields.count == 3, fields[1].hasPrefix(prefix),
              fields[2] == "[rejected] (fetch first)" || fields[2] == "[rejected] (non-fast-forward)" else { return nil }
        let name = String(fields[1].dropFirst(prefix.count))
        return name.isEmpty ? nil : name
    }
}

extension GitService {
    private static func pushEndpoint(at path: String, remote: String) async throws -> String? {
        guard !remote.isEmpty, remote != "." else { return nil }
        let git = GitRunner.shared
        let push = try await git.run(args: ["remote", "get-url", "--push", "--all", "--", remote], in: path)
        let fetch = try await git.run(args: ["remote", "get-url", "--", remote], in: path)
        let urls = push.stdout.split(separator: "\n")
        guard urls.count == 1, urls[0] == fetch.stdout.trimmingCharacters(in: .newlines) else { return nil }
        return String(urls[0])
    }

    static func pushWithRecovery(at path: String, args: [String], source: BranchPush,
                                 remote: String, from: String, setUpstream: Bool = false) async throws {
        var command = args
        command.insert("--porcelain", at: 1)
        let result = try await GitRunner.shared.run(args: command, in: path, allowFailure: true)
        guard !result.succeeded else { return }
        if !source.forceWithLease,
           let branch = RejectedPush.rejectedBranch(in: result.stdout, from: from),
           let endpoint = try? await pushEndpoint(at: path, remote: remote),
           result.stdout.split(separator: "\n").contains("To " + endpoint) {
            throw RejectedPush(source: source, remote: remote, branch: branch, setUpstream: setUpstream, endpoint: endpoint)
        }
        let errors = result.stdout.split(separator: "\n").filter { $0.hasPrefix("!\t") }
        let detail = (errors.map(String.init) + [result.stderr]).joined(separator: "\n")
        throw GitError.commandFailed(args: args, exitCode: result.exitCode, stderr: detail)
    }

    static func updateRejectedPush(at path: String, rejection: RejectedPush, rebase: Bool, retry: Bool) async throws {
        let source = rejection.source
        let remote = rejection.remote
        let destination = "refs/heads/" + rejection.branch
        let stale = BranchActionError("分支、提交或远程配置已变化，请重新推送。",
                                      "Branch, commit or remote settings changed. Start the push again.")
        guard try await pushSource(at: path, tags: source.tags) == source,
              try await pushEndpoint(at: path, remote: remote) == rejection.endpoint else { throw stale }
        guard operationInProgress(at: path) == nil else {
            throw BranchActionError("请先完成当前 Git 操作。", "Complete the current Git operation first.")
        }
        let git = GitRunner.shared
        let method = rebase ? ["--rebase"] : ["--no-rebase", "--ff", "--no-edit"]
        try await git.run(args: ["pull"] + method + ["--", remote, destination], in: path)
        guard retry else { return }

        // Only retry the rejected branch, never re-run a broad push or a force push.
        let updated = try await pushSource(at: path)
        // An autostash may have conflicted even if pull returned success.
        let status = try await workingChanges(at: path)
        guard !status.changes.contains(where: \.isConflicted) else {
            throw BranchActionError("工作区有冲突，已停止推送。", "Push stopped because the working tree has conflicts.")
        }
        guard status.headOID == updated.tip, status.branch == updated.local,
              updated.local == source.local, updated.upstreamRemote == source.upstreamRemote,
              updated.upstreamBranch == source.upstreamBranch, updated.pushRemote == source.pushRemote,
              try await pushEndpoint(at: path, remote: remote) == rejection.endpoint,
              operationInProgress(at: path) == nil else { throw stale }
        var args = ["push", "--no-follow-tags"]
        if rejection.setUpstream { args.append("--set-upstream") }
        let ref = rejection.setUpstream ? "refs/heads/" + source.local : updated.tip
        args += ["--", remote, "\(ref):\(destination)"]
        do {
            try await git.run(args: args, in: path)
        } catch {
            throw BranchActionError("本地已更新，重新推送失败：\(error.localizedDescription)",
                                    "Updated locally, but the push failed: \(error.localizedDescription)")
        }
    }
}
