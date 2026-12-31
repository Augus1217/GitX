import SwiftUI

struct AISendReviewSheet: View {
    @Bindable var model: RepositoryWorkspaceModel
    let review: PendingAISendReview

    @Environment(AppStore.self) private var store
    @Environment(\.colorScheme) private var scheme
    @Environment(\.appLanguage) private var lang

    private enum ReviewTab: String, CaseIterable, Identifiable {
        case files
        case payload

        var id: String { rawValue }

        var icon: String {
            switch self {
            case .files: return "doc.on.doc"
            case .payload: return "text.alignleft"
            }
        }

        func title(in lang: AppLanguage) -> String {
            switch self {
            case .files: return lang.t("文件范围", "File Scope")
            case .payload: return lang.t("实际发送内容", "Payload Preview")
            }
        }
    }

    @State private var selectedTab: ReviewTab = .files
    @State private var tempExcludedPaths: Set<String> = []
    @State private var currentPayload: AIDiffPayload
    @State private var isRefreshingPayload = false
    @State private var payloadRefreshError: String? = nil
    @State private var refreshTask: Task<Void, Never>? = nil

    private let aiAccent = GitXTheme.accentColor(for: 5)

    init(model: RepositoryWorkspaceModel, review: PendingAISendReview) {
        self.model = model
        self.review = review
        _currentPayload = State(initialValue: review.payload)
    }

    private var liveRepo: SavedRepository {
        store.repository(withId: model.repository.id) ?? model.repository
    }

    private var resolvedService: ResolvedAIService {
        store.settings.resolvedAIService(for: liveRepo)
    }

    private var activeIncludedFiles: [GitFileChange] {
        review.includedCandidates.filter { !tempExcludedPaths.contains($0.path) }
    }

    private var totalExcludedCount: Int {
        review.excludedFiles.count + tempExcludedPaths.count
    }

    private var canSend: Bool {
        resolvedService.effectiveConfig != nil
            && !activeIncludedFiles.isEmpty
            && !currentPayload.diff.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            && !isRefreshingPayload
            && payloadRefreshError == nil
    }

    private var userPromptPreview: String {
        let trimmed = currentPayload.diff.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return "" }
        return AICommitService.commitUserPrompt(
            for: trimmed,
            language: review.language,
            explicitLanguage: review.explicitLanguage
        )
    }

    private var systemPromptPreview: String {
        resolvedService.effectiveConfig?.systemPrompt ?? store.settings.aiConfig.systemPrompt
    }

    var body: some View {
        GlassSheetContainer(accentIndex: 5) {
            HStack(spacing: 12) {
                GlassSheetBadgeIcon(symbol: "shield.lefthalf.filled", accentIndex: 5)
                VStack(alignment: .leading, spacing: 3) {
                    Text(lang.t("确认 AI 发送范围与内容", "Review AI Send Scope & Content"))
                        .font(.system(size: 16.5, weight: .bold, design: .rounded))
                    Text(lang.t(
                        "范围：\(review.scopeLabel) · 共 \(review.allCandidates.count) 个候选文件 · 将发送 \(activeIncludedFiles.count) 个 · 已排除 \(totalExcludedCount) 个",
                        "Scope: \(review.scopeLabel) · \(review.allCandidates.count) candidates · \(activeIncludedFiles.count) to send · \(totalExcludedCount) excluded"
                    ))
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                }
                Spacer()
            }
        } content: {
            VStack(alignment: .leading, spacing: 11) {
                targetServiceCard

                if let warningText = combinedWarningText {
                    warningBanner(warningText, isError: resolvedService.isMissingProfile)
                }

                GlassPillSegmentedControl(
                    options: ReviewTab.allCases,
                    selection: $selectedTab,
                    label: { $0.title(in: lang) },
                    icon: { $0.icon },
                    fullWidth: true
                )

                if selectedTab == .files {
                    filesScopeView
                } else {
                    payloadPreviewView
                }

                privacyBoundaryNotice
            }
        } footer: {
            HStack(spacing: 10) {
                Button(lang.t("取消", "Cancel")) {
                    refreshTask?.cancel()
                    model.cancelAISendReview()
                }
                .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                .keyboardShortcut(.cancelAction)

                Button {
                    refreshTask?.cancel()
                    model.cancelAISendReview()
                    model.openRepoSettings(section: .aiPrivacy)
                } label: {
                    Label(lang.t("仓库 AI 与隐私设置…", "Repo AI & Privacy…"), systemImage: "slider.horizontal.3")
                }
                .buttonStyle(GlassSecondaryButtonStyle(size: .regular))

                Spacer()

                Button {
                    let service = resolvedService
                    let payload = currentPayload
                    let excludedCount = totalExcludedCount
                    refreshTask?.cancel()
                    Task {
                        await model.confirmAISendReview(
                            service: service,
                            payload: payload,
                            excludedCount: excludedCount,
                            language: review.language,
                            explicitLanguage: review.explicitLanguage
                        )
                    }
                } label: {
                    HStack(spacing: 6) {
                        if isRefreshingPayload {
                            ProgressView().controlSize(.mini)
                        } else {
                            Image(systemName: "paperplane.fill")
                                .font(.system(size: 10.5, weight: .semibold))
                        }
                        Text(lang.t("确认并发送", "Confirm & Send"))
                    }
                }
                .buttonStyle(GlassPrimaryButtonStyle(accentIndex: 5, size: .regular))
                .disabled(!canSend)
                .keyboardShortcut(.defaultAction)
            }
        }
        .frame(minWidth: 540, idealWidth: 660, maxWidth: .infinity, minHeight: 460, idealHeight: 640, maxHeight: .infinity)
        .onDisappear {
            refreshTask?.cancel()
        }
    }

    // MARK: - Target AI Service Bar (P2-A-03)

    private var targetServiceCard: some View {
        let isMissing = resolvedService.isMissingProfile
        let isRepoScoped: Bool = {
            if case .repositoryProfile = resolvedService { return true }
            return false
        }()
        let badgeTint: Color = isMissing ? Color(hex: 0xEF4444) : (isRepoScoped ? aiAccent : .secondary)

        return VStack(alignment: .leading, spacing: 7) {
            HStack(spacing: 8) {
                StatusBadgePill(
                    text: resolvedService.sourceBadgeTitle(in: lang),
                    icon: isMissing ? "exclamationmark.triangle.fill" : (isRepoScoped ? "bookmark.fill" : "globe"),
                    tint: badgeTint
                )

                Text(verbatim: resolvedService.displayTitle(in: lang))
                    .font(.system(size: 12, weight: .semibold))
                    .lineLimit(1)
                    .truncationMode(.middle)

                Spacer(minLength: 6)

                Menu {
                    Button {
                        store.setRepositoryAIProfile(for: liveRepo.id, profileName: nil)
                    } label: {
                        HStack {
                            Text(lang.t("跟随全局配置", "Follow Global Config"))
                            if !isRepoScoped && !isMissing {
                                Image(systemName: "checkmark")
                            }
                        }
                    }

                    if !store.settings.aiProfiles.isEmpty {
                        Divider()
                        ForEach(store.settings.aiProfiles) { profile in
                            Button {
                                store.setRepositoryAIProfile(for: liveRepo.id, profileName: profile.name)
                            } label: {
                                HStack {
                                    Text(verbatim: "\(profile.name) (\(profile.model))")
                                    if resolvedService.selectedProfileName == profile.name && !isMissing {
                                        Image(systemName: "checkmark")
                                    }
                                }
                            }
                        }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Text(lang.t("切换服务", "Switch"))
                            .font(.system(size: 11, weight: .semibold))
                        Image(systemName: "chevron.down")
                            .font(.system(size: 9, weight: .bold))
                    }
                    .foregroundStyle(aiAccent)
                    .padding(.horizontal, 9)
                    .padding(.vertical, 4)
                    .background(aiAccent.opacity(scheme == .dark ? 0.2 : 0.11), in: Capsule())
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
            }

            if let config = resolvedService.effectiveConfig {
                HStack(spacing: 12) {
                    Label {
                        Text(verbatim: config.baseURL)
                            .font(.system(size: 10.5, design: .monospaced))
                            .lineLimit(1)
                            .truncationMode(.middle)
                    } icon: {
                        Image(systemName: "link")
                            .font(.system(size: 9.5))
                    }
                    .foregroundStyle(.secondary)

                    Label {
                        Text(verbatim: config.model.isEmpty ? lang.t("未选择模型", "No model") : config.model)
                            .font(.system(size: 10.5, design: .monospaced))
                            .lineLimit(1)
                    } icon: {
                        Image(systemName: "cpu")
                            .font(.system(size: 9.5))
                    }
                    .foregroundStyle(.secondary)

                    Spacer(minLength: 4)

                    Text(review.language == .zhHans ? lang.t("中文提交", "Chinese") : lang.t("英文提交", "English"))
                        .font(.system(size: 10.5))
                        .foregroundStyle(.tertiary)
                }
            } else if case let .missingRepositoryProfile(name) = resolvedService {
                HStack(spacing: 8) {
                    Text(lang.t(
                        "仓库绑定的配置「\(name)」已被删除，已阻止回退至全局服务。",
                        "Bound profile \"\(name)\" was deleted. Fallback to global service is blocked."
                    ))
                    .font(.system(size: 11, weight: .medium))
                    .foregroundStyle(Color(hex: 0xEF4444))
                    .fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 4)
                    Button(lang.t("恢复跟随全局", "Use Global")) {
                        store.setRepositoryAIProfile(for: liveRepo.id, profileName: nil)
                    }
                    .buttonStyle(GlassSecondaryButtonStyle(size: .compact))
                }
            }
        }
        .glassCard(cornerRadius: 12, padding: 11)
    }

    private var combinedWarningText: String? {
        var lines: [String] = []
        lines.append(contentsOf: review.warnings)
        if let payloadRefreshError {
            lines.append(payloadRefreshError)
        }
        if activeIncludedFiles.isEmpty {
            lines.append(lang.t(
                "当前没有可发送的文件改动（所有候选文件均已被排除或取消勾选）。",
                "No eligible file changes remain to send (all candidates are excluded or unchecked)."
            ))
        } else if !isRefreshingPayload && currentPayload.diff.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            lines.append(lang.t(
                "保留的文件没有可发送的文本差异（可能为纯二进制或空文件）。",
                "Included files contain no sendable text diff (binary or empty files)."
            ))
        }
        return lines.isEmpty ? nil : lines.joined(separator: "\n")
    }

    private func warningBanner(_ text: String, isError: Bool) -> some View {
        let tint: Color = isError ? Color(hex: 0xEF4444) : .orange
        return HStack(alignment: .firstTextBaseline, spacing: 7) {
            Image(systemName: "exclamationmark.triangle.fill")
                .foregroundStyle(tint)
            Text(verbatim: text)
                .font(.system(size: 11, weight: .medium))
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 7)
        .background(tint.opacity(0.12), in: RoundedRectangle(cornerRadius: 9, style: .continuous))
    }

    // MARK: - Files Scope Tab

    private var filesScopeView: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 12) {
                // Included files
                VStack(alignment: .leading, spacing: 6) {
                    sectionHeader(
                        title: lang.t("将发送的文件", "Files to Send"),
                        count: activeIncludedFiles.count,
                        tint: Color(hex: 0x10B981)
                    )
                    if review.includedCandidates.isEmpty {
                        Text(lang.t("没有通过隐私规则的文件。", "No files passed the privacy rules."))
                            .font(.system(size: 11.5))
                            .foregroundStyle(.secondary)
                            .padding(.vertical, 4)
                    } else {
                        ForEach(review.includedCandidates) { file in
                            let isTempExcluded = tempExcludedPaths.contains(file.path)
                            Button {
                                toggleTempExclude(file.path)
                            } label: {
                                HStack(spacing: 8) {
                                    Image(systemName: isTempExcluded ? "square" : "checkmark.square.fill")
                                        .font(.system(size: 13))
                                        .foregroundStyle(isTempExcluded ? Color.secondary : Color(hex: 0x10B981))
                                    Text(file.displayKind(forStaged: review.mode == .staging).label)
                                        .font(.system(size: 9.5, weight: .bold, design: .monospaced))
                                        .foregroundStyle(kindColor(file.displayKind(forStaged: review.mode == .staging)))
                                        .frame(width: 16, height: 16)
                                        .background(kindColor(file.displayKind(forStaged: review.mode == .staging)).opacity(0.14), in: RoundedRectangle(cornerRadius: 4, style: .continuous))
                                    Text(verbatim: file.path)
                                        .font(.system(size: 11.5, design: .monospaced))
                                        .foregroundStyle(isTempExcluded ? .secondary : .primary)
                                        .strikethrough(isTempExcluded)
                                        .lineLimit(1)
                                        .truncationMode(.middle)
                                    Spacer(minLength: 4)
                                    if isTempExcluded {
                                        Text(lang.t("本次已跳过", "Skipped"))
                                            .font(.system(size: 10, weight: .medium))
                                            .foregroundStyle(.secondary)
                                            .padding(.horizontal, 6)
                                            .padding(.vertical, 1.5)
                                            .background(Color.secondary.opacity(0.12), in: Capsule())
                                    }
                                }
                                .padding(.vertical, 2.5)
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }

                GlassHairlineDivider()

                // Excluded files
                VStack(alignment: .leading, spacing: 6) {
                    sectionHeader(
                        title: lang.t("已被规则排除的文件", "Excluded by Privacy Rules"),
                        count: review.excludedFiles.count,
                        tint: Color(hex: 0xEF4444)
                    )
                    if review.excludedFiles.isEmpty {
                        Text(lang.t(
                            "未命中排除规则（已自动检查 .aiignore、.cursorignore 与 .aiexclude）。",
                            "No files matched exclusion rules (.aiignore, .cursorignore, and .aiexclude are checked automatically)."
                        ))
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .padding(.vertical, 2)
                    } else {
                        ForEach(review.excludedFiles) { item in
                            HStack(alignment: .firstTextBaseline, spacing: 8) {
                                Image(systemName: "nosign")
                                    .font(.system(size: 10.5, weight: .semibold))
                                    .foregroundStyle(Color(hex: 0xEF4444))
                                VStack(alignment: .leading, spacing: 1) {
                                    Text(verbatim: item.path)
                                        .font(.system(size: 11.5, design: .monospaced))
                                        .foregroundStyle(.secondary)
                                        .lineLimit(1)
                                        .truncationMode(.middle)
                                    if item.matchedOldPath, let oldPath = item.oldPath {
                                        Text(lang.t("命中重命名原路径：\(oldPath)", "Matched old path: \(oldPath)"))
                                            .font(.system(size: 10))
                                            .foregroundStyle(.tertiary)
                                    }
                                }
                                Spacer(minLength: 6)
                                Text(verbatim: item.match.badgeText(in: lang))
                                    .font(.system(size: 10, weight: .medium, design: .monospaced))
                                    .foregroundStyle(Color(hex: 0xEF4444))
                                    .padding(.horizontal, 6)
                                    .padding(.vertical, 2)
                                    .background(Color(hex: 0xEF4444).opacity(0.11), in: RoundedRectangle(cornerRadius: 5, style: .continuous))
                                    .lineLimit(1)
                            }
                            .padding(.vertical, 2)
                        }
                    }
                }

                if !review.loadedSources.isEmpty {
                    GlassHairlineDivider()
                    VStack(alignment: .leading, spacing: 5) {
                        Text(lang.t("已加载规则来源", "Loaded Rule Sources"))
                            .font(.system(size: 10.5, weight: .semibold))
                            .foregroundStyle(.secondary)
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 6) {
                                ForEach(review.loadedSources) { src in
                                    Text(verbatim: "\(src.source.displayLabel(in: lang)) (\(src.ruleCount))")
                                        .font(.system(size: 10, design: .monospaced))
                                        .foregroundStyle(.secondary)
                                        .padding(.horizontal, 6)
                                        .padding(.vertical, 2)
                                        .background(GitXTheme.subtleFill(scheme: scheme), in: Capsule())
                                }
                            }
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .glassCard(cornerRadius: 12, padding: 12)
        .frame(maxHeight: .infinity)
    }

    // MARK: - Payload Preview Tab

    private var payloadPreviewView: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(lang.t("将实际发送给模型的完整内容", "Exact Content Sent to Model"))
                    .font(.system(size: 11.5, weight: .semibold))
                Spacer()
                if isRefreshingPayload {
                    ProgressView().controlSize(.mini)
                }
                Text(verbatim: "\(currentPayload.diff.count) / \(currentPayload.maxChars) " + lang.t("字符", "chars"))
                    .font(.system(size: 10.5, design: .monospaced))
                    .foregroundStyle(currentPayload.isTruncated ? Color.orange : Color.secondary)
                if currentPayload.isTruncated {
                    StatusBadgePill(
                        text: lang.t("已截断（原 \(currentPayload.originalCharCount)）", "Truncated (from \(currentPayload.originalCharCount))"),
                        tint: .orange
                    )
                }
            }

            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    payloadBlock(title: "System Prompt", content: systemPromptPreview)
                    payloadBlock(
                        title: "User Prompt (Diff)",
                        content: userPromptPreview.isEmpty
                            ? lang.t("（当前没有可发送的差异内容）", "(No sendable diff content)")
                            : userPromptPreview
                    )
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .glassCard(cornerRadius: 12, padding: 12)
        .frame(maxHeight: .infinity)
    }

    private func payloadBlock(title: String, content: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title)
                .font(.system(size: 10, weight: .bold, design: .monospaced))
                .foregroundStyle(.secondary)
            Text(verbatim: content)
                .font(.system(size: 11, design: .monospaced))
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(8)
                .glassFieldSurface()
        }
    }

    private var privacyBoundaryNotice: some View {
        HStack(spacing: 6) {
            Image(systemName: "info.circle")
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
            Text(lang.t(
                "路径过滤仅按文件名/路径排除，无法自动识别普通源码中的密钥或敏感内容，发送前请核对实际内容。",
                "Path filtering only excludes matching paths and cannot detect secrets inside regular source code. Review the payload before sending."
            ))
            .font(.system(size: 10.5))
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func sectionHeader(title: String, count: Int, tint: Color) -> some View {
        HStack(spacing: 6) {
            Circle().fill(tint).frame(width: 6, height: 6)
            Text(title)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(tint)
            Text("\(count)")
                .font(.system(size: 10, weight: .bold, design: .rounded))
                .foregroundStyle(tint)
                .padding(.horizontal, 5)
                .padding(.vertical, 1)
                .background(tint.opacity(0.14), in: Capsule())
        }
    }

    private func kindColor(_ kind: GitChangeKind) -> Color {
        switch kind {
        case .added, .untracked: return Color(hex: 0x10B981)
        case .deleted: return Color(hex: 0xEF4444)
        case .renamed, .copied: return Color(hex: 0x8B5CF6)
        case .unmerged: return .orange
        case .modified: return Color(hex: 0x3B82F6)
        }
    }

    private func toggleTempExclude(_ path: String) {
        if tempExcludedPaths.contains(path) {
            tempExcludedPaths.remove(path)
        } else {
            tempExcludedPaths.insert(path)
        }
        refreshPayload()
    }

    private func refreshPayload() {
        refreshTask?.cancel()
        let included = activeIncludedFiles
        isRefreshingPayload = true
        payloadRefreshError = nil
        refreshTask = Task {
            do {
                let updated = try await model.rebuildAIDiffPayload(for: included, mode: review.mode)
                guard !Task.isCancelled else { return }
                currentPayload = updated
            } catch {
                guard !Task.isCancelled else { return }
                payloadRefreshError = error.localizedDescription
            }
            isRefreshingPayload = false
        }
    }
}
