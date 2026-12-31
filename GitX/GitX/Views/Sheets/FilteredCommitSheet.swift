import SwiftUI

struct FileScopeReviewItem: Identifiable {
    let id: String
    let path: String
    var detail: String? = nil
    var badge: String? = nil
    var systemIcon: String? = nil
    var tint: Color = .secondary
}

struct FileScopeReviewSection: Identifiable {
    let id: String
    var title: String? = nil
    var advice: String? = nil
    var tint: Color = .secondary
    let items: [FileScopeReviewItem]
}

/// Shared review dialog shell used by Filtered Commit Review (P0-A-01), Pre-Commit Risks (P1-A-03), and Stage Tracked Only (P0-A-03).
struct FileScopeReviewSheet: View {
    let title: String
    let subtitle: String
    let symbol: String
    let badgeAccentIndex: Int
    let accentIndex: Int
    let sections: [FileScopeReviewSection]
    var warningBanner: String? = nil
    var warningActionTitle: String? = nil
    var onWarningAction: (() -> Void)? = nil
    var emptyMessage: String? = nil
    let cancelTitle: String
    var secondaryTitle: String? = nil
    let primaryTitle: String
    var primaryDisabled: Bool = false
    let onCancel: () -> Void
    var onSecondary: (() -> Void)? = nil
    let onPrimary: () -> Void

    var body: some View {
        GlassSheetContainer(accentIndex: accentIndex) {
            HStack(spacing: 12) {
                GlassSheetBadgeIcon(symbol: symbol, accentIndex: badgeAccentIndex)
                VStack(alignment: .leading, spacing: 4) {
                    Text(title)
                        .font(.system(size: 16, weight: .bold, design: .rounded))
                    Text(subtitle)
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer()
            }
        } content: {
            VStack(alignment: .leading, spacing: 10) {
                if let warningBanner, !warningBanner.isEmpty {
                    HStack(spacing: 6) {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .foregroundStyle(.orange)
                        Text(warningBanner)
                            .fixedSize(horizontal: false, vertical: true)
                        Spacer(minLength: 0)
                        if let warningActionTitle, let onWarningAction {
                            Button(warningActionTitle, action: onWarningAction)
                                .buttonStyle(.link)
                                .fixedSize()
                        }
                    }
                    .font(.system(size: 11.5, weight: .medium))
                    .padding(.horizontal, 10)
                    .padding(.vertical, 7)
                    .background(.orange.opacity(0.12), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
                }

                if sections.isEmpty, let emptyMessage {
                    Text(emptyMessage)
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .center)
                        .glassCard(cornerRadius: 12, padding: 16)
                } else {
                    ScrollView {
                        LazyVStack(alignment: .leading, spacing: 10) {
                            ForEach(sections) { section in
                                VStack(alignment: .leading, spacing: 6) {
                                    if let sectionTitle = section.title {
                                        VStack(alignment: .leading, spacing: 2) {
                                            HStack(spacing: 6) {
                                                Circle()
                                                    .fill(section.tint)
                                                    .frame(width: 6, height: 6)
                                                Text(sectionTitle)
                                                    .font(.system(size: 11, weight: .semibold))
                                                    .foregroundStyle(section.tint)
                                                Text("\(section.items.count)")
                                                    .font(.system(size: 10, weight: .bold, design: .rounded))
                                                    .foregroundStyle(section.tint)
                                                    .padding(.horizontal, 5)
                                                    .padding(.vertical, 1)
                                                    .background(section.tint.opacity(0.14), in: Capsule())
                                            }
                                            if let advice = section.advice, !advice.isEmpty {
                                                Text(advice)
                                                    .font(.system(size: 10.5))
                                                    .foregroundStyle(.secondary)
                                                    .fixedSize(horizontal: false, vertical: true)
                                            }
                                        }
                                    }

                                    ForEach(section.items) { item in
                                        HStack(alignment: .firstTextBaseline, spacing: 8) {
                                            if let systemIcon = item.systemIcon {
                                                Image(systemName: systemIcon)
                                                    .font(.system(size: 10, weight: .semibold))
                                                    .foregroundStyle(item.tint)
                                                    .frame(width: 16, alignment: .center)
                                            } else if let badge = item.badge {
                                                Text(badge)
                                                    .font(.system(size: badge.count > 2 ? 8.5 : 10, weight: .bold, design: .monospaced))
                                                    .foregroundStyle(item.tint)
                                                    .padding(.horizontal, badge.count > 2 ? 4 : 0)
                                                    .frame(minWidth: 16, minHeight: 16)
                                                    .background(item.tint.opacity(0.14), in: RoundedRectangle(cornerRadius: 4, style: .continuous))
                                            }
                                            Text(verbatim: item.path)
                                                .font(.system(size: 12, design: .monospaced))
                                                .textSelection(.enabled)
                                                .fixedSize(horizontal: false, vertical: true)
                                            Spacer(minLength: 4)
                                            if let detail = item.detail, !detail.isEmpty {
                                                Text(verbatim: detail)
                                                    .font(.system(size: 10.5, design: .monospaced))
                                                    .foregroundStyle(.secondary)
                                                    .lineLimit(1)
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .glassCard(cornerRadius: 12, padding: 12)
                }
            }
        } footer: {
            HStack(spacing: 10) {
                Button(cancelTitle, action: onCancel)
                    .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                    .keyboardShortcut(.cancelAction)
                Spacer()
                if let secondaryTitle, let onSecondary {
                    Button(secondaryTitle, action: onSecondary)
                        .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                }
                Button(primaryTitle, action: onPrimary)
                    .buttonStyle(GlassPrimaryButtonStyle(accentIndex: accentIndex, size: .regular))
                    .disabled(primaryDisabled)
            }
        }
    }
}

struct FilteredCommitNotice: View {
    let model: RepositoryWorkspaceModel
    var showFilter = false
    @Environment(\.appLanguage) private var lang

    var body: some View {
        if let review = model.filteredCommitReview {
            let count = review.hiddenPaths.count
            HStack(spacing: 6) {
                Image(systemName: "exclamationmark.triangle.fill")
                    .foregroundStyle(.orange)
                Text(lang.t(
                    "待提交的 \(review.files.count) 个文件中，\(count) 个被筛选隐藏",
                    "Filtered out of view: \(count) of \(review.files.count) to commit"
                ))
                .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                showAll
            }
            .font(.system(size: 11, weight: .medium))
            .padding(.horizontal, 8)
            .padding(.vertical, 6)
            .background(.orange.opacity(0.12), in: RoundedRectangle(cornerRadius: 8))
        } else if showFilter && !model.fileFilterQuery.isEmpty {
            // The quick composer shares the Changes filter but has no search field of its own.
            HStack {
                Label(model.fileFilterText, systemImage: "line.3.horizontal.decrease.circle")
                    .lineLimit(1)
                    .foregroundStyle(.secondary)
                Spacer()
                showAll
            }
            .font(.system(size: 11))
        }
    }

    private var showAll: some View {
        Button(lang.t("查看全部", "Show All")) { model.showAllCommitFiles() }
            .buttonStyle(.link)
            .fixedSize()
    }
}

struct FilteredCommitSheet: View {
    let model: RepositoryWorkspaceModel
    let review: FilteredCommitReview
    @Environment(\.appLanguage) private var lang

    private var actionTitle: String {
        if review.amend {
            return review.push ? lang.t("修补并推送", "Amend & Push") : lang.t("继续修补", "Amend")
        }
        return review.push ? lang.t("提交并推送", "Commit & Push") : lang.t("继续提交", "Commit")
    }

    private var sections: [FileScopeReviewSection] {
        var result: [FileScopeReviewSection] = []
        let hasRisks = review.hasRisks

        if !review.hiddenPaths.isEmpty {
            let tint = Color.orange
            result.append(FileScopeReviewSection(
                id: "hidden",
                title: hasRisks ? lang.t("被筛选隐藏的文件", "Hidden by Filter") : nil,
                tint: tint,
                items: review.hiddenPaths.map { FileScopeReviewItem(id: "h:\($0)", path: $0) }
            ))
        }

        if !review.risks.largeFiles.isEmpty {
            let tint = Color(hex: 0xEF4444)
            result.append(FileScopeReviewSection(
                id: "large",
                title: lang.t("超大文件", "Large Files"),
                advice: lang.t("建议移出仓库、加入 .gitignore 或使用 Git LFS。",
                               "Consider removing from repo, ignoring, or tracking with Git LFS."),
                tint: tint,
                items: review.risks.largeFiles.map {
                    FileScopeReviewItem(
                        id: "l:\($0.path)",
                        path: $0.path,
                        detail: PreCommitRiskAnalyzer.formatByteSize($0.byteSize),
                        systemIcon: "externaldrive.fill.badge.exclamationmark",
                        tint: tint
                    )
                }
            ))
        }

        if !review.risks.crlfFiles.isEmpty {
            let tint = Color(hex: 0xF59E0B)
            result.append(FileScopeReviewSection(
                id: "crlf",
                title: lang.t("CRLF 换行符", "CRLF Line Endings"),
                advice: lang.t("建议统一转换为 LF 或通过 .gitattributes 配置换行规则。",
                               "Consider converting to LF or configuring .gitattributes."),
                tint: tint,
                items: review.risks.crlfFiles.map {
                    FileScopeReviewItem(
                        id: "e:\($0.path)",
                        path: $0.path,
                        badge: "CRLF",
                        tint: tint
                    )
                }
            ))
        }

        if !review.risks.incompatiblePaths.isEmpty {
            let tint = Color(hex: 0xEF4444)
            result.append(FileScopeReviewSection(
                id: "incompatible",
                title: lang.t("跨平台不兼容文件名", "Cross-Platform Incompatible Paths"),
                advice: lang.t("建议重命名，避免在 Windows/macOS 上检出失败或大小写冲突。",
                               "Consider renaming to avoid checkout failures or case collisions across OSes."),
                tint: tint,
                items: review.risks.incompatiblePaths.map { risk in
                    FileScopeReviewItem(
                        id: "i:\(risk.path)",
                        path: risk.path,
                        detail: risk.reasons.map { $0.localizedLabel(in: lang) }.joined(separator: " · "),
                        systemIcon: "exclamationmark.triangle.fill",
                        tint: tint
                    )
                }
            ))
        }
        return result
    }

    var body: some View {
        let count = review.hiddenPaths.count
        let total = review.files.count
        let builtSections = sections
        let itemCount = builtSections.reduce(0) { $0 + $1.items.count }
        let hasHidden = !review.hiddenPaths.isEmpty
        let hasRisks = review.hasRisks

        let title: String = {
            if hasHidden && hasRisks {
                return lang.t("确认提交范围与风险", "Review Commit Scope & Risks")
            } else if hasRisks {
                return lang.t("提交前风险检查", "Pre-Commit Risk Check")
            }
            return lang.t("确认提交范围", "Review Commit Scope")
        }()

        let subtitle: String = {
            if hasHidden && hasRisks {
                return lang.t(
                    "本次将提交 \(total) 个文件（\(count) 个被筛选隐藏），并检测到 \(review.risks.totalRiskCount) 项风险。",
                    "Files to commit: \(total) (\(count) hidden by filter) · \(review.risks.totalRiskCount) risk(s) detected."
                )
            } else if hasRisks {
                return lang.t(
                    "本次将提交 \(total) 个文件，检测到以下 \(review.risks.totalRiskCount) 项潜在风险，请核对后再提交。",
                    "Files to commit: \(total). Detected \(review.risks.totalRiskCount) potential risk(s) below."
                )
            }
            return lang.t(
                "本次将提交 \(total) 个文件，其中以下 \(count) 个被筛选隐藏。",
                "Files to commit: \(total). Hidden by the current filter: \(count)."
            )
        }()

        let warningBanner: String? = review.risks.isDetachedHead
            ? lang.t("当前处于分离 HEAD 状态，提交后如果不创建分支可能会难以找回。",
                     "You are in detached HEAD state. Create a branch to avoid losing this commit.")
            : nil

        FileScopeReviewSheet(
            title: title,
            subtitle: subtitle,
            symbol: "exclamationmark.triangle.fill",
            badgeAccentIndex: 0,
            accentIndex: model.effectiveAccentIndex,
            sections: builtSections,
            warningBanner: warningBanner,
            warningActionTitle: review.risks.isDetachedHead ? lang.t("先新建分支…", "New Branch First…") : nil,
            onWarningAction: review.risks.isDetachedHead ? { model.createBranchBeforeCommit() } : nil,
            cancelTitle: lang.t("取消", "Cancel"),
            secondaryTitle: hasHidden ? lang.t("查看全部文件", "Show All Files") : nil,
            primaryTitle: actionTitle,
            primaryDisabled: model.isBusy,
            onCancel: { model.pendingFilteredCommit = nil },
            onSecondary: hasHidden ? { model.showAllCommitFiles() } : nil,
            onPrimary: { Task { await model.confirmFilteredCommit(review) } }
        )
        .frame(
            minWidth: 440,
            idealWidth: 480,
            maxWidth: .infinity,
            minHeight: 250,
            idealHeight: min(450, max(250, 225 + CGFloat(itemCount) * 24 + CGFloat(hasRisks ? builtSections.count * 30 : 0) + (warningBanner != nil ? 44 : 0))),
            maxHeight: .infinity
        )
    }
}

struct StageTrackedReviewSheet: View {
    let model: RepositoryWorkspaceModel
    let review: StageTrackedReview
    @Environment(\.appLanguage) private var lang

    private var sections: [FileScopeReviewSection] {
        var result: [FileScopeReviewSection] = []
        if !review.modifiedFiles.isEmpty {
            let tint = Color(hex: 0xF06A4E)
            result.append(FileScopeReviewSection(
                id: "modified",
                title: lang.t("将暂存 · 修改", "Will Stage · Modified"),
                tint: tint,
                items: review.modifiedFiles.map {
                    FileScopeReviewItem(id: "m:\($0.path)", path: $0.path, badge: "M", tint: tint)
                }
            ))
        }
        if !review.deletedFiles.isEmpty {
            let tint = Color(hex: 0xEF4444)
            result.append(FileScopeReviewSection(
                id: "deleted",
                title: lang.t("将暂存 · 删除", "Will Stage · Deleted"),
                tint: tint,
                items: review.deletedFiles.map {
                    FileScopeReviewItem(id: "d:\($0.path)", path: $0.path, badge: "D", tint: tint)
                }
            ))
        }
        if !review.protectedFiles.isEmpty {
            let tint = Color(hex: 0xF59E0B)
            result.append(FileScopeReviewSection(
                id: "protected",
                title: lang.t("已排除 · 不提交保护", "Excluded · Protected"),
                tint: tint,
                items: review.protectedFiles.map {
                    FileScopeReviewItem(id: "p:\($0.path)", path: $0.path, systemIcon: "lock.fill", tint: tint)
                }
            ))
        }
        if !review.untrackedFiles.isEmpty {
            let tint = Color.secondary
            result.append(FileScopeReviewSection(
                id: "untracked",
                title: lang.t("已排除 · 未跟踪文件", "Excluded · Untracked"),
                tint: tint,
                items: review.untrackedFiles.map {
                    FileScopeReviewItem(id: "u:\($0.path)", path: $0.path, badge: "+", tint: tint)
                }
            ))
        }
        if !review.conflictedFiles.isEmpty {
            let tint = Color(hex: 0xEF4444)
            result.append(FileScopeReviewSection(
                id: "conflicted",
                title: lang.t("已排除 · 冲突文件", "Excluded · Conflicted"),
                tint: tint,
                items: review.conflictedFiles.map {
                    FileScopeReviewItem(id: "c:\($0.path)", path: $0.path, badge: "!", tint: tint)
                }
            ))
        }
        return result
    }

    private var subtitle: String {
        if review.canStage {
            return lang.t(
                "将暂存 \(review.totalToStageCount) 个已跟踪文件（修改 \(review.modifiedFiles.count)、删除 \(review.deletedFiles.count)），排除 \(review.excludedCount) 个文件。",
                "Will stage \(review.totalToStageCount) tracked file(s) (\(review.modifiedFiles.count) modified, \(review.deletedFiles.count) deleted) and exclude \(review.excludedCount)."
            )
        }
        return lang.t(
            "没有可暂存的已跟踪修改或删除，以下 \(review.excludedCount) 个文件将被跳过。",
            "No tracked modifications or deletions to stage; \(review.excludedCount) file(s) will be excluded."
        )
    }

    private var warningBanner: String? {
        guard !review.hiddenToStagePaths.isEmpty else { return nil }
        let count = review.hiddenToStagePaths.count
        return lang.t(
            "当前筛选隐藏了其中 \(count) 个待暂存文件",
            "Current filter hides \(count) file(s) to be staged"
        )
    }

    var body: some View {
        let builtSections = sections
        let itemCount = builtSections.reduce(0) { $0 + $1.items.count }
        let primaryTitle = review.canStage
            ? lang.t("暂存 \(review.totalToStageCount) 个已跟踪文件", "Stage \(review.totalToStageCount) Tracked")
            : lang.t("无可暂存文件", "Nothing to Stage")

        FileScopeReviewSheet(
            title: lang.t("确认仅暂存已跟踪文件", "Review Tracked Staging"),
            subtitle: subtitle,
            symbol: "checkmark.circle.fill",
            badgeAccentIndex: model.effectiveAccentIndex,
            accentIndex: model.effectiveAccentIndex,
            sections: builtSections,
            warningBanner: warningBanner,
            emptyMessage: lang.t("没有可暂存的已跟踪修改或删除。", "No tracked modifications or deletions to stage."),
            cancelTitle: lang.t("取消", "Cancel"),
            secondaryTitle: review.hiddenToStagePaths.isEmpty ? nil : lang.t("查看全部文件", "Show All Files"),
            primaryTitle: primaryTitle,
            primaryDisabled: !review.canStage || model.isBusy,
            onCancel: { model.pendingStageTracked = nil },
            onSecondary: review.hiddenToStagePaths.isEmpty ? nil : { model.showAllStageTrackedFiles() },
            onPrimary: { Task { await model.confirmStageTracked(review) } }
        )
        .frame(
            minWidth: 460,
            idealWidth: 500,
            maxWidth: .infinity,
            minHeight: 260,
            idealHeight: min(500, max(260, 220 + CGFloat(itemCount) * 24 + CGFloat(builtSections.count) * 28)),
            maxHeight: .infinity
        )
    }
}
