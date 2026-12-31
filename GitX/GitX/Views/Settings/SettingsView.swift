import AppKit
import SwiftUI

struct SettingsView: View {
    @Environment(\.interfaceLayout) private var metrics
    @Environment(AppStore.self) private var store
    @Environment(\.appLanguage) private var lang
    @Environment(\.colorScheme) private var scheme

    @State private var selectedTab: SettingsTab = .general
    @State private var gitVersionText = ""
    @State private var gitPathText = ""
    @State private var testResultText: String?
    @State private var testSucceeded = false
    @State private var isTestingAI = false
    @State private var modelList = AIModelList()
    @State private var modelRefresh = 0
    @State private var isFullScreen = false

    private enum SettingsTab: String, CaseIterable, Identifiable {
        case general
        case layout
        case ai

        var id: String { rawValue }

        var icon: String {
            switch self {
            case .layout: return "textformat.size"
            case .general: return "gearshape.fill"
            case .ai: return "sparkles"
            }
        }

        func title(in lang: AppLanguage) -> String {
            switch self {
            case .layout: return lang.t("字体与间距", "Text & Spacing")
            case .general: return lang.t("通用", "General")
            case .ai: return lang.t("AI 助手", "AI Assistant")
            }
        }
    }

    private var accentIndex: Int {
        if selectedTab == .general {
            return store.settings.repoAccentMode == .fixed
                ? GitXTheme.normalizedAccentIndex(store.settings.fixedRepoAccentIndex)
                : 1
        }
        return 5
    }

    var body: some View {
        ZStack {
            AmbientCanvasBackground(accentIndex: accentIndex)

            VStack(spacing: 0) {
                // Custom Header Bar aligned cleanly beside macOS traffic lights
                HStack(spacing: 12) {
                    HStack(spacing: 8) {
                        ZStack {
                            RoundedRectangle(cornerRadius: 8, style: .continuous)
                                .fill(GitXTheme.accentGradient(for: accentIndex))
                                .frame(width: 24, height: 24)
                                .shadow(color: GitXTheme.accentColor(for: accentIndex).opacity(0.32), radius: 5, x: 0, y: 2)
                            Image(systemName: selectedTab.icon)
                                .font(.system(size: 11.5, weight: .bold))
                                .foregroundStyle(.white)
                        }
                        Text(lang.t("设置", "Settings"))
                            .font(.system(size: 15, weight: .bold, design: .rounded))
                            .foregroundStyle(.primary)
                    }

                    Spacer()

                    GlassPillSegmentedControl(
                        options: SettingsTab.allCases,
                        selection: $selectedTab,
                        label: { $0.title(in: lang) },
                        icon: { $0.icon }
                    )
                    .fixedSize()
                }
                .padding(.leading, isFullScreen ? 20 : 76)
                .padding(.trailing, 20)
                .padding(.top, isFullScreen ? 12 : 8)
                .padding(.bottom, 6)
                .background(TitlebarDragZoomArea())

                ScrollView {
                    VStack(alignment: .leading, spacing: 14) {
                        switch selectedTab {
                        case .general:
                            generalContent
                                .transition(.opacity.combined(with: .offset(y: 4)))
                        case .layout:
                            InterfaceLayoutSettings()
                        case .ai:
                            aiContent
                                .transition(.opacity.combined(with: .offset(y: 4)))
                        }
                    }
                    .padding(.horizontal, 20)
                    .padding(.top, 8)
                    .padding(.bottom, 20)
                }
                .id(selectedTab)
            }
            .ignoresSafeArea(edges: .top)
        }
        .frame(minWidth: 560, idealWidth: 660, maxWidth: .infinity, minHeight: 460, idealHeight: 580, maxHeight: .infinity)
        .background(SettingsWindowConfigurator(themeMode: store.settings.themeMode, isFullScreen: $isFullScreen))
        .animation(.spring(response: 0.28, dampingFraction: 0.86), value: selectedTab)
        .onChange(of: store.settings.aiConfig) { _, _ in
            testResultText = nil
        }
        .task {
            gitPathText = await GitRunner.shared.gitPath ?? ""
            gitVersionText = await GitRunner.shared.versionString()
        }
    }

    private struct LanguageOption: Hashable, Identifiable {
        let language: AppLanguage?
        var id: AppLanguage? { language }
        static let options = [LanguageOption(language: nil)] + AppLanguage.allCases.map { LanguageOption(language: $0) }
    }

    private func languagePicker(
        automatic: String, selection: AppLanguage?, onChange: @escaping (AppLanguage?) -> Void
    ) -> some View {
        GlassPillSegmentedControl(
            options: LanguageOption.options,
            selection: Binding(
                get: { LanguageOption(language: selection) },
                set: { onChange($0.language) }
            ),
            label: { $0.language?.displayName ?? automatic }
        )
        .fixedSize()
    }

    // MARK: - General Tab

    private var generalContent: some View {
        @Bindable var bindableStore = store

        return VStack(alignment: .leading, spacing: metrics.section(14)) {
            // Card 1: Appearance & Experience
            VStack(alignment: .leading, spacing: metrics.row(14)) {
                SettingsCardHeader(
                    title: lang.t("外观与体验", "Appearance & Experience"),
                    icon: "paintbrush.fill",
                    tint: Color(hex: 0x4A8EF7)
                )

                // Language Row
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("界面语言", "Language"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text(lang.t("实时切换全应用显示语言", "Switch app display language immediately"))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    languagePicker(
                        automatic: lang.t("跟随系统", "System"),
                        selection: store.settings.followsSystemLanguage ? nil : store.settings.language,
                        onChange: { store.setLanguage($0) }
                    )
                }

                cardDivider

                // Theme Mode Row
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("主题模式", "Theme Mode"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text(lang.t("支持浅色、深色或跟随系统", "Light, dark, or match system appearance"))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    GlassPillSegmentedControl(
                        options: AppThemeMode.allCases,
                        selection: Binding(
                            get: { store.settings.themeMode },
                            set: { newMode in
                                withAnimation(.spring(response: 0.25, dampingFraction: 0.85)) {
                                    store.setThemeMode(newMode)
                                }
                            }
                        ),
                        label: { $0.label(in: lang) },
                        icon: { themeIcon(for: $0) }
                    )
                    .fixedSize()
                }

                cardDivider

                // Repository Accent Color Row
                VStack(alignment: .leading, spacing: metrics.row(10)) {
                    HStack(spacing: 12) {
                        VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                            Text(lang.t("仓库主题色", "Repository Theme Color"))
                                .font(.system(size: metrics.body(13), weight: .medium))
                                .foregroundStyle(.primary)
                            Text(lang.t("按仓库随机配色，或为所有仓库统一固定主题色", "Use a distinct color per repository or one fixed color for all"))
                                .font(.system(size: metrics.detail(11)))
                                .foregroundStyle(.secondary)
                        }

                        Spacer(minLength: 8)

                        GlassPillSegmentedControl(
                            options: RepoAccentColorMode.allCases,
                            selection: Binding(
                                get: { store.settings.repoAccentMode },
                                set: { newMode in
                                    withAnimation(.spring(response: 0.25, dampingFraction: 0.85)) {
                                        store.setRepoAccentMode(newMode)
                                    }
                                }
                            ),
                            label: { $0.label(in: lang) },
                            icon: { $0.icon }
                        )
                        .fixedSize()
                    }

                    if store.settings.repoAccentMode == .fixed {
                        let currentFixedIndex = GitXTheme.normalizedAccentIndex(store.settings.fixedRepoAccentIndex)
                        let currentFixedColor = GitXTheme.accentColor(for: currentFixedIndex)

                        HStack(spacing: 10) {
                            HStack(spacing: 6) {
                                Text(lang.t("固定主题色", "Fixed Accent"))
                                    .font(.system(size: metrics.detail(11.5), weight: .medium))
                                    .foregroundStyle(.secondary)
                                Text(GitXTheme.accentName(for: currentFixedIndex, language: lang))
                                    .font(.system(size: 10.5, weight: .semibold))
                                    .foregroundStyle(currentFixedColor)
                                    .padding(.horizontal, 7)
                                    .padding(.vertical, 2)
                                    .background(
                                        currentFixedColor.opacity(scheme == .dark ? 0.18 : 0.11),
                                        in: Capsule(style: .continuous)
                                    )
                            }

                            Spacer(minLength: 8)

                            HStack(spacing: 8) {
                                ForEach(Array(GitXTheme.accentPairs.enumerated()), id: \.offset) { idx, pair in
                                    let selected = currentFixedIndex == idx
                                    let colorName = GitXTheme.accentName(for: idx, language: lang)
                                    Button {
                                        withAnimation(.spring(response: 0.22, dampingFraction: 0.8)) {
                                            store.setFixedRepoAccentIndex(idx)
                                        }
                                    } label: {
                                        ZStack {
                                            Circle()
                                                .fill(GitXTheme.accentGradient(for: idx))
                                                .frame(width: 24, height: 24)
                                                .shadow(
                                                    color: pair.start.opacity(selected ? 0.45 : 0.20),
                                                    radius: selected ? 6 : 2,
                                                    x: 0,
                                                    y: selected ? 2 : 1
                                                )
                                            if selected {
                                                Circle()
                                                    .strokeBorder(Color.white, lineWidth: 2)
                                                    .frame(width: 24, height: 24)
                                                Image(systemName: "checkmark")
                                                    .font(.system(size: 10, weight: .bold))
                                                    .foregroundStyle(.white)
                                            }
                                        }
                                    }
                                    .buttonStyle(.plain)
                                    .help(colorName)
                                    .accessibilityLabel(colorName)
                                }
                            }
                        }
                        .padding(.top, 2)
                        .transition(.opacity.combined(with: .offset(y: -4)))
                    }
                }

                cardDivider

                // Changes View Mode Row
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("文件状态视图", "Changes View Mode"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text(lang.t("选择 Git 原生暂存区或文件级变更列表分组", "Choose Git staging area or file-level changelists"))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    GlassPillSegmentedControl(
                        options: ChangesViewMode.allCases,
                        selection: Binding(
                            get: { store.settings.changesViewMode },
                            set: { newMode in
                                withAnimation(.spring(response: 0.25, dampingFraction: 0.85)) {
                                    store.setChangesViewMode(newMode)
                                }
                            }
                        ),
                        label: { $0.title(in: lang) },
                        icon: { $0.icon }
                    )
                    .fixedSize()
                }

                cardDivider

                // Show Global Overview Row
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("显示「全局总览」", "Show Overview"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text(lang.t("在侧边栏顶部显示全局总览入口", "Show the Overview entry at the top of the sidebar"))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    Toggle(
                        "",
                        isOn: Binding(
                            get: { store.settings.showGlobalOverview },
                            set: { store.setShowGlobalOverview($0) }
                        )
                    )
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .tint(Color(hex: 0x4A8EF7))
                }

                cardDivider

                // Show Global Statistics Row
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("显示「数据统计」", "Show Statistics"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text(lang.t("在侧边栏顶部显示跨仓库数据统计入口", "Show the cross-repo Statistics entry at the top of the sidebar"))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    Toggle(
                        "",
                        isOn: Binding(
                            get: { store.settings.showGlobalStats },
                            set: { store.setShowGlobalStats($0) }
                        )
                    )
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .tint(Color(hex: 0x4A8EF7))
                }

                cardDivider

                // Show Repository Tab Bar Row
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("显示顶部仓库标签栏", "Show Repository Tab Bar"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text(lang.t("在窗口顶部显示已打开的仓库标签与快速切换入口", "Show open repository tabs and quick switch pill at the top of the window"))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    Toggle(
                        "",
                        isOn: Binding(
                            get: { store.settings.showRepoTabBar },
                            set: { store.setShowRepoTabBar($0) }
                        )
                    )
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .tint(Color(hex: 0x4A8EF7))
                }

                cardDivider

                // Auto Refresh Row
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("自动监听本地文件改动", "Auto-watch Local Changes"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text(lang.t("通过 FSEvents 实时刷新工作区状态", "Refresh workspace status via FSEvents"))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    Toggle("", isOn: $bindableStore.settings.autoRefreshEnabled)
                        .labelsHidden()
                        .toggleStyle(.switch)
                        .tint(Color(hex: 0x4A8EF7))
                        .onChange(of: store.settings.autoRefreshEnabled) { _, _ in
                            store.saveSettings()
                        }
                }

                cardDivider

                Toggle(isOn: $bindableStore.settings.confirmFilteredCommit) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("提交包含被筛选隐藏的文件时确认", "Confirm commits with filtered-out files"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                        Text(lang.t("关闭后仍会显示被筛选隐藏的待提交文件数量。", "The hidden file count stays visible even when confirmation is off."))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .toggleStyle(.switch)
                .tint(Color(hex: 0x4A8EF7))
                .onChange(of: store.settings.confirmFilteredCommit) { _, _ in
                    store.saveSettings()
                }

                cardDivider

                Toggle(isOn: $bindableStore.settings.confirmPreCommitRisks) {
                    VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                        Text(lang.t("提交前检查潜在风险", "Check risks before committing"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                        Text(lang.t("检查超大文件（≥10 MB）、CRLF 换行、跨平台不兼容文件名与分离 HEAD 状态。",
                                    "Warns about large files (≥10 MB), CRLF line endings, incompatible filenames, and detached HEAD."))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .toggleStyle(.switch)
                .tint(Color(hex: 0x4A8EF7))
                .onChange(of: store.settings.confirmPreCommitRisks) { _, _ in
                    store.saveSettings()
                }
            }
            .glassCard(cornerRadius: 18, padding: 16)

            MergeDisplaySettings(options: $bindableStore.settings.mergeDisplay)
                .onChange(of: store.settings.mergeDisplay) { _, _ in store.saveSettings() }

            // Card 2: Git Environment
            VStack(alignment: .leading, spacing: metrics.row(14)) {
                SettingsCardHeader(
                    title: lang.t("Git 环境", "Git Environment"),
                    icon: "terminal.fill",
                    tint: Color(hex: 0x39B87A)
                )

                HStack(spacing: 12) {
                    Text(lang.t("Git 路径", "Git Path"))
                        .font(.system(size: metrics.body(12.5), weight: .medium))
                        .foregroundStyle(.secondary)
                    Spacer()
                    if gitPathText.isEmpty {
                        StatusBadgePill(
                            text: lang.t("未检测到", "Not detected"),
                            icon: "exclamationmark.triangle.fill",
                            tint: Color(hex: 0xF59E0B)
                        )
                    } else {
                        Text(gitPathText)
                            .font(.system(size: metrics.detail(11.5), design: .monospaced))
                            .foregroundStyle(.primary)
                            .textSelection(.enabled)
                            .padding(.horizontal, 10)
                            .padding(.vertical, 4)
                            .background(GitXTheme.subtleFill(scheme: scheme), in: Capsule(style: .continuous))
                    }
                }

                cardDivider

                HStack(spacing: 12) {
                    Text(lang.t("Git 版本", "Git Version"))
                        .font(.system(size: metrics.body(12.5), weight: .medium))
                        .foregroundStyle(.secondary)
                    Spacer()
                    Text(gitVersionText.isEmpty ? lang.t("检测中...", "Detecting...") : gitVersionText)
                        .font(.system(size: metrics.detail(11.5), design: .monospaced))
                        .foregroundStyle(.primary)
                        .textSelection(.enabled)
                        .padding(.horizontal, 10)
                        .padding(.vertical, 4)
                        .background(GitXTheme.subtleFill(scheme: scheme), in: Capsule(style: .continuous))
                }
            }
            .glassCard(cornerRadius: 18, padding: 16)

            // Card 3: Software Updates
            softwareUpdatesCard
        }
    }

    private var softwareUpdatesCard: some View {
        let updater = store.updater
        let isChecking: Bool = {
            if case .checking = updater.phase { return true }
            return false
        }()

        return VStack(alignment: .leading, spacing: metrics.section(14)) {
            SettingsCardHeader(
                title: lang.t("软件更新", "Software Updates"),
                icon: "arrow.down.circle.fill",
                tint: Color(hex: 0xF06A4E)
            )

            // Version & Check Row
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: metrics.detailGap(4)) {
                    HStack(spacing: 8) {
                        Text(lang.t("当前版本", "Current Version"))
                            .font(.system(size: metrics.body(13), weight: .medium))
                            .foregroundStyle(.primary)
                        Text("v\(updater.currentVersionString)")
                            .font(.system(size: metrics.detail(11.5), weight: .semibold, design: .monospaced))
                            .foregroundStyle(.primary)
                            .padding(.horizontal, 8)
                            .padding(.vertical, 2)
                            .background(GitXTheme.subtleFill(scheme: scheme), in: Capsule(style: .continuous))
                    }

                    updateStatusBadge
                }

                Spacer(minLength: 8)

                if let available = updater.availableUpdate {
                    Button {
                        store.bringPrimaryWindowToFront()
                        updater.showUpdateSheet = true
                    } label: {
                        Label(
                            lang.t("查看更新 v\(available.version.normalizedString)", "View v\(available.version.normalizedString)"),
                            systemImage: "sparkles"
                        )
                    }
                    .buttonStyle(GlassPrimaryButtonStyle(accentIndex: 0, size: .regular))
                } else {
                    Button {
                        Task {
                            await store.checkForUpdates(manual: true, openSheet: false)
                        }
                    } label: {
                        HStack(spacing: 6) {
                            if isChecking {
                                ProgressView()
                                    .controlSize(.mini)
                            } else {
                                Image(systemName: "arrow.clockwise")
                                    .font(.system(size: 11, weight: .semibold))
                            }
                            Text(isChecking ? lang.t("检查中...", "Checking...") : lang.t("检查更新", "Check for Updates"))
                        }
                    }
                    .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                    .disabled(isChecking)
                }
            }

            cardDivider

            // Auto Check Toggle Row
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: metrics.detailGap(2)) {
                    Text(lang.t("启动时自动检查更新", "Check for Updates on Launch"))
                        .font(.system(size: metrics.body(13), weight: .medium))
                        .foregroundStyle(.primary)
                    Text(lang.t("通过 GitHub Releases API 静默检查新版本", "Silently check GitHub Releases for new versions"))
                        .font(.system(size: metrics.detail(11)))
                        .foregroundStyle(.secondary)
                }

                Spacer(minLength: 8)

                Toggle(
                    "",
                    isOn: Binding(
                        get: { store.settings.autoCheckUpdates },
                        set: { store.setAutoCheckUpdates($0) }
                    )
                )
                .labelsHidden()
                .toggleStyle(.switch)
                .tint(Color(hex: 0xF06A4E))
            }

            cardDivider

            HStack {
                Button {
                    updater.openReleasesPage()
                } label: {
                    HStack(spacing: 5) {
                        Image(systemName: "arrow.up.forward.square")
                            .font(.system(size: 11, weight: .semibold))
                        Text(lang.t("在 GitHub Releases 查看所有版本", "View All Releases on GitHub"))
                            .font(.system(size: 11.5, weight: .medium))
                    }
                    .foregroundStyle(Color(hex: 0x4A8EF7))
                }
                .buttonStyle(.plain)

                Spacer()

                if let lastChecked = updater.lastCheckedAt {
                    Text(lang.t("上次检查：\(DateDisplay.relativeString(from: lastChecked, language: lang))", "Last checked: \(DateDisplay.relativeString(from: lastChecked, language: lang))"))
                        .font(.system(size: metrics.detail(10.5)))
                        .foregroundStyle(.tertiary)
                }
            }
        }
        .glassCard(cornerRadius: 18, padding: 16)
    }

    @ViewBuilder
    private var updateStatusBadge: some View {
        switch store.updater.phase {
        case .checking:
            Text(lang.t("正在检查最新版本...", "Checking latest release..."))
                .font(.system(size: metrics.detail(11)))
                .foregroundStyle(.secondary)
        case .upToDate:
            StatusBadgePill(
                text: lang.t("已是最新版本", "Up to date"),
                icon: "checkmark.circle.fill",
                tint: Color(hex: 0x10B981)
            )
        case .available(let release):
            StatusBadgePill(
                text: lang.t("发现新版本 v\(release.version.normalizedString)", "Update available: v\(release.version.normalizedString)"),
                icon: "sparkles",
                tint: Color(hex: 0xF06A4E)
            )
        case .downloading, .verifying, .staging, .installing:
            StatusBadgePill(
                text: lang.t("正在更新中...", "Updating..."),
                icon: "arrow.down.circle.fill",
                tint: Color(hex: 0x4A8EF7)
            )
        case .readyToInstall(let release, _, _, _, _):
            StatusBadgePill(
                text: lang.t("v\(release.version.normalizedString) 已下载就绪", "v\(release.version.normalizedString) ready to install"),
                icon: "checkmark.circle.fill",
                tint: Color(hex: 0x10B981)
            )
        case .failed(let message, _):
            StatusBadgePill(
                text: message,
                icon: "exclamationmark.triangle.fill",
                tint: Color(hex: 0xEF4444)
            )
            .lineLimit(1)
        case .idle:
            Text(lang.t("来源：github.com/zcnovice/GitX/releases", "Source: github.com/zcnovice/GitX/releases"))
                .font(.system(size: metrics.detail(11)))
                .foregroundStyle(.secondary)
        }
    }

    // MARK: - AI Assistant Tab

    private var aiContent: some View {
        @Bindable var bindableStore = store
        let aiTint = GitXTheme.accentColor(for: 5)
        let request = AIModelRequest(store.settings.aiConfig, refresh: modelRefresh)

        return VStack(alignment: .leading, spacing: metrics.section(14)) {
            // Card 1: AI Commit Message Generation
            VStack(alignment: .leading, spacing: metrics.row(14)) {
                HStack(spacing: 10) {
                    SettingsCardHeader(
                        title: lang.t("AI 自动生成提交信息", "AI Commit Message Generation"),
                        icon: "sparkles",
                        tint: aiTint
                    )
                    Spacer()
                    Toggle("", isOn: $bindableStore.settings.aiConfig.isEnabled)
                        .labelsHidden()
                        .toggleStyle(.switch)
                        .tint(aiTint)
                        .onChange(of: store.settings.aiConfig.isEnabled) { _, _ in
                            store.saveSettings()
                        }
                }

                AIProfileRow()

                // Service Preset Row
                HStack(spacing: 12) {
                    Text(lang.t("服务预设", "Provider Preset"))
                        .font(.system(size: metrics.body(12.5), weight: .medium))
                        .foregroundStyle(.secondary)
                    Spacer()
                    GlassPillSegmentedControl(
                        options: AIProviderPreset.allCases,
                        selection: Binding(
                            get: { store.settings.aiConfig.preset },
                            set: { newPreset in
                                withAnimation(.spring(response: 0.25, dampingFraction: 0.85)) {
                                    guard store.settings.aiConfig.preset != newPreset else { return }
                                    store.settings.aiConfig.preset = newPreset
                                    store.settings.aiConfig.editBaseURL(newPreset == .custom ? "" : newPreset.defaultBaseURL)
                                    store.saveSettings()
                                }
                            }
                        ),
                        label: { presetShortLabel($0) }
                    )
                    .fixedSize()
                }

                cardDivider

                // Styled Input Fields
                VStack(spacing: metrics.row(10)) {
                    SettingsInputRow(label: "Base URL") {
                        TextField("http://localhost:11434/v1", text: Binding(
                            get: { store.settings.aiConfig.baseURL },
                            set: { store.settings.aiConfig.editBaseURL($0); store.saveSettings() }
                        ))
                            .textFieldStyle(.plain)
                            .font(.system(size: metrics.body(12), design: .monospaced))
                    }

                    SettingsInputRow(label: "API Key") {
                        SecureField(
                            lang.t("Ollama 本地可留空", "Optional for local Ollama"),
                            text: Binding(
                                get: { store.settings.aiConfig.apiKey },
                                set: { store.settings.aiConfig.editAPIKey($0); store.saveSettings() }
                            )
                        )
                        .textFieldStyle(.plain)
                        .font(.system(size: metrics.body(12), design: .monospaced))
                    }

                    AIModelRow(selection: Binding(
                        get: { store.settings.aiConfig.model },
                        set: { store.settings.aiConfig.model = $0; store.saveSettings() }
                    ), list: modelList) {
                        modelRefresh += 1
                    }
                }

                if let error = modelList.error {
                    aiErrorDetails(error)
                }

                cardDivider

                // Test Connection Row
                HStack(spacing: 10) {
                    Button {
                        Task { await testAIConnection() }
                    } label: {
                        HStack(spacing: 6) {
                            if isTestingAI {
                                ProgressView()
                                    .controlSize(.mini)
                                    .colorInvert()
                                    .brightness(1)
                            } else {
                                Image(systemName: "bolt.fill")
                                    .font(.system(size: 10.5, weight: .bold))
                            }
                            Text(isTestingAI ? lang.t("测试中...", "Testing...") : lang.t("测试连接", "Test Connection"))
                        }
                    }
                    .buttonStyle(GlassPrimaryButtonStyle(accentIndex: 5, size: .regular))
                    .disabled(isTestingAI || store.settings.aiConfig.model.isEmpty || store.settings.aiConfig.validEndpoint == nil)

                    if testSucceeded, let testResultText {
                        StatusBadgePill(
                            text: testResultText,
                            icon: "checkmark.circle.fill",
                            tint: Color(hex: 0x10B981)
                        )
                    }

                    Spacer()
                }

                if !testSucceeded, let testResultText {
                    aiErrorDetails(testResultText)
                }
            }
            .glassCard(cornerRadius: 18, padding: 16)

            // Card 2: System Prompt
            VStack(alignment: .leading, spacing: metrics.row(12)) {
                HStack(spacing: 10) {
                    Text(lang.t("提交信息语言", "Commit language"))
                        .font(.system(size: metrics.body(13), weight: .medium))
                    Spacer(minLength: 8)
                    languagePicker(
                        automatic: lang.t("跟随界面", "Match app"),
                        selection: store.settings.aiCommitLanguage,
                        onChange: { store.setAICommitLanguage($0) }
                    )
                }

                cardDivider

                HStack(spacing: 10) {
                    SettingsCardHeader(
                        title: lang.t("系统提示词", "System Prompt"),
                        icon: "text.alignleft",
                        tint: aiTint
                    )
                    Spacer()
                    Button {
                        store.settings.resetCommitPrompt()
                        store.saveSettings()
                    } label: {
                        Label(lang.t("恢复默认", "Reset Default"), systemImage: "arrow.counterclockwise")
                    }
                    .buttonStyle(GlassSecondaryButtonStyle(size: .compact))
                }

                TextEditor(text: $bindableStore.settings.aiConfig.systemPrompt)
                    .font(.system(size: metrics.body(11.5), design: .monospaced))
                    .scrollContentBackground(.hidden)
                    .frame(height: 132)
                    .padding(10)
                    .glassFieldSurface()
                    .onChange(of: store.settings.aiConfig.systemPrompt) { _, _ in
                        store.saveSettings()
                    }
            }
            .glassCard(cornerRadius: 18, padding: 16)

            // Card 3: Privacy & File Exclusions (P0-A-04 / G02)
            VStack(alignment: .leading, spacing: metrics.row(12)) {
                HStack(spacing: 10) {
                    SettingsCardHeader(
                        title: lang.t("隐私与发送范围控制", "Privacy & File Exclusions"),
                        icon: "shield.lefthalf.filled",
                        tint: aiTint
                    )
                    Spacer()
                }

                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(lang.t("发送给 AI 前核对范围与内容", "Review scope and content before sending"))
                            .font(.system(size: metrics.body(12.5), weight: .medium))
                        Text(lang.t("每次请求前确认目标服务、待发文件与实际 Diff。关闭后隐私排除规则仍会生效。", "Confirm target service, files, and diff before each request. Privacy exclusions always stay active."))
                            .font(.system(size: metrics.detail(11)))
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                    Toggle("", isOn: $bindableStore.settings.confirmAISendPreview)
                        .labelsHidden()
                        .toggleStyle(.switch)
                        .tint(aiTint)
                        .onChange(of: store.settings.confirmAISendPreview) { _, _ in
                            store.saveSettings()
                        }
                }

                cardDivider

                HStack(spacing: 6) {
                    Text(lang.t("自动读取仓库规则：", "Auto-detected repo files:"))
                        .font(.system(size: metrics.detail(11)))
                        .foregroundStyle(.secondary)
                    ForEach(AIPrivacyRuleEngine.supportedIgnoreFileNames, id: \.self) { name in
                        Text(verbatim: name)
                            .font(.system(size: 10.5, weight: .medium, design: .monospaced))
                            .foregroundStyle(aiTint)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(aiTint.opacity(0.12), in: Capsule())
                    }
                    Spacer()
                }

                HStack(spacing: 8) {
                    Text(lang.t("全局额外排除规则", "Global Extra Exclusion Rules"))
                        .font(.system(size: metrics.body(12.5), weight: .medium))
                    Spacer()
                    Button {
                        store.settings.aiExcludePatterns = AIPrivacyPreset.appendCommonSensitivePatterns(to: store.settings.aiExcludePatterns)
                        store.saveSettings()
                    } label: {
                        Label(lang.t("填入常用敏感规则", "Add Common Patterns"), systemImage: "plus.circle")
                    }
                    .buttonStyle(GlassSecondaryButtonStyle(size: .compact))

                    if !store.settings.aiExcludePatterns.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                        Button(lang.t("清空", "Clear")) {
                            store.settings.aiExcludePatterns = ""
                            store.saveSettings()
                        }
                        .buttonStyle(GlassSecondaryButtonStyle(size: .compact))
                    }
                }

                TextEditor(text: $bindableStore.settings.aiExcludePatterns)
                    .font(.system(size: metrics.body(11.5), design: .monospaced))
                    .scrollContentBackground(.hidden)
                    .frame(height: 100)
                    .padding(10)
                    .glassFieldSurface()
                    .onChange(of: store.settings.aiExcludePatterns) { _, _ in
                        store.saveSettings()
                    }

                Text(lang.t(
                    "每行一条 gitignore 风格规则（如 .env、*.key、secrets/）。优先级：全局规则 < 仓库忽略文件 < 仓库专属规则。路径过滤无法识别普通源码中的密钥内容。",
                    "One gitignore-style pattern per line (e.g. .env, *.key, secrets/). Priority: global < repo ignore files < repo rules. Path filtering cannot detect secrets inside source code."
                ))
                .font(.system(size: metrics.detail(10.5)))
                .foregroundStyle(.secondary)
            }
            .glassCard(cornerRadius: 18, padding: 16)
        }
        .task(id: request) {
            await modelList.load(request)
        }
    }

    // MARK: - Helpers

    private func aiErrorDetails(_ message: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: "exclamationmark.triangle.fill")
                .accessibilityHidden(true)
            Text(verbatim: message)
                .fixedSize(horizontal: false, vertical: true)
                .textSelection(.enabled)
        }
        .font(.system(size: 12, weight: .medium))
        .foregroundStyle(Color(hex: 0xEF4444))
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(10)
        .background(Color(hex: 0xEF4444).opacity(0.13), in: RoundedRectangle(cornerRadius: 10))
    }

    private var cardDivider: some View {
        Rectangle()
            .fill(GitXTheme.cardBorder(scheme: scheme))
            .frame(height: 1)
    }

    private func themeIcon(for mode: AppThemeMode) -> String {
        switch mode {
        case .light: return "sun.max.fill"
        case .dark: return "moon.fill"
        case .system: return "circle.lefthalf.filled"
        }
    }

    private func presetShortLabel(_ preset: AIProviderPreset) -> String {
        switch preset {
        case .ollama: return "Ollama"
        case .openai: return "OpenAI"
        case .deepseek: return "DeepSeek"
        case .custom: return lang.t("自定义", "Custom")
        }
    }

    private func testAIConnection() async {
        let config = store.settings.aiConfig
        isTestingAI = true
        testResultText = nil
        testSucceeded = false
        defer { isTestingAI = false }
        do {
            let reply = try await AICommitService.testConnection(
                config: config,
                language: store.settings.language
            )
            guard config == store.settings.aiConfig else { return }
            testSucceeded = true
            testResultText = lang.t("连接成功：\(reply.prefix(40))", "Connected: \(reply.prefix(40))")
        } catch {
            guard config == store.settings.aiConfig else { return }
            testSucceeded = false
            testResultText = lang.t("失败：\(error.localizedDescription)", "Failed: \(error.localizedDescription)")
        }
    }
}

// MARK: - Reusable Theme Components

private struct SettingsCardHeader: View {
    @Environment(\.interfaceLayout) private var metrics
    let title: String
    let icon: String
    let tint: Color
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        HStack(spacing: 9) {
            ZStack {
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(tint.opacity(scheme == .dark ? 0.22 : 0.13))
                    .frame(width: 24, height: 24)
                Image(systemName: icon)
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(tint)
            }
            Text(title)
                .font(.system(size: metrics.title(13.5), weight: .bold, design: .rounded))
                .foregroundStyle(.primary)
        }
    }
}

private struct SettingsInputRow<Field: View>: View {
    @Environment(\.interfaceLayout) private var metrics
    let label: String
    @ViewBuilder let field: Field
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        HStack(spacing: 12) {
            Text(label)
                .font(.system(size: metrics.body(12), weight: .medium))
                .foregroundStyle(.secondary)
                .frame(width: 82, alignment: .leading)

            field
                .padding(.horizontal, 10)
                .padding(.vertical, 7)
                .glassFieldSurface()
        }
    }
}

// MARK: - Transparent Titlebar & Live Appearance Sync

@MainActor
private final class SettingsWindowAccessorNSView: NSView {
    var onWindowReady: ((NSWindow) -> Void)?
    var onFullScreenChanged: ((Bool) -> Void)?
    weak var lastConfiguredWindow: NSWindow?
    var lastThemeMode: AppThemeMode?
    private var observers: [NSObjectProtocol] = []
    private weak var observedWindow: NSWindow?

    override func viewWillMove(toWindow newWindow: NSWindow?) {
        if newWindow == nil {
            removeObservers()
            lastConfiguredWindow = nil
        }
        super.viewWillMove(toWindow: newWindow)
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        if let window {
            onWindowReady?(window)
            installObservers(for: window)
        } else {
            removeObservers()
            lastConfiguredWindow = nil
        }
    }

    func installObservers(for window: NSWindow) {
        if observedWindow === window && !observers.isEmpty { return }
        removeObservers()
        observedWindow = window

        let center = NotificationCenter.default
        let enterNames: [NSNotification.Name] = [
            NSWindow.willEnterFullScreenNotification,
            NSWindow.didEnterFullScreenNotification
        ]
        let exitNames: [NSNotification.Name] = [
            NSWindow.willExitFullScreenNotification,
            NSWindow.didExitFullScreenNotification
        ]

        for name in enterNames {
            let token = center.addObserver(forName: name, object: window, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.onFullScreenChanged?(true)
                }
            }
            observers.append(token)
        }
        for name in exitNames {
            let token = center.addObserver(forName: name, object: window, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.onFullScreenChanged?(false)
                }
            }
            observers.append(token)
        }
    }

    func removeObservers() {
        let center = NotificationCenter.default
        for token in observers {
            center.removeObserver(token)
        }
        observers.removeAll()
        observedWindow = nil
    }
}

private struct SettingsWindowConfigurator: NSViewRepresentable {
    let themeMode: AppThemeMode
    @Binding var isFullScreen: Bool

    func makeNSView(context: Context) -> SettingsWindowAccessorNSView {
        let view = SettingsWindowAccessorNSView()
        let binding = $isFullScreen
        view.onWindowReady = { [weak view] window in
            configure(window)
            view?.lastConfiguredWindow = window
            view?.lastThemeMode = themeMode
            let fullScreen = window.styleMask.contains(.fullScreen)
            if binding.wrappedValue != fullScreen {
                binding.wrappedValue = fullScreen
            }
        }
        view.onFullScreenChanged = { fullScreen in
            if binding.wrappedValue != fullScreen {
                binding.wrappedValue = fullScreen
            }
        }
        DispatchQueue.main.async {
            if let window = view.window {
                configure(window)
                view.lastConfiguredWindow = window
                view.lastThemeMode = themeMode
                view.installObservers(for: window)
                let fullScreen = window.styleMask.contains(.fullScreen)
                if binding.wrappedValue != fullScreen {
                    binding.wrappedValue = fullScreen
                }
            }
        }
        return view
    }

    func updateNSView(_ nsView: SettingsWindowAccessorNSView, context: Context) {
        let binding = $isFullScreen
        nsView.onWindowReady = { [weak nsView] window in
            configure(window)
            nsView?.lastConfiguredWindow = window
            nsView?.lastThemeMode = themeMode
            let fullScreen = window.styleMask.contains(.fullScreen)
            if binding.wrappedValue != fullScreen {
                binding.wrappedValue = fullScreen
            }
        }
        nsView.onFullScreenChanged = { fullScreen in
            if binding.wrappedValue != fullScreen {
                binding.wrappedValue = fullScreen
            }
        }
        if let window = nsView.window,
           nsView.lastConfiguredWindow !== window || nsView.lastThemeMode != themeMode {
            configure(window)
            nsView.lastConfiguredWindow = window
            nsView.lastThemeMode = themeMode
            nsView.installObservers(for: window)
            let fullScreen = window.styleMask.contains(.fullScreen)
            if binding.wrappedValue != fullScreen {
                binding.wrappedValue = fullScreen
            }
        }
    }

    static func dismantleNSView(_ nsView: SettingsWindowAccessorNSView, coordinator: ()) {
        nsView.removeObservers()
    }

    private func configure(_ window: NSWindow) {
        if !window.styleMask.contains(.resizable) {
            window.styleMask.insert(.resizable)
        }
        if !window.collectionBehavior.contains(.fullScreenPrimary) {
            window.collectionBehavior.insert(.fullScreenPrimary)
        }
        if !window.titlebarAppearsTransparent {
            window.titlebarAppearsTransparent = true
        }
        if window.titleVisibility != .hidden {
            window.titleVisibility = .hidden
        }
        if window.titlebarSeparatorStyle != .none {
            window.titlebarSeparatorStyle = .none
        }
        if window.isMovableByWindowBackground {
            window.isMovableByWindowBackground = false
        }

        let targetAppearanceName: NSAppearance.Name?
        switch themeMode {
        case .system:
            targetAppearanceName = nil
        case .light:
            targetAppearanceName = .aqua
        case .dark:
            targetAppearanceName = .darkAqua
        }
        if window.appearance?.name != targetAppearanceName {
            window.appearance = targetAppearanceName.flatMap(NSAppearance.init(named:))
        }
    }
}
