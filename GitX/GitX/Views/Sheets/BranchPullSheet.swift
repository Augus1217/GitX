import SwiftUI

struct BranchPullSheet: View {
    let model: RepositoryWorkspaceModel
    let choice: BranchPull
    @Environment(\.appLanguage) private var lang
    @Environment(\.dismiss) private var dismiss
    @Environment(\.colorScheme) private var scheme
    @State private var remote: String
    @State private var selectedRef: String?
    @State private var rebase: Bool
    @State private var track = false
    @State private var confirmPublishDialog: GlassConfirmDialogData?
    @State private var refreshing = false
    @State private var failure: String?

    private enum PullMethod: Hashable, Identifiable, CaseIterable {
        case merge
        case rebase

        var id: Self { self }
        var isRebase: Bool { self == .rebase }

        var icon: String {
            switch self {
            case .merge: return "arrow.triangle.merge"
            case .rebase: return "arrow.triangle.branch"
            }
        }

        func title(in lang: AppLanguage) -> String {
            switch self {
            case .merge: return lang.t("合并 (Merge)", "Merge")
            case .rebase: return lang.t("变基 (Rebase)", "Rebase")
            }
        }
    }

    init(model: RepositoryWorkspaceModel, choice: BranchPull) {
        self.model = model
        self.choice = choice
        let name = choice.preferredRemote(branches: model.remoteBranches)
        _remote = State(initialValue: name)
        _rebase = State(initialValue: choice.rebase)
    }

    private var accent: Color { GitXTheme.accentColor(for: model.effectiveAccentIndex) }
    private var sources: [GitBranch] { model.remoteBranches.filter { $0.remoteName == remote } }
    private var sameName: GitBranch? { sources.first { $0.remoteBranchName == choice.local.localName } }
    private var selection: GitBranch? {
        guard let selectedRef else { return sameName }
        return sources.first { $0.fullRef == selectedRef }
    }

    var body: some View {
        GlassSheetContainer(accentIndex: model.effectiveAccentIndex) {
            HStack(spacing: 12) {
                GlassSheetBadgeIcon(symbol: "arrow.down.circle", accentIndex: model.effectiveAccentIndex)
                VStack(alignment: .leading, spacing: 3) {
                    Text(lang.t("选择拉取来源", "Choose Pull Source"))
                        .font(.system(size: 16.5, weight: .bold, design: .rounded))
                    HStack(spacing: 5) {
                        Image(systemName: "arrow.triangle.branch")
                            .font(.system(size: 10.5, weight: .semibold))
                            .foregroundStyle(accent)
                        Text(choice.local.localName)
                            .font(.system(size: 12, weight: .medium, design: .monospaced))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                            .help(choice.local.localName)
                    }
                }
                Spacer()
            }
        } content: {
            VStack(alignment: .leading, spacing: 12) {
                Text(lang.t("当前分支未设置上游，请选择要拉取的远程分支。",
                            "This branch has no upstream. Choose a remote branch to pull from."))
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)

                // Source selection card
                VStack(alignment: .leading, spacing: 12) {
                    GlassFieldRow(label: lang.t("远程仓库", "Remote")) {
                        HStack(spacing: 8) {
                            GlassDropdown(width: 240) {
                                ForEach(choice.remotes) { item in
                                    Button {
                                        if remote != item.name {
                                            remote = item.name
                                            selectedRef = nil
                                            track = false
                                            failure = nil
                                        }
                                    } label: {
                                        Label(item.name, systemImage: "network")
                                    }
                                    .glassMenuSelected(item.name == remote)
                                }
                            } label: {
                                HStack(spacing: 8) {
                                    Image(systemName: "network")
                                        .font(.system(size: 12, weight: .medium))
                                        .foregroundStyle(accent)
                                    Text(remote)
                                        .font(.system(size: 12.5, weight: .medium))
                                        .foregroundStyle(.primary)
                                        .lineLimit(1)
                                        .truncationMode(.middle)
                                    Spacer()
                                    Image(systemName: "chevron.up.chevron.down")
                                        .font(.system(size: 10, weight: .semibold))
                                        .foregroundStyle(.secondary)
                                }
                                .glassInputField(minHeight: 34)
                            }
                            .frame(maxWidth: .infinity)

                            Button {
                                refreshing = true
                                Task {
                                    failure = await model.refreshBranchSource(remote: remote)
                                    refreshing = false
                                }
                            } label: {
                                Label(lang.t("刷新分支", "Fetch branches"), systemImage: "arrow.clockwise")
                            }
                            .buttonStyle(GlassSecondaryButtonStyle(tint: accent, size: .medium))
                            .fixedSize()
                        }
                    }

                    GlassFieldRow(label: lang.t("远程分支", "Remote Branch")) {
                        BranchSearchPicker(
                            title: selection?.remoteBranchName ?? lang.t("搜索远程分支…", "Search remote branches…"),
                            entries: sources,
                            text: { $0.remoteBranchName },
                            detail: { "\($0.lastCommitHash)  \($0.lastCommitSubject)" },
                            isPlaceholder: selection == nil,
                            accentIndex: model.effectiveAccentIndex
                        ) { branch in
                            selectedRef = branch.fullRef
                            track = false
                        }
                    }

                    if sameName == nil {
                        HStack(spacing: 8) {
                            Image(systemName: "info.circle")
                                .font(.system(size: 11.5))
                                .foregroundStyle(.secondary)
                            Text(lang.t("未找到同名远程分支", "No matching remote branch name"))
                                .font(.system(size: 11.5))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                            Spacer()
                            Button {
                                let target = "\(remote)/\(choice.local.localName)"
                                confirmPublishDialog = GlassConfirmDialogData(
                                    title: lang.t("发布当前分支？", "Publish current branch?"),
                                    subtitle: target,
                                    message: lang.t("将当前提交推送到新分支 \(target)，并设为上游。",
                                                    "Push the current commit to a new branch \(target) and set it as upstream."),
                                    confirmTitle: lang.t("发布并跟踪", "Publish and Track"),
                                    symbol: "arrow.up.circle.fill",
                                    accentIndex: model.effectiveAccentIndex,
                                    isDestructive: false
                                ) {
                                    submit(.publish)
                                }
                            } label: {
                                HStack(spacing: 4) {
                                    Image(systemName: "arrow.up.circle")
                                        .font(.system(size: 10.5, weight: .semibold))
                                    Text(lang.t("发布当前分支…", "Publish current branch…"))
                                }
                            }
                            .buttonStyle(GlassSecondaryButtonStyle(tint: accent, size: .compact))
                            .fixedSize()
                        }
                        .padding(.horizontal, 10)
                        .padding(.vertical, 8)
                        .background {
                            RoundedRectangle(cornerRadius: 10, style: .continuous)
                                .fill(GitXTheme.subtleFill(scheme: scheme))
                        }
                        .overlay {
                            RoundedRectangle(cornerRadius: 10, style: .continuous)
                                .strokeBorder(GitXTheme.cardBorder(scheme: scheme), lineWidth: 1)
                        }
                    }
                }
                .glassCard(cornerRadius: 16, padding: 14)

                // Pull options card
                VStack(alignment: .leading, spacing: 12) {
                    GlassFieldRow(label: lang.t("拉取方式", "Pull Method")) {
                        GlassPillSegmentedControl(
                            options: PullMethod.allCases,
                            selection: Binding(
                                get: { rebase ? .rebase : .merge },
                                set: { rebase = $0.isRebase }
                            ),
                            label: { $0.title(in: lang) },
                            icon: { $0.icon },
                            fullWidth: true,
                            size: .medium
                        )
                    }

                    GlassHairlineDivider()

                    HStack(spacing: 12) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(lang.t("拉取成功后设为上游分支", "Set as upstream after a successful pull"))
                                .font(.system(size: 12.5, weight: .medium))
                            Text(lang.t("默认仅本次拉取，不改变现有跟踪关系", "Pull once by default without changing tracking"))
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Toggle("", isOn: $track)
                            .labelsHidden()
                            .toggleStyle(.switch)
                            .controlSize(.small)
                            .tint(accent)
                    }
                }
                .glassCard(cornerRadius: 16, padding: 14)

                if let failure {
                    HStack(alignment: .top, spacing: 8) {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .font(.system(size: 12))
                            .foregroundStyle(Color(hex: 0xEF4444))
                            .padding(.top, 1)
                        Text(failure)
                            .font(.system(size: 11.5))
                            .foregroundStyle(Color(hex: 0xEF4444))
                            .lineLimit(3)
                            .help(failure)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 9)
                    .background {
                        RoundedRectangle(cornerRadius: 10, style: .continuous)
                            .fill(Color(hex: 0xEF4444).opacity(scheme == .dark ? 0.16 : 0.08))
                    }
                    .overlay {
                        RoundedRectangle(cornerRadius: 10, style: .continuous)
                            .strokeBorder(Color(hex: 0xEF4444).opacity(0.28), lineWidth: 1)
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        } footer: {
            HStack(spacing: 10) {
                if refreshing { ProgressView().controlSize(.small) }
                Spacer()
                Button(lang.t("取消", "Cancel")) { dismiss() }
                    .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                    .keyboardShortcut(.cancelAction)
                Button(lang.t("拉取", "Pull")) {
                    guard let selection else { return }
                    submit(.pull(source: selection, rebase: rebase, track: track))
                }
                .buttonStyle(GlassPrimaryButtonStyle(accentIndex: model.effectiveAccentIndex, size: .regular))
                .disabled(selection == nil)
            }
        }
        .disabled(refreshing || model.isBusy)
        .interactiveDismissDisabled(refreshing)
        .frame(minWidth: 440, idealWidth: 480, maxWidth: .infinity)
        .sheet(item: $confirmPublishDialog) { data in
            GlassConfirmSheet(data: data)
        }
    }

    private func submit(_ action: BranchPull.Action) {
        let destination = remote
        Task { await model.syncUntrackedBranch(choice: choice, remote: destination, action: action) }
    }
}
