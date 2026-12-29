import SwiftUI

struct BranchPullSheet: View {
    let model: RepositoryWorkspaceModel
    let choice: BranchPull
    @Environment(\.appLanguage) private var lang
    @Environment(\.dismiss) private var dismiss
    @State private var remote: String
    @State private var selectedRef: String?
    @State private var rebase: Bool
    @State private var track = false
    @State private var confirmPublish = false
    @State private var refreshing = false
    @State private var failure: String?

    init(model: RepositoryWorkspaceModel, choice: BranchPull) {
        self.model = model
        self.choice = choice
        let name = choice.preferredRemote(branches: model.remoteBranches)
        _remote = State(initialValue: name)
        _rebase = State(initialValue: choice.rebase)
    }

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
                VStack(alignment: .leading, spacing: 4) {
                    Text(lang.t("选择拉取来源", "Choose Pull Source")).font(.headline)
                    Text(choice.local.localName).font(.system(.callout, design: .monospaced))
                        .lineLimit(1).truncationMode(.middle).help(choice.local.localName)
                }
                Spacer()
            }
        } content: {
            VStack(alignment: .leading, spacing: 14) {
                Text(lang.t("当前分支未设置上游。请选择要拉取的远程分支。",
                            "This branch has no upstream. Choose a remote branch to pull from."))
                HStack {
                    Picker(lang.t("远程仓库", "Remote"), selection: $remote) {
                        ForEach(choice.remotes) { Text($0.name).tag($0.name) }
                    }
                    .onChange(of: remote) {
                        selectedRef = nil
                        track = false
                        failure = nil
                    }
                    Button {
                        refreshing = true
                        Task {
                            failure = await model.refreshBranchSource(remote: remote)
                            refreshing = false
                        }
                    } label: {
                        Label(lang.t("刷新分支", "Fetch branches"), systemImage: "arrow.clockwise")
                    }
                    .buttonStyle(.link)
                }
                BranchSearchPicker(
                    title: selection?.remoteBranchName ?? lang.t("搜索远程分支…", "Search remote branches…"),
                    entries: sources,
                    text: { $0.remoteBranchName },
                    detail: { "\($0.lastCommitHash)  \($0.lastCommitSubject)" }
                ) { branch in
                    selectedRef = branch.fullRef
                    track = false
                }
                if sameName == nil {
                    HStack {
                        Text(lang.t("未找到同名远程分支", "No matching remote branch name")).foregroundStyle(.secondary)
                        Spacer()
                        Button(lang.t("发布当前分支…", "Publish current branch…")) { confirmPublish = true }
                            .buttonStyle(.link)
                    }
                }
                Picker(lang.t("拉取方式", "Pull method"), selection: $rebase) {
                    Text(lang.t("合并", "Merge")).tag(false)
                    Text(lang.t("变基", "Rebase")).tag(true)
                }
                .pickerStyle(.segmented)
                Toggle(lang.t("拉取成功后设为上游分支", "Set as upstream after a successful pull"), isOn: $track)
                if let failure { Text(failure).foregroundStyle(.red).lineLimit(3).help(failure) }
            }
            .font(.callout)
            .frame(maxWidth: .infinity, alignment: .leading)
        } footer: {
            HStack {
                if refreshing { ProgressView().controlSize(.small) }
                Spacer()
                Button(lang.t("取消", "Cancel")) { dismiss() }
                    .buttonStyle(GlassSecondaryButtonStyle(size: .regular)).keyboardShortcut(.cancelAction)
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
        .frame(width: 480)
        .alert(lang.t("发布当前分支？", "Publish current branch?"), isPresented: $confirmPublish) {
            Button(lang.t("取消", "Cancel"), role: .cancel) {}
            Button(lang.t("发布并跟踪", "Publish and Track")) { submit(.publish) }
        } message: {
            let target = "\(remote)/\(choice.local.localName)"
            Text(lang.t("将当前提交推送到新分支 \(target)，并设为上游。",
                        "Push the current commit to a new branch \(target) and set it as upstream."))
        }
    }

    private func submit(_ action: BranchPull.Action) {
        let destination = remote
        Task { await model.syncUntrackedBranch(choice: choice, remote: destination, action: action) }
    }
}
