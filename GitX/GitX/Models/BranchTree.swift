import Foundation

struct BranchTreeRow: Identifiable {
    struct Folder {
        let path: String
        let count: Int
        let expanded: Bool
        let containsCurrent: Bool
    }

    enum Item {
        case folder(Folder)
        case branch(GitBranch)
    }

    let id: String
    let title: String
    let depth: Int
    let item: Item

    // Flatten only expanded directories so menu navigation follows the visible rows.
    static func rows(_ branches: [GitBranch], expansion: [String: Bool], grouped: Bool) -> [Self] {
        guard grouped else {
            return branches.map { Self(id: $0.id, title: $0.name, depth: 0, item: .branch($0)) }
        }
        var rows: [Self] = []
        func append(_ members: [GitBranch], prefix: String, depth: Int) {
            var folders: [String: [GitBranch]] = [:]
            var order: [String] = []
            for branch in members {
                let rest = branch.fullRef.dropFirst(prefix.count)
                let folder: String?
                if depth == 0, let remote = branch.remoteName, branch.isRemote {
                    // A remote name can itself contain slashes.
                    folder = remote
                } else {
                    folder = rest.firstIndex(of: "/").map { String(rest[..<$0]) }
                }
                if let folder {
                    if folders[folder] == nil { order.append(folder) }
                    folders[folder, default: []].append(branch)
                } else {
                    rows.append(Self(id: branch.id, title: String(rest), depth: depth, item: .branch(branch)))
                }
            }
            for name in order {
                guard let children = folders[name] else { continue }
                let path = prefix + name + "/"
                let current = children.contains(where: \.isCurrent)
                let expanded = expansion[path] ?? current
                let folder = Folder(path: path, count: children.count, expanded: expanded, containsCurrent: current)
                rows.append(Self(id: path, title: name, depth: depth, item: .folder(folder)))
                if expanded { append(children, prefix: path, depth: depth + 1) }
            }
        }
        if let first = branches.first {
            append(branches, prefix: first.isRemote ? "refs/remotes/" : "refs/heads/", depth: 0)
        }
        return rows
    }

    static func submitTarget(in matches: [Self], query: String, highlightedID: String?) -> Self? {
        if let highlightedID, let highlighted = matches.first(where: { $0.id == highlightedID }) {
            return highlighted
        }
        let term = query.trimmingCharacters(in: .whitespacesAndNewlines)
        return term.isEmpty ? nil : matches.first
    }

    static func stepHighlight(in matches: [Self], currentID: String?, delta: Int) -> String? {
        guard !matches.isEmpty, delta != 0 else { return nil }
        guard let currentID, let index = matches.firstIndex(where: { $0.id == currentID }) else {
            return delta > 0 ? matches.first?.id : matches.last?.id
        }
        let next = min(max(index + delta, 0), matches.count - 1)
        return matches[next].id
    }
}
