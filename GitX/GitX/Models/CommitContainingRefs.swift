import Foundation

struct CommitContainingRefs: Equatable, Sendable {
    let commitHash: String
    let localBranches: [String]
    let remoteBranches: [String]
    let tags: [String]
    let lastFetchDate: Date?

    var totalCount: Int {
        localBranches.count + remoteBranches.count + tags.count
    }

    var isEmpty: Bool {
        totalCount == 0
    }

    static func parse(
        commitHash: String,
        raw: String,
        currentBranch: String? = nil,
        lastFetchDate: Date? = nil
    ) -> CommitContainingRefs {
        var locals: [String] = []
        var remotes: [String] = []
        var tags: [String] = []
        var seenLocals = Set<String>()
        var seenRemotes = Set<String>()
        var seenTags = Set<String>()

        for line in raw.split(separator: "\n", omittingEmptySubsequences: true) {
            let trimmed = line.hasSuffix("\r") ? line.dropLast() : line[...]
            if trimmed.isEmpty { continue }
            let fields = trimmed.split(separator: "\0", maxSplits: 1, omittingEmptySubsequences: false)
            guard let refField = fields.first else { continue }
            // Skip symbolic refs such as refs/remotes/origin/HEAD.
            if fields.count > 1 && !fields[1].isEmpty { continue }

            let ref = String(refField)
            if ref.hasPrefix("refs/heads/") {
                let name = String(ref.dropFirst("refs/heads/".count))
                if !name.isEmpty && seenLocals.insert(name).inserted {
                    locals.append(name)
                }
            } else if ref.hasPrefix("refs/remotes/") {
                let name = String(ref.dropFirst("refs/remotes/".count))
                if !name.isEmpty && seenRemotes.insert(name).inserted {
                    remotes.append(name)
                }
            } else if ref.hasPrefix("refs/tags/") {
                let name = String(ref.dropFirst("refs/tags/".count))
                if !name.isEmpty && seenTags.insert(name).inserted {
                    tags.append(name)
                }
            }
        }

        locals.sort { lhs, rhs in
            if let currentBranch {
                let lhsCurrent = lhs == currentBranch
                let rhsCurrent = rhs == currentBranch
                if lhsCurrent != rhsCurrent { return lhsCurrent }
            }
            return lhs.localizedStandardCompare(rhs) == .orderedAscending
        }
        remotes.sort { $0.localizedStandardCompare($1) == .orderedAscending }
        // Preserve git for-each-ref --sort=-creatordate order for tags (newest first).

        return CommitContainingRefs(
            commitHash: commitHash,
            localBranches: locals,
            remoteBranches: remotes,
            tags: tags,
            lastFetchDate: lastFetchDate
        )
    }
}

enum CommitContainingRefsResult: Equatable, Sendable {
    case loaded(CommitContainingRefs)
    case failed(commitHash: String, reason: String)
}

struct CommitContainingRefsRequest: Identifiable, Equatable, Sendable {
    let id = UUID()
    let commitHash: String
    let shortHash: String
    let subject: String
}
