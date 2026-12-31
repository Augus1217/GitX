import SwiftUI

struct RepositoryWorkspaceView: View {
    @Environment(\.interfaceLayout) private var metrics
    @Bindable var model: RepositoryWorkspaceModel
    @Environment(AppStore.self) private var store
    @Environment(\.openWindow) private var openWindow
    @Environment(\.colorScheme) private var scheme
    @Environment(\.appLanguage) private var lang
    @State private var statsScroll = ScrollActivityTracker()
    @State private var confirmDialog: GlassConfirmDialogData? = nil

    private var repository: SavedRepository { model.repository }

    var body: some View {
        GeometryReader { workspaceGeo in
            let workspaceWidth = max(1, workspaceGeo.size.width)
            let headerDensity = WorkspaceLayoutMetrics.headerDensity(for: workspaceWidth)

            VStack(spacing: 0) {
                workspaceHeader(density: headerDensity)
                    .padding(.horizontal, 16)
                    .padding(.top, metrics.section(12))
                    .padding(.bottom, metrics.section(12))

                if model.hasActiveOperationOrConflicts {
                    operationBanner
                        .padding(.horizontal, 16)
                        .padding(.bottom, metrics.section(8))
                }

                if let error = model.errorMessage {
                    HStack(spacing: 8) {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .foregroundStyle(Color(hex: 0xEF4444))
                        Text(error)
                            .font(.system(size: metrics.body(12)))
                            .lineLimit(2)
                        Spacer()
                        Button {
                            model.errorMessage = nil
                        } label: {
                            Image(systemName: "xmark")
                                .font(.system(size: 10, weight: .bold))
                        }
                        .buttonStyle(.plain)
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, metrics.row(8))
                    .background(Color(hex: 0xEF4444).opacity(0.12), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                    .padding(.horizontal, 16)
                    .padding(.bottom, metrics.section(8))
                }

                if model.statusSummary.isMissing {
                    VStack(spacing: metrics.section(14)) {
                        Image(systemName: "folder.badge.questionmark")
                            .font(.system(size: 40))
                            .foregroundStyle(Color(hex: 0xF59E0B))
                        Text(lang.t("仓库已被移动或已删除", "Repository moved or deleted"))
                            .font(.system(size: metrics.title(18), weight: .bold, design: .rounded))
                        Text(repository.path)
                            .font(.system(size: metrics.detail(12), design: .monospaced))
                            .foregroundStyle(.secondary)
                        Button(lang.t("从列表移除记录", "Remove from List"), role: .destructive) {
                            store.removeRepository(repository.id)
                        }
                        .buttonStyle(GlassDestructiveButtonStyle(filled: true, size: .large))
                    }
                    .glassCard(cornerRadius: 22, padding: 32)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    Group {
                        switch model.selectedTab {
                        case .changes, .history:
                            workspacePanes(width: workspaceWidth)
                        case .branches:
                            BranchesStashesView(model: model)
                        case .stats:
                            StatsDashboardView(
                                mode: .singleRepo(repository),
                                scrollTracker: statsScroll,
                                externalStats: model.repoStats,
                                externalLoading: model.isLoadingStats,
                                onRefresh: { await model.loadStats(force: true) }
                            )
                            .task {
                                if model.repoStats == nil {
                                    await model.loadStats()
                                }
                            }
                        }
                    }
                    .frame(minWidth: 0, maxWidth: .infinity, minHeight: 0, maxHeight: .infinity)
                }
            }
            .frame(width: workspaceWidth, height: max(1, workspaceGeo.size.height), alignment: .topLeading)
        }
        .modifier(MergeInsightLoader(model: model))
        .sheet(item: $model.pendingFilteredCommit) { review in
            FilteredCommitSheet(model: model, review: review)
        }
        .sheet(item: $model.pendingStageTracked) { review in
            StageTrackedReviewSheet(model: model, review: review)
        }
        .sheet(item: $model.pendingPull) { choice in
            BranchPullSheet(model: model, choice: choice)
        }
        .sheet(item: $model.pushPrompt) { prompt in
            switch prompt {
            case .destination(let choice):
                BranchPushSheet(model: model, choice: choice)
            case .rejected(let rejection):
                RejectedPushSheet(model: model, rejection: rejection)
            }
        }
        .sheet(isPresented: $model.showCreateBranchSheet) {
            CreateBranchSheet(model: model)
        }
        .sheet(isPresented: $model.showSaveStashSheet) {
            SaveStashSheet(model: model)
        }
        .sheet(isPresented: $model.showCreateTagSheet) {
            CreateTagSheet(model: model)
        }
        .sheet(isPresented: $model.showRepoSettingsSheet, onDismiss: {
            model.repoSettingsInitialSection = .identity
        }) {
            RepoSettingsSheet(model: model, initialSection: model.repoSettingsInitialSection)
        }
        .sheet(item: $model.pendingAISendReview) { review in
            AISendReviewSheet(model: model, review: review)
        }
        .sheet(isPresented: $model.showCreateChangeListSheet, onDismiss: {
            model.moveAfterCreatePaths = []
        }) {
            ChangeListSheet(
                model: model,
                initialPaths: model.moveAfterCreatePaths
            )
        }
        .sheet(item: $model.editingChangeList) { list in
            ChangeListSheet(model: model, editingList: list)
        }
        .sheet(isPresented: $model.showCreateWorktreeSheet, onDismiss: {
            model.worktreeStartPoint = nil
            model.worktreePresetBranch = nil
        }) {
            CreateWorktreeSheet(model: model)
        }
        .onChange(of: model.pendingForceDeleteBranch, initial: true) { _, name in
            guard let name else { return }
            model.pendingForceDeleteBranch = nil
            confirmDialog = .forceDeleteBranch(name, lang: lang) { [model] in
                Task { await model.deleteBranch(name, force: true) }
            }
        }
        .sheet(item: $model.pendingRemoveWorktree) { worktree in
            RemoveWorktreeSheet(model: model, worktree: worktree)
        }
        .sheet(item: $model.pendingLockWorktree) { worktree in
            LockWorktreeSheet(model: model, worktree: worktree)
        }
        .sheet(item: $confirmDialog) { data in
            GlassConfirmSheet(data: data)
        }
        .onChange(of: model.activeFileInspector, initial: true) { _, request in
            guard let request else { return }
            model.activeFileInspector = nil
            openToolWindow(.fileInspector(request))
        }
        .onChange(of: model.activeCompareRequest, initial: true) { _, request in
            guard let request else { return }
            model.activeCompareRequest = nil
            openToolWindow(.compare(request))
        }
        .onChange(of: model.showReflogSheet, initial: true) { _, show in
            guard show else { return }
            model.showReflogSheet = false
            openToolWindow(.reflog)
        }
        .sheet(item: $model.activeContainingRefsRequest) { request in
            CommitContainingRefsSheet(model: model, request: request)
        }
        .sheet(item: $model.pendingDetachedHeadLeave) { pending in
            DetachedHeadLeaveSheet(model: model, pending: pending) {
                model.pendingDetachedHeadLeave = nil
            }
        }
        .onChange(of: model.activeInteractiveRebaseRequest, initial: true) { _, request in
            guard let request else { return }
            model.activeInteractiveRebaseRequest = nil
            openToolWindow(.interactiveRebase(request))
        }
        .task {
            await model.loadInitialIfNeeded()
        }
    }

    private func openToolWindow(_ kind: WorkspaceToolWindowKind) {
        let result = store.openToolWindow(for: model.repository.id, kind: kind)
        if !result.reusedExisting {
            openWindow(id: "workspace-tool-window", value: result.id)
        }
    }

    private func workspacePanes(width: CGFloat) -> some View {
        GlassSplitView(
            axis: .horizontal,
            sizing: .fixedFirst(defaultSize: WorkspaceLayoutMetrics.refDrawerWidth(for: width),
                                maxFirst: WorkspaceLayoutMetrics.refDrawerLimit(for: width)),
            minFirst: WorkspaceLayoutMetrics.refDrawerMinWidth,
            minSecond: 0, // refDrawerLimit already reserves space for the nested split.
            spacing: WorkspaceLayoutMetrics.refDrawerSpacing,
            focus: store.showRepoRefDrawer ? .both : .secondOnly,
            preferredSize: $model.historyLayout.refDrawerWidth
        ) {
            RepoRefDrawerView(model: model)
                .padding(.bottom, metrics.section(14))
        } second: {
            if model.selectedTab == .changes {
                ChangesView(model: model, leadingInset: 0)
            } else {
                HistoryView(model: model, leadingInset: 0)
            }
        }
        .padding(.leading, WorkspaceLayoutMetrics.refDrawerLeadingPadding)
    }

    private func workspaceHeader(density: WorkspaceHeaderDensity) -> some View {
        let isCompact = density != .regular
        let iconOnlySecondaryActions = density == .minimal

        return VStack(spacing: metrics.section(10)) {
            // Row 1: Repo identity (flexible, truncates) + Unified Frosted Toolbar Groups (responsive)
            HStack(spacing: isCompact ? 8 : 12) {
                HStack(spacing: isCompact ? 8 : 10) {
                    RepoAvatarBadge(name: repository.name, accentIndex: model.effectiveAccentIndex, size: isCompact ? 36 : 40, cornerRadius: 11, imagePath: store.iconPath(for: repository))
                        .glassActions {
                            Button(lang.t("设置项目图标...", "Set Project Icon..."), systemImage: "photo") {
                                store.chooseRepositoryIconPanel(for: repository.id)
                            }
                            if repository.iconFileName != nil {
                                Button(lang.t("恢复默认图标", "Reset to Default Icon"), systemImage: "arrow.counterclockwise") {
                                    store.resetRepositoryIcon(for: repository.id)
                                }
                            }
                        }

                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        HStack(spacing: 6) {
                            Text(repository.name)
                                .font(.system(size: metrics.title(isCompact ? 15 : 16), weight: .bold, design: .rounded))
                                .lineLimit(1)
                                .truncationMode(.tail)

                            if model.isLinkedWorktree {
                                GlassDropdown {
                                    if let mainWt = model.mainWorktree {
                                        Button {
                                            Task { _ = await store.openWorktree(mainWt, from: repository, inNewWindow: false) }
                                        } label: {
                                            Label(lang.t("回到主工作树", "Go to Main Worktree"), systemImage: "house")
                                        }
                                    }
                                    Button {
                                        model.branchesSubTab = .worktrees
                                        model.selectedTab = .branches
                                    } label: {
                                        Label(lang.t("管理所有工作树", "Manage Worktrees"), systemImage: "rectangle.stack")
                                    }
                                } label: {
                                    HStack(spacing: 3.5) {
                                        Image(systemName: "rectangle.stack")
                                            .font(.system(size: 9.5, weight: .semibold))
                                        if !iconOnlySecondaryActions {
                                            Text("Worktree")
                                                .font(.system(size: 10.5, weight: .semibold))
                                                .lineLimit(1)
                                        }
                                    }
                                    .foregroundStyle(Color(hex: 0x0EA5E9))
                                    .padding(.horizontal, iconOnlySecondaryActions ? 6 : 7.5)
                                    .padding(.vertical, 3.5)
                                    .background(Color(hex: 0x0EA5E9).opacity(0.14), in: Capsule())
                                    .overlay {
                                        Capsule()
                                            .strokeBorder(Color(hex: 0x0EA5E9).opacity(0.28), lineWidth: 1)
                                    }
                                }
                                .fixedSize()
                                .help(lang.t("当前为关联工作树，点击查看主工作树或管理全部工作树", "Linked worktree — click to jump to main or manage all worktrees"))
                            }

                            // Branch quick switcher menu
                            GlassDropdown(width: 354) {
                                BranchQuickSearch(model: model)
                                Divider()
                                Button {
                                    model.openCreateBranchSheet()
                                } label: {
                                    Label(lang.t("新建分支...", "New Branch..."), systemImage: "plus")
                                }
                            } label: {
                                HStack(spacing: 4) {
                                    Image(systemName: "arrow.triangle.branch")
                                        .font(.system(size: 10, weight: .semibold))
                                    Text(model.statusSummary.currentBranch)
                                        .font(.system(size: metrics.body(11.5), weight: .semibold))
                                        .lineLimit(1)
                                        .truncationMode(.tail)
                                    Image(systemName: "chevron.down")
                                        .font(.system(size: 8.5, weight: .bold))
                                }
                                .foregroundStyle(GitXTheme.accentColor(for: model.effectiveAccentIndex))
                                .padding(.horizontal, isCompact ? 7.5 : 9)
                                .padding(.vertical, 4)
                                .background(GitXTheme.accentColor(for: model.effectiveAccentIndex).opacity(0.13), in: Capsule())
                                .overlay {
                                    Capsule()
                                        .strokeBorder(GitXTheme.accentColor(for: model.effectiveAccentIndex).opacity(0.24), lineWidth: 1)
                                }
                            }
                            .frame(maxWidth: iconOnlySecondaryActions ? 115 : 165, alignment: .leading)
                        }

                        Text(repository.abbreviatedPath)
                            .font(.system(size: metrics.detail(10.5)))
                            .foregroundStyle(.tertiary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                    }
                    .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
                }
                .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)

                // Right unified toolbar capsules (adapts smoothly to narrower widths)
                HStack(spacing: isCompact ? 6 : 8) {
                    // Primary Git Action Group
                    HStack(spacing: isCompact ? 1 : 2) {
                        WorkspaceSplitActionButton(
                            title: lang.t("拉取", "Pull"),
                            icon: "arrow.down.circle",
                            badge: model.statusSummary.behindCount,
                            badgeTint: Color(hex: 0x8B5CF6),
                            isHighlighted: false,
                            compact: isCompact,
                            disabled: model.isBusy,
                            primaryAction: { Task { await model.pull(rebase: false) } }
                        ) {
                            Button(lang.t("Pull (默认合并)", "Pull (Merge)"), systemImage: "arrow.triangle.merge") { Task { await model.pull(rebase: false) } }
                            Button("Pull --rebase", systemImage: "arrow.triangle.branch") { Task { await model.pull(rebase: true) } }
                        }

                        WorkspaceSplitActionButton(
                            title: lang.t("推送", "Push"),
                            icon: "arrow.up.circle",
                            badge: model.statusSummary.aheadCount,
                            badgeTint: Color(hex: 0x3B82F6),
                            isHighlighted: model.statusSummary.aheadCount > 0,
                            compact: isCompact,
                            disabled: model.isBusy,
                            primaryAction: { Task { await model.push() } }
                        ) {
                            Button("Push", systemImage: "arrow.up.circle") { Task { await model.push() } }
                            Button(lang.t("Push 并推送标签 (--tags)", "Push with Tags (--tags)"), systemImage: "tag") { Task { await model.push(tags: true) } }
                            Divider()
                            Button(lang.t("强制推送 (--force-with-lease)", "Force Push (--force-with-lease)"), systemImage: "exclamationmark.triangle", role: .destructive) {
                                confirmDialog = GlassConfirmDialogData(
                                    title: lang.t("确认强制推送？", "Force push?"),
                                    subtitle: "git push --force-with-lease",
                                    message: lang.t("强制推送可能会覆盖远端分支上的提交历史，请确保你了解风险。", "Force pushing may overwrite remote branch history. Make sure you understand the risk."),
                                    confirmTitle: lang.t("确认强制推送", "Force Push"), accentIndex: 0
                                ) {
                                    Task { await model.push(forceWithLease: true) }
                                }
                            }
                        }

                        Divider()
                            .frame(height: 16)
                            .padding(.horizontal, isCompact ? 2.5 : 4)

                        WorkspaceToolbarPillButton(
                            title: lang.t("抓取", "Fetch"),
                            icon: "arrow.triangle.2.circlepath",
                            compact: isCompact,
                            iconOnly: iconOnlySecondaryActions,
                            disabled: model.isBusy
                        ) {
                            Task { await model.fetch() }
                        }

                        WorkspaceToolbarPillButton(
                            title: lang.t("贮藏", "Stash"),
                            icon: "archivebox",
                            compact: isCompact,
                            iconOnly: iconOnlySecondaryActions,
                            disabled: model.isBusy
                        ) {
                            model.showSaveStashSheet = true
                        }

                        WorkspaceToolbarPillButton(
                            title: lang.t("分支", "Branch"),
                            icon: "plus.circle",
                            compact: isCompact,
                            iconOnly: iconOnlySecondaryActions,
                            disabled: model.isBusy
                        ) {
                            model.openCreateBranchSheet()
                        }
                    }
                    .padding(3)
                    .background(toolbarGroupBackground)

                    // Secondary Utility Icons Group
                    HStack(spacing: isCompact ? 0 : 1) {
                        GlassDropdown {
                            Button {
                                store.openInFinder(repository)
                            } label: {
                                Label(lang.t("在 Finder 中显示", "Reveal in Finder"), systemImage: "folder")
                            }
                            if !store.installedRepositoryApps.isEmpty {
                                Divider()
                                RepositoryExternalAppActions(store: store, path: repository.path)
                            }
                        } label: {
                            Image(systemName: "arrow.up.right.square")
                                .font(.system(size: isCompact ? 12 : 12.5, weight: .medium))
                                .frame(width: isCompact ? 27 : 30, height: isCompact ? 28 : 30)
                        }
                        .fixedSize()
                        .accessibilityLabel(lang.t("打开仓库目录", "Open Repository Directory"))
                        .help(lang.t("打开仓库目录", "Open Repository Directory"))
                        WorkspaceIconPillButton(symbol: "clock.arrow.2.circlepath", compact: isCompact, help: lang.t("操作历史与恢复 (Reflog)", "Operation History & Recovery (Reflog)")) {
                            model.showReflogSheet = true
                        }
                        WorkspaceIconPillButton(symbol: "globe", compact: isCompact, help: lang.t("在浏览器打开远端", "Open Remote in Browser")) {
                            store.openRemoteInBrowser(repository)
                        }
                        WorkspaceIconPillButton(symbol: "gearshape", compact: isCompact, help: lang.t("仓库设置", "Repository Settings")) {
                            model.showRepoSettingsSheet = true
                        }
                        WorkspaceIconPillButton(symbol: "arrow.clockwise", compact: isCompact, help: lang.t("刷新", "Refresh")) {
                            Task { await model.refreshAll() }
                        }
                    }
                    .padding(3)
                    .background(toolbarGroupBackground)
                }
                .fixedSize(horizontal: true, vertical: false)
                .layoutPriority(1)
            }

            // Row 2: Segmented Tabs + Ref Drawer Toggle + Live Status Summary Capsule
            HStack(spacing: isCompact ? 7 : 10) {
                GlassPillSegmentedControl(
                    options: WorkspaceTab.allCases,
                    selection: $model.selectedTab,
                    label: { tab in
                        if tab == .changes && model.statusSummary.totalDirtyCount > 0 {
                            return "\(tab.title(in: lang)) (\(model.statusSummary.totalDirtyCount))"
                        }
                        return tab.title(in: lang)
                    },
                    icon: { $0.icon },
                    size: isCompact ? .compact : .regular
                )

                if model.selectedTab == .changes || model.selectedTab == .history {
                    GlassFilterTogglePill(
                        title: lang.t("分支栏", "Refs"),
                        icon: "sidebar.squares.leading",
                        isOn: Binding(
                            get: { store.showRepoRefDrawer },
                            set: { newVal in
                                withAnimation(.spring(response: 0.25, dampingFraction: 0.86)) {
                                    store.showRepoRefDrawer = newVal
                                }
                            }
                        ),
                        size: isCompact ? .compact : .regular
                    )
                    .help(lang.t("显示/隐藏分支与贮藏侧栏 (⌥⌘B)", "Show/Hide Branches & Stashes Drawer (⌥⌘B)"))
                }

                if model.selectedTab == .history {
                    HistoryPaneFocusSwitcher(
                        focus: $model.historyLayout.focus,
                        compact: isCompact
                    )
                }

                Spacer(minLength: 4)

                if model.isBusy {
                    HStack(spacing: 6) {
                        ProgressView().controlSize(.mini)
                        Text(model.busyMessage)
                            .font(.system(size: metrics.body(11.5), weight: .medium))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                    .padding(.horizontal, 10)
                    .padding(.vertical, 5)
                    .background(GitXTheme.subtleFill(scheme: scheme), in: Capsule())
                } else {
                    HStack(spacing: 6) {
                        if model.statusSummary.aheadCount > 0 {
                            StatusBadgePill(text: lang.t("待推送 \(model.statusSummary.aheadCount)", "Ahead \(model.statusSummary.aheadCount)"), icon: "arrow.up", tint: Color(hex: 0x3B82F6))
                        }
                        if model.statusSummary.behindCount > 0 {
                            StatusBadgePill(text: lang.t("待拉取 \(model.statusSummary.behindCount)", "Behind \(model.statusSummary.behindCount)"), icon: "arrow.down", tint: Color(hex: 0x8B5CF6))
                        }
                        if model.statusSummary.conflictedCount > 0 {
                            StatusBadgePill(text: lang.t("冲突 \(model.statusSummary.conflictedCount)", "\(model.statusSummary.conflictedCount) conflicts"), icon: "exclamationmark.triangle.fill", tint: Color(hex: 0xEF4444), filled: true)
                        } else if model.statusSummary.totalDirtyCount > 0 {
                            StatusBadgePill(
                                text: iconOnlySecondaryActions
                                    ? lang.t("\(model.statusSummary.totalDirtyCount) 处改动", "\(model.statusSummary.totalDirtyCount) changes")
                                    : lang.t("\(model.statusSummary.totalDirtyCount) 处未提交改动", "\(model.statusSummary.totalDirtyCount) uncommitted changes"),
                                icon: "circle.fill",
                                tint: Color(hex: 0xF06A4E)
                            )
                        } else {
                            StatusBadgePill(text: lang.t("工作区干净", "Clean"), icon: "checkmark.circle.fill", tint: Color(hex: 0x10B981))
                        }
                    }
                }
            }
        }
        .glassCard(cornerRadius: 18, padding: isCompact ? 11 : 13)
    }

    private var operationBanner: some View {
        let op = model.operationInProgress
        let hasConflicts = model.hasConflicts
        let isPausedForEdit = !hasConflicts && (op?.isPausedForEdit == true)
        let tint: Color = hasConflicts ? Color(hex: 0xEF4444) : (isPausedForEdit ? Color(hex: 0xF59E0B) : Color(hex: 0x10B981))

        return HStack(spacing: 10) {
            Image(systemName: op?.kind.icon ?? "exclamationmark.triangle.fill")
                .font(.system(size: 13.5, weight: .bold))
                .foregroundStyle(tint)

            VStack(alignment: .leading, spacing: metrics.detailGap(1.5)) {
                HStack(spacing: 6) {
                    Text(op?.kind.title(in: lang) ?? lang.t("检测到未解决冲突", "Unresolved Conflicts"))
                        .font(.system(size: metrics.title(12.5), weight: .bold))
                        .lineLimit(1)
                    if let source = op?.sourceLabel, !source.isEmpty {
                        Text(source)
                            .font(.system(size: metrics.detail(11), weight: .semibold, design: .monospaced))
                            .foregroundStyle(tint)
                            .lineLimit(1)
                    }
                    if hasConflicts {
                        StatusBadgePill(
                            text: lang.t("剩余 \(model.conflictedFiles.count) 个冲突", "\(model.conflictedFiles.count) remaining"),
                            tint: Color(hex: 0xEF4444),
                            filled: true
                        )
                    } else if isPausedForEdit {
                        StatusBadgePill(
                            text: lang.t("编辑暂停中", "Paused for Edit"),
                            icon: "pause.fill",
                            tint: Color(hex: 0xF59E0B),
                            filled: true
                        )
                    } else {
                        StatusBadgePill(
                            text: lang.t("全部已解决", "All resolved"),
                            icon: "checkmark",
                            tint: Color(hex: 0x10B981),
                            filled: true
                        )
                    }
                }
                Text(
                    hasConflicts
                        ? lang.t("请在右侧冲突编辑器中选择保留当前/传入/双方或微调后保存。", "Resolve each conflict on the right, then save and continue.")
                        : (isPausedForEdit
                            ? lang.t("已停在此提交供你编辑文件或修改提交信息，完成后点击“继续变基”。", "Paused at this commit so you can edit or amend. Click Continue Rebase when ready.")
                            : lang.t("所有冲突文件已解决并暂存，可点击右侧按钮完成操作。", "All conflicts are staged. Click the button on the right to finish."))
                )
                .font(.system(size: metrics.detail(11)))
                .foregroundStyle(.secondary)
                .lineLimit(1)
            }

            Spacer(minLength: 6)

            if hasConflicts && model.selectedTab != .changes {
                Button(lang.t("前往解决", "Resolve")) {
                    model.selectedTab = .changes
                    model.selectFirstConflictedFile()
                }
                .buttonStyle(GlassSecondaryButtonStyle(tint: Color(hex: 0xEF4444), size: .compact))
            }

            if let op {
                Button(op.kind.abortTitle(in: lang)) {
                    confirmDialog = GlassConfirmDialogData(
                        title: lang.t("确认\(op.kind.abortTitle(in: lang))？", "Confirm \(op.kind.abortTitle(in: lang))?"),
                        subtitle: op.sourceLabel ?? op.kind.title(in: lang),
                        message: lang.t(
                            "中止操作将回退此次操作产生的所有冲突修改与暂存状态。",
                            "Aborting will roll back all changes and conflict resolutions from this operation."
                        ),
                        confirmTitle: op.kind.abortTitle(in: lang),
                        symbol: op.kind.icon,
                        accentIndex: 0,
                        isDestructive: true
                    ) {
                        Task { await model.abortCurrentOperation() }
                    }
                }
                .buttonStyle(GlassDestructiveButtonStyle(size: .compact))
                .disabled(model.isBusy)

                if op.kind == .rebase {
                    Button(op.kind.skipTitle(in: lang)) {
                        confirmDialog = GlassConfirmDialogData(
                            title: lang.t("确认跳过当前变基提交？", "Skip current rebase commit?"),
                            subtitle: op.sourceLabel ?? op.kind.title(in: lang),
                            message: lang.t(
                                "跳过此提交将丢弃该提交引入的修改并继续处理后续提交。",
                                "Skipping this commit discards its changes and proceeds to the next commit."
                            ),
                            confirmTitle: op.kind.skipTitle(in: lang),
                            symbol: "forward.end",
                            accentIndex: 0,
                            isDestructive: true
                        ) {
                            Task { await model.skipCurrentOperation() }
                        }
                    }
                    .buttonStyle(GlassSecondaryButtonStyle(tint: Color(hex: 0xF59E0B), size: .compact))
                    .disabled(model.isBusy)
                }

                Button(op.kind.continueTitle(in: lang)) {
                    Task { await model.continueCurrentOperation() }
                }
                .buttonStyle(GlassPrimaryButtonStyle(accentIndex: isPausedForEdit ? 4 : 3, size: .compact))
                .disabled(hasConflicts || model.isBusy)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, metrics.row(9))
        .background(
            tint.opacity(scheme == .dark ? 0.16 : 0.10),
            in: RoundedRectangle(cornerRadius: 12, style: .continuous)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(tint.opacity(0.32), lineWidth: 1)
        }
    }

    private var toolbarGroupBackground: some View {
        Capsule(style: .continuous)
            .fill(scheme == .dark ? Color.white.opacity(0.06) : Color.black.opacity(0.035))
            .overlay {
                Capsule(style: .continuous)
                    .strokeBorder(GitXTheme.cardBorder(scheme: scheme), lineWidth: 1)
            }
    }
}

// MARK: - Unified Workspace Toolbar Components

private struct WorkspaceToolbarPillButton: View {
    let title: String
    let icon: String
    var compact: Bool = false
    var iconOnly: Bool = false
    var disabled: Bool = false
    let action: () -> Void

    @State private var isHovered = false
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        Button(action: action) {
            HStack(spacing: compact ? 4 : 5) {
                Image(systemName: icon)
                    .font(.system(size: compact ? 11 : 11.5, weight: .semibold))
                if !iconOnly {
                    Text(title)
                        .font(.system(size: compact ? 11.5 : 12, weight: .medium))
                        .lineLimit(1)
                }
            }
            .fixedSize(horizontal: true, vertical: false)
            .foregroundStyle(isHovered ? Color.primary : Color.primary.opacity(0.84))
            .padding(.horizontal, iconOnly ? 8 : (compact ? 8.5 : 11))
            .frame(height: compact ? 28 : 30)
            .background {
                if isHovered {
                    Capsule(style: .continuous)
                        .fill(scheme == .dark ? Color.white.opacity(0.12) : Color.white.opacity(0.95))
                        .shadow(color: Color.black.opacity(scheme == .dark ? 0.2 : 0.06), radius: 4, x: 0, y: 1)
                }
            }
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .disabled(disabled)
        .opacity(disabled ? 0.5 : 1)
        .help(title)
        .onHover { isHovered = $0 }
    }
}

private struct WorkspaceSplitActionButton<MenuContent: View>: View {
    let title: String
    let icon: String
    let badge: Int
    let badgeTint: Color
    let isHighlighted: Bool
    var compact: Bool = false
    var disabled: Bool = false
    let primaryAction: () -> Void
    @ViewBuilder let menuContent: MenuContent

    @State private var isHovered = false
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        HStack(spacing: 0) {
            Button(action: primaryAction) {
                HStack(spacing: compact ? 4 : 5) {
                    Image(systemName: icon)
                        .font(.system(size: compact ? 11 : 11.5, weight: .semibold))
                    Text(title)
                        .font(.system(size: compact ? 11.5 : 12, weight: .semibold))
                        .lineLimit(1)
                    if badge > 0 {
                        Text("\(badge)")
                            .font(.system(size: 9.5, weight: .bold, design: .rounded))
                            .foregroundStyle(.white)
                            .padding(.horizontal, 5)
                            .padding(.vertical, 1)
                            .background(badgeTint, in: Capsule())
                    }
                }
                .fixedSize(horizontal: true, vertical: false)
                .padding(.leading, compact ? 8.5 : 11)
                .padding(.trailing, compact ? 3 : 4)
                .frame(height: compact ? 28 : 30)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .disabled(disabled)

            GlassDropdown {
                menuContent
            } label: {
                Image(systemName: "chevron.down")
                    .font(.system(size: 8.5, weight: .bold))
                    .foregroundStyle(isHighlighted ? Color(hex: 0x2563EB) : Color.secondary)
                    .frame(width: compact ? 16 : 19, height: compact ? 28 : 30)
                    .contentShape(Rectangle())
            }
            .fixedSize()
            .disabled(disabled)
        }
        .foregroundStyle(isHighlighted ? Color(hex: 0x2563EB) : Color.primary.opacity(0.88))
        .background {
            Capsule(style: .continuous)
                .fill(
                    isHighlighted
                        ? Color(hex: 0x3B82F6).opacity(isHovered ? 0.2 : 0.14)
                        : (isHovered ? (scheme == .dark ? Color.white.opacity(0.12) : Color.white.opacity(0.95)) : Color.clear)
                )
                .shadow(
                    color: (isHovered && !isHighlighted) ? Color.black.opacity(scheme == .dark ? 0.2 : 0.06) : Color.clear,
                    radius: 4,
                    x: 0,
                    y: 1
                )
        }
        .opacity(disabled ? 0.5 : 1)
        .onHover { isHovered = $0 }
    }
}

private struct WorkspaceIconPillButton: View {
    let symbol: String
    var compact: Bool = false
    let help: String
    let action: () -> Void

    @State private var isHovered = false
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: compact ? 12 : 12.5, weight: .medium))
                .foregroundStyle(isHovered ? Color.primary : Color.secondary)
                .frame(width: compact ? 27 : 30, height: compact ? 28 : 30)
                .background {
                    if isHovered {
                        Circle()
                            .fill(scheme == .dark ? Color.white.opacity(0.12) : Color.white.opacity(0.95))
                            .shadow(color: Color.black.opacity(scheme == .dark ? 0.2 : 0.06), radius: 4, x: 0, y: 1)
                    }
                }
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .help(help)
        .onHover { isHovered = $0 }
    }
}

private struct BranchQuickSearch: View {
    let model: RepositoryWorkspaceModel
    @Environment(\.appLanguage) private var lang
    @Environment(\.glassMenuDismiss) private var dismissMenu
    @Environment(AppStore.self) private var store
    @State private var query = ""
    @State private var highlightedID: String?
    @FocusState private var searching: Bool

    var body: some View {
        let trimmedQuery = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let matches = GitBranch.search(model.branches, query: query)
        let locals = model.branchRows(matches.local, searching: !trimmedQuery.isEmpty)
        let remotes = model.branchRows(matches.remote, searching: !trimmedQuery.isEmpty)
        let allMatches = locals + remotes
        let count = allMatches.count
        let maxListHeight: CGFloat = 314

        VStack(spacing: 6) {
            HStack {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                TextField(lang.t("搜索本地或远程分支…", "Search local or remote branches…"), text: $query)
                    .textFieldStyle(.plain)
                    .focused($searching)
                    .onSubmit {
                        if let target = BranchTreeRow.submitTarget(in: allMatches, query: query, highlightedID: highlightedID) {
                            switch target.item {
                            case .folder(let folder):
                                model.branchFolderExpansion[folder.path] = !folder.expanded
                            case .branch(let branch):
                                dismissMenu()
                                activate(branch)
                            }
                        }
                    }
                    .onKeyPress(.downArrow) {
                        highlightedID = BranchTreeRow.stepHighlight(in: allMatches, currentID: highlightedID, delta: 1)
                        return .handled
                    }
                    .onKeyPress(.upArrow) {
                        highlightedID = BranchTreeRow.stepHighlight(in: allMatches, currentID: highlightedID, delta: -1)
                        return .handled
                    }
                if query.isEmpty {
                    BranchGroupingButton(model: model)
                } else {
                    Button {
                        query = ""
                        highlightedID = nil
                        searching = true
                    } label: {
                        Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(lang.t("清空搜索", "Clear search"))
                }
            }
            .modifier(GlassMenuSearchField(focused: searching))

            if count == 0 {
                Text(trimmedQuery.isEmpty
                     ? lang.t("暂无分支", "No branches")
                     : lang.t("没有匹配的分支", "No matching branches"))
                    .foregroundStyle(.secondary)
                    .padding()
            } else if count <= 9 {
                ViewThatFits(in: .vertical) {
                    VStack(alignment: .leading, spacing: 2) {
                        sections(locals: locals, remotes: remotes)
                    }
                    .fixedSize(horizontal: false, vertical: true)
                    scrollableList(lazy: false, locals: locals, remotes: remotes, allMatches: allMatches, height: maxListHeight)
                }
                .frame(maxHeight: maxListHeight)
                .fixedSize(horizontal: false, vertical: true)
            } else {
                scrollableList(lazy: true, locals: locals, remotes: remotes, allMatches: allMatches, height: maxListHeight)
            }
        }
        .onAppear { searching = true }
        .onChange(of: model.groupBranchesByDirectory) { highlightedID = nil }
        .onChange(of: model.branchFolderExpansion) {
            if !allMatches.contains(where: { $0.id == highlightedID }) { highlightedID = nil }
            searching = true
        }
        .onChange(of: query) { _, newValue in
            let term = newValue.trimmingCharacters(in: .whitespacesAndNewlines)
            let (nextLocals, nextRemotes) = GitBranch.search(model.branches, query: newValue)
            let nextMatches = nextLocals + nextRemotes
            highlightedID = term.isEmpty ? nil : nextMatches.first?.id
        }
    }

    private func scrollableList(lazy: Bool, locals: [BranchTreeRow], remotes: [BranchTreeRow], allMatches: [BranchTreeRow], height: CGFloat) -> some View {
        ScrollViewReader { proxy in
            ScrollView {
                if lazy {
                    LazyVStack(alignment: .leading, spacing: 2) {
                        sections(locals: locals, remotes: remotes)
                    }
                } else {
                    VStack(alignment: .leading, spacing: 2) {
                        sections(locals: locals, remotes: remotes)
                    }
                }
            }
            .frame(height: height)
            .onChange(of: highlightedID) { _, id in
                if let id { proxy.scrollTo(id) }
            }
            .onChange(of: query) { _, _ in
                if let top = allMatches.first?.id { proxy.scrollTo(top, anchor: .top) }
            }
        }
    }

    @ViewBuilder
    private func sections(locals: [BranchTreeRow], remotes: [BranchTreeRow]) -> some View {
        section(lang.t("本地分支", "Local Branches"), branches: locals)
        section(lang.t("远程分支", "Remote Branches"), branches: remotes)
    }

    private func activate(_ branch: GitBranch) {
        if branch.isRemote {
            Task { await model.activateRemote(branch) }
        } else if !branch.isCurrent, let occupied = model.worktreeByBranch[branch.name] {
            Task { _ = await store.openWorktree(occupied, from: model.repository, inNewWindow: false) }
        } else if !branch.isCurrent {
            Task { await model.checkoutBranch(branch.name) }
        }
    }

    @ViewBuilder
    private func section(_ title: String, branches: [BranchTreeRow]) -> some View {
        if !branches.isEmpty {
            let worktrees = model.worktreeByBranch
            GlassMenuSection(title) {
                BranchTreeRows(model: model, rows: branches, highlightedID: highlightedID) { branch, title in
                    let occupied = branch.isCurrent || branch.isRemote ? nil : worktrees[branch.name]
                    Button {
                        activate(branch)
                    } label: {
                        HStack {
                            Text(title)
                            if occupied != nil {
                                Image(systemName: "rectangle.stack")
                            }
                        }
                    }
                    .glassMenuSelected(branch.isCurrent)
                    .glassMenuHighlighted(branch.id == highlightedID)
                    .help(branch.name)
                }
            }
        }
    }
}

extension GlassConfirmDialogData {
    static func forceDeleteBranch(_ name: String, lang: AppLanguage, onConfirm: @escaping () -> Void) -> Self {
        GlassConfirmDialogData(
            title: lang.t("分支尚未完全合并", "Branch Not Fully Merged"),
            subtitle: name,
            message: lang.t(
                "强制删除本地分支「\(name)」可能导致未合并的提交丢失。远程分支不受影响。",
                "If you force delete the local branch “\(name)”, you may lose unmerged commits. Remote branches are unaffected."
            ),
            confirmTitle: lang.t("强制删除", "Force Delete"),
            onConfirm: onConfirm
        )
    }
}
