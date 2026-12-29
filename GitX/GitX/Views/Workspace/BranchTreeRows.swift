import SwiftUI

struct BranchTreeRows<Leaf: View>: View {
    let model: RepositoryWorkspaceModel
    let rows: [BranchTreeRow]
    var highlightedID: String?
    @ViewBuilder let leaf: (GitBranch, String) -> Leaf

    var body: some View {
        ForEach(rows) { row in
            Group {
                switch row.item {
                case .folder(let folder):
                    BranchFolderButton(title: row.title, folder: folder, highlighted: highlightedID == row.id) {
                        model.branchFolderExpansion[folder.path] = !folder.expanded
                    }
                case .branch(let branch):
                    leaf(branch, row.title)
                }
            }
            .padding(.leading, CGFloat(min(row.depth, 6)) * 13)
            .id(row.id)
        }
    }
}

private struct BranchFolderButton: View {
    let title: String
    let folder: BranchTreeRow.Folder
    let highlighted: Bool
    let action: () -> Void
    @Environment(\.interfaceLayout) private var metrics
    @Environment(\.appLanguage) private var lang
    @State private var hovered = false

    private var displayPath: String {
        if folder.path.hasPrefix("refs/heads/") {
            return String(folder.path.dropFirst("refs/heads/".count))
        }
        if folder.path.hasPrefix("refs/remotes/") {
            return String(folder.path.dropFirst("refs/remotes/".count))
        }
        return folder.path
    }

    var body: some View {
        Button(action: action) {
            HStack(spacing: 6) {
                Image(systemName: folder.expanded ? "chevron.down" : "chevron.right")
                    .font(.system(size: 9, weight: .semibold))
                    .foregroundStyle(.secondary)
                    .frame(width: 10)
                Image(systemName: folder.expanded ? "folder.fill" : "folder")
                    .foregroundStyle(folder.containsCurrent ? Color(hex: 0x10B981) : Color.secondary)
                Text(title).fontWeight(.medium).lineLimit(1).truncationMode(.middle)
                Text("\(folder.count)").font(.caption).foregroundStyle(.secondary)
                Spacer(minLength: 0)
            }
            .font(.system(size: metrics.body(12)))
            .padding(.horizontal, 7)
            .padding(.vertical, metrics.row(6))
            .background(GlassMenuHighlight(hovered: hovered || highlighted))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovered = $0 }
        .accessibilityValue(folder.expanded ? lang.t("已展开", "Expanded") : lang.t("已折叠", "Collapsed"))
        .help(displayPath)
    }
}

struct BranchGroupingButton: View {
    let model: RepositoryWorkspaceModel
    @Environment(\.appLanguage) private var lang

    var body: some View {
        let hint = model.groupBranchesByDirectory
            ? lang.t("平铺显示分支", "Show flat branch list")
            : lang.t("按目录分组", "Group branches by directory")
        Button { model.groupBranchesByDirectory.toggle() } label: {
            Image(systemName: model.groupBranchesByDirectory ? "folder.fill" : "list.bullet")
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(.secondary)
                .frame(width: 22, height: 22)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(hint)
        .accessibilityLabel(hint)
    }
}
