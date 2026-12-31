import CoreGraphics
import Foundation

enum WorkspaceToolWindowKind: Equatable, Sendable {
    case compare(CompareRequest)
    case fileInspector(FileInspectorRequest)
    case reflog
    case interactiveRebase(InteractiveRebaseRequest)
}

struct WorkspaceToolWindowSession: Identifiable, Sendable {
    let id: UUID
    let repositoryId: UUID
    let kind: WorkspaceToolWindowKind

    init(id: UUID = UUID(), repositoryId: UUID, kind: WorkspaceToolWindowKind) {
        self.id = id
        self.repositoryId = repositoryId
        self.kind = kind
    }

    func matchesExisting(_ other: WorkspaceToolWindowSession) -> Bool {
        guard repositoryId == other.repositoryId else { return false }
        switch (kind, other.kind) {
        case (.reflog, .reflog):
            return true
        case (.interactiveRebase, .interactiveRebase):
            return true
        case (.compare, .compare):
            // Allow multiple Compare Revisions windows side by side for the same repository.
            return false
        case let (.fileInspector(lhs), .fileInspector(rhs)):
            return lhs.filePath == rhs.filePath
                && lhs.mode == rhs.mode
                && lhs.initialRevision == rhs.initialRevision
        default:
            return false
        }
    }

    var minSize: CGSize {
        switch kind {
        case .compare:
            return CGSize(width: 920, height: 580)
        case .fileInspector:
            return CGSize(width: 880, height: 560)
        case .reflog:
            return CGSize(width: 860, height: 540)
        case .interactiveRebase:
            return CGSize(width: 740, height: 520)
        }
    }

    var defaultSize: CGSize {
        switch kind {
        case .compare:
            return CGSize(width: 1180, height: 740)
        case .fileInspector:
            return CGSize(width: 1120, height: 700)
        case .reflog:
            return CGSize(width: 1140, height: 720)
        case .interactiveRebase:
            return CGSize(width: 920, height: 660)
        }
    }

    func windowTitle(repositoryName: String, language: AppLanguage) -> String {
        switch kind {
        case .compare:
            return "\(language.t("版本对比", "Compare Revisions")) — \(repositoryName)"
        case let .fileInspector(request):
            let fileName = (request.filePath as NSString).lastPathComponent
            return "\(fileName) — \(repositoryName)"
        case .reflog:
            return "\(language.t("操作历史与恢复", "Reflog")) — \(repositoryName)"
        case .interactiveRebase:
            return "\(language.t("交互式变基", "Interactive Rebase")) — \(repositoryName)"
        }
    }
}
