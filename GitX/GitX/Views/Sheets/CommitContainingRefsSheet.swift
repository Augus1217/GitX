import SwiftUI

struct CommitContainingRefsSheet: View {
    @Bindable var model: RepositoryWorkspaceModel
    let request: CommitContainingRefsRequest
    @Environment(\.dismiss) private var dismiss
    @Environment(\.colorScheme) private var scheme
    @Environment(\.appLanguage) private var lang

    @State private var result: CommitContainingRefsResult? = nil
    @State private var isLoading = true
    @State private var isFetching = false
    @State private var filterText = ""

    private var filterQuery: String {
        filterText.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
    }

    var body: some View {
        GlassSheetContainer(accentIndex: model.effectiveAccentIndex) {
            HStack(spacing: 12) {
                GlassSheetBadgeIcon(
                    symbol: "point.3.connected.trianglepath.dotted",
                    accentIndex: model.effectiveAccentIndex
                )
                VStack(alignment: .leading, spacing: 3) {
                    Text(lang.t("包含此提交的分支和标签", "Branches & Tags Containing Commit"))
                        .font(.system(size: 16, weight: .bold, design: .rounded))
                    Text("\(request.shortHash) · \(request.subject)")
                        .font(.system(size: 12, design: .monospaced))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .truncationMode(.tail)
                }
                Spacer()
            }
        } content: {
            VStack(alignment: .leading, spacing: 10) {
                controlsBar
                reachabilityNote
                resultArea
            }
        } footer: {
            HStack(spacing: 10) {
                if case .loaded(let refs) = result {
                    Text(lang.t(
                        "本地 \(refs.localBranches.count) · 远程 \(refs.remoteBranches.count) · 标签 \(refs.tags.count)",
                        "Local \(refs.localBranches.count) · Remote \(refs.remoteBranches.count) · Tags \(refs.tags.count)"
                    ))
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(.secondary)
                }
                Spacer()
                Button(lang.t("关闭", "Close")) {
                    dismiss()
                }
                .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                .keyboardShortcut(.cancelAction)
            }
        }
        .frame(minWidth: 460, idealWidth: 540, maxWidth: .infinity, minHeight: 380, idealHeight: 500, maxHeight: .infinity)
        .task(id: request.commitHash) {
            await reload()
        }
    }

    private var controlsBar: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Image(systemName: "clock")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                Group {
                    if case .loaded(let refs) = result, let date = refs.lastFetchDate {
                        Text(lang.t(
                            "最近抓取：\(DateDisplay.compactDateTimeString(from: date, language: lang))",
                            "Last fetch: \(DateDisplay.compactDateTimeString(from: date, language: lang))"
                        ))
                    } else if let date = GitService.lastFetchDate(at: model.repository.path) {
                        Text(lang.t(
                            "最近抓取：\(DateDisplay.compactDateTimeString(from: date, language: lang))",
                            "Last fetch: \(DateDisplay.compactDateTimeString(from: date, language: lang))"
                        ))
                    } else {
                        Text(lang.t("暂无抓取记录", "No fetch recorded"))
                    }
                }
                .font(.system(size: 11))
                .foregroundStyle(.secondary)

                Spacer()

                Button {
                    Task { await reload() }
                } label: {
                    Label(lang.t("刷新", "Refresh"), systemImage: "arrow.clockwise")
                }
                .buttonStyle(GlassSecondaryButtonStyle(size: .compact))
                .disabled(isLoading || isFetching)

                Button {
                    Task { await fetchAndReload() }
                } label: {
                    HStack(spacing: 4) {
                        if isFetching {
                            ProgressView().controlSize(.mini)
                        } else {
                            Image(systemName: "arrow.down.circle")
                        }
                        Text(lang.t("抓取远端", "Fetch"))
                    }
                }
                .buttonStyle(GlassSecondaryButtonStyle(size: .compact))
                .disabled(isLoading || isFetching || model.isBusy)
            }

            HStack(spacing: 6) {
                Image(systemName: "magnifyingglass")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                TextField(lang.t("筛选分支或标签名称...", "Filter branch or tag names..."), text: $filterText)
                    .textFieldStyle(.plain)
                    .font(.system(size: 12))
                if !filterText.isEmpty {
                    Button {
                        filterText = ""
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                            .font(.system(size: 11))
                            .foregroundStyle(.tertiary)
                    }
                    .buttonStyle(.plain)
                }
            }
            .glassInputField(minHeight: 30)
        }
    }

    private var reachabilityNote: some View {
        HStack(alignment: .top, spacing: 6) {
            Image(systemName: "info.circle")
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                .padding(.top, 1)
            Text(lang.t(
                "基于原提交的 Git 历史可达性查询。通过 Cherry-pick 或 Squash 引入的等价修改不会出现在此列表中，不能据此断定修复缺失。",
                "Based on Git commit reachability. Equivalent changes applied via cherry-pick or squash will not appear here, so absence does not guarantee a fix is missing."
            ))
            .font(.system(size: 11))
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 7)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(GitXTheme.subtleFill(scheme: scheme), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
    }

    @ViewBuilder
    private var resultArea: some View {
        if isLoading && result == nil {
            ProgressView(lang.t("正在查询包含此提交的引用...", "Querying branches and tags..."))
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .glassCard(cornerRadius: 12, padding: 16)
        } else if case .failed(_, let reason) = result {
            VStack(spacing: 10) {
                Image(systemName: "exclamationmark.triangle.fill")
                    .font(.system(size: 26))
                    .foregroundStyle(Color(hex: 0xEF4444))
                Text(lang.t("查询失败", "Query Failed"))
                    .font(.system(size: 13.5, weight: .semibold))
                Text(reason)
                    .font(.system(size: 11.5, design: .monospaced))
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .textSelection(.enabled)
                Button(lang.t("重试", "Retry")) {
                    Task { await reload() }
                }
                .buttonStyle(GlassSecondaryButtonStyle(size: .compact))
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .glassCard(cornerRadius: 12, padding: 16)
        } else if case .loaded(let refs) = result {
            if refs.isEmpty {
                VStack(spacing: 8) {
                    Image(systemName: "questionmark.circle")
                        .font(.system(size: 26))
                        .foregroundStyle(.secondary)
                    Text(lang.t(
                        "当前没有任何本地分支、远程跟踪分支或标签包含此提交。",
                        "No local branch, remote-tracking branch, or tag contains this commit."
                    ))
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .glassCard(cornerRadius: 12, padding: 16)
            } else {
                let query = filterQuery
                let locals = query.isEmpty ? refs.localBranches : refs.localBranches.filter { $0.lowercased().contains(query) }
                let remotes = query.isEmpty ? refs.remoteBranches : refs.remoteBranches.filter { $0.lowercased().contains(query) }
                let tags = query.isEmpty ? refs.tags : refs.tags.filter { $0.lowercased().contains(query) }

                if locals.isEmpty && remotes.isEmpty && tags.isEmpty {
                    Text(lang.t("没有匹配的分支或标签", "No matching branches or tags"))
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                        .glassCard(cornerRadius: 12, padding: 16)
                } else {
                    ScrollView {
                        LazyVStack(alignment: .leading, spacing: 12) {
                            if !locals.isEmpty {
                                refSection(
                                    title: lang.t("本地分支", "Local Branches"),
                                    icon: "arrow.triangle.branch",
                                    tint: Color(hex: 0x10B981),
                                    items: locals
                                )
                            }
                            if !remotes.isEmpty {
                                refSection(
                                    title: lang.t("远程跟踪分支", "Remote Branches"),
                                    icon: "cloud",
                                    tint: Color(hex: 0x8B5CF6),
                                    items: remotes
                                )
                            }
                            if !tags.isEmpty {
                                refSection(
                                    title: lang.t("标签", "Tags"),
                                    icon: "tag.fill",
                                    tint: Color(hex: 0xF59E0B),
                                    items: tags
                                )
                            }
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .glassCard(cornerRadius: 12, padding: 12)
                }
            }
        }
    }

    private func refSection(title: String, icon: String, tint: Color, items: [String]) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Image(systemName: icon)
                    .font(.system(size: 10.5, weight: .semibold))
                    .foregroundStyle(tint)
                Text(title)
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(tint)
                Text("\(items.count)")
                    .font(.system(size: 10, weight: .bold, design: .rounded))
                    .foregroundStyle(tint)
                    .padding(.horizontal, 5)
                    .padding(.vertical, 1)
                    .background(tint.opacity(0.14), in: Capsule())
            }

            ForEach(items, id: \.self) { name in
                HStack(spacing: 8) {
                    Text(verbatim: name)
                        .font(.system(size: 12, design: .monospaced))
                        .textSelection(.enabled)
                        .lineLimit(1)
                        .truncationMode(.middle)
                    Spacer(minLength: 4)
                    Button {
                        model.copyToClipboard(name, label: lang.t("已复制：\(name)", "Copied: \(name)"))
                    } label: {
                        Image(systemName: "doc.on.doc")
                            .font(.system(size: 10.5))
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                    .help(lang.t("复制名称", "Copy name"))
                }
                .padding(.horizontal, 8)
                .padding(.vertical, 4)
                .background(GitXTheme.subtleFill(scheme: scheme).opacity(0.55), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
            }
        }
    }

    private func reload() async {
        isLoading = true
        let currentBranch = model.statusSummary.isDetachedHead ? nil : model.statusSummary.currentBranch
        let fetched = await GitService.containingRefs(
            at: model.repository.path,
            commitHash: request.commitHash,
            currentBranch: currentBranch
        )
        result = fetched
        if model.selectedCommit?.hash == request.commitHash {
            model.selectedCommitContainingRefs = fetched
            model.isLoadingSelectedCommitContainingRefs = false
        }
        isLoading = false
    }

    private func fetchAndReload() async {
        isFetching = true
        await model.fetch(prune: false)
        isFetching = false
        await reload()
    }
}
