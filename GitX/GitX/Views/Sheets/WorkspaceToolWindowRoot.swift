import AppKit
import SwiftUI

private struct IsPresentedInToolWindowKey: EnvironmentKey {
    static let defaultValue: Bool = false
}

private struct IsToolWindowFullScreenKey: EnvironmentKey {
    static let defaultValue: Bool = false
}

extension EnvironmentValues {
    var isPresentedInToolWindow: Bool {
        get { self[IsPresentedInToolWindowKey.self] }
        set { self[IsPresentedInToolWindowKey.self] = newValue }
    }

    var isToolWindowFullScreen: Bool {
        get { self[IsToolWindowFullScreenKey.self] }
        set { self[IsToolWindowFullScreenKey.self] = newValue }
    }
}

struct WorkspaceToolWindowRoot: View {
    let windowId: UUID
    @Environment(AppStore.self) private var store
    @Environment(\.colorScheme) private var scheme
    @Environment(\.appLanguage) private var lang
    @Environment(\.dismiss) private var dismiss
    @State private var isFullScreen = false

    var body: some View {
        if let toolSession = store.toolWindowSession(for: windowId),
           let repo = store.repositories.first(where: { $0.id == toolSession.repositoryId }) {
            let model = store.workspaceModel(for: repo)
            let title = toolSession.windowTitle(repositoryName: repo.name, language: lang)

            ZStack {
                switch toolSession.kind {
                case .compare, .fileInspector:
                    AmbientCanvasBackground(accentIndex: model.effectiveAccentIndex)
                case .reflog, .interactiveRebase:
                    GitXTheme.canvasBackground(scheme: scheme)
                        .ignoresSafeArea()
                }

                VStack(spacing: 0) {
                    if !isFullScreen {
                        TitlebarDragZoomArea()
                            .frame(maxWidth: .infinity)
                            .frame(height: 28)
                    }

                    Group {
                        switch toolSession.kind {
                        case let .compare(request):
                            CompareRevisionsSheet(model: model, request: request)
                        case let .fileInspector(request):
                            FileInspectorSheet(model: model, request: request)
                        case .reflog:
                            ReflogSheet(model: model)
                        case let .interactiveRebase(request):
                            InteractiveRebaseSheet(model: model, request: request)
                        }
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
                .ignoresSafeArea(edges: .top)
            }
            .frame(
                minWidth: toolSession.minSize.width,
                idealWidth: toolSession.defaultSize.width,
                maxWidth: .infinity,
                minHeight: toolSession.minSize.height,
                idealHeight: toolSession.defaultSize.height,
                maxHeight: .infinity
            )
            .environment(\.isPresentedInToolWindow, true)
            .environment(\.isToolWindowFullScreen, isFullScreen)
            .navigationTitle(title)
            .background(
                WorkspaceToolWindowConfigurator(
                    windowId: windowId,
                    store: store,
                    themeMode: store.settings.themeMode,
                    isFullScreen: $isFullScreen
                )
            )
            .onDisappear {
                store.unregisterToolWindow(windowId)
            }
        } else {
            Color.clear
                .frame(width: 1, height: 1)
                .onAppear {
                    dismiss()
                }
        }
    }
}

@MainActor
struct WorkspaceToolWindowConfigurator: NSViewRepresentable {
    let windowId: UUID
    let store: AppStore
    let themeMode: AppThemeMode
    @Binding var isFullScreen: Bool

    static func configureWindow(_ window: NSWindow, themeMode: AppThemeMode) {
        window.styleMask.insert(.resizable)
        window.collectionBehavior.insert(.fullScreenPrimary)
        window.titlebarAppearsTransparent = true
        window.titleVisibility = .hidden
        window.titlebarSeparatorStyle = .none
        window.isMovableByWindowBackground = false

        switch themeMode {
        case .system:
            window.appearance = nil
        case .light:
            window.appearance = NSAppearance(named: .aqua)
        case .dark:
            window.appearance = NSAppearance(named: .darkAqua)
        }
    }

    func makeNSView(context: Context) -> ConfiguratorView {
        let view = ConfiguratorView()
        apply(to: view)
        return view
    }

    func updateNSView(_ nsView: ConfiguratorView, context: Context) {
        apply(to: nsView)
    }

    static func dismantleNSView(_ nsView: ConfiguratorView, coordinator: ()) {
        nsView.removeObservers()
    }

    private func apply(to view: ConfiguratorView) {
        let windowId = self.windowId
        let store = self.store
        let themeMode = self.themeMode
        let binding = $isFullScreen
        view.onWindowReady = { window in
            Self.configureWindow(window, themeMode: themeMode)
            store.registerToolWindow(window, for: windowId)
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
        if let window = view.window {
            Self.configureWindow(window, themeMode: themeMode)
            store.registerToolWindow(window, for: windowId)
            view.installObservers(for: window)
        }
    }

    @MainActor
    final class ConfiguratorView: NSView {
        var onWindowReady: ((NSWindow) -> Void)?
        var onFullScreenChanged: ((Bool) -> Void)?
        private var observers: [NSObjectProtocol] = []
        private weak var observedWindow: NSWindow?

        override func viewWillMove(toWindow newWindow: NSWindow?) {
            if newWindow == nil {
                removeObservers()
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
}

@MainActor
struct ResizableSheetWindowConfigurator: NSViewRepresentable {
    static func configureSheetWindow(_ window: NSWindow) {
        window.styleMask.insert(.resizable)
    }

    func makeNSView(context: Context) -> SheetAccessorView {
        let view = SheetAccessorView()
        DispatchQueue.main.async {
            if let window = view.window, window.isSheet || window.sheetParent != nil {
                Self.configureSheetWindow(window)
            }
        }
        return view
    }

    func updateNSView(_ nsView: SheetAccessorView, context: Context) {
        DispatchQueue.main.async {
            if let window = nsView.window, window.isSheet || window.sheetParent != nil {
                Self.configureSheetWindow(window)
            }
        }
    }

    @MainActor
    final class SheetAccessorView: NSView {
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let window, window.isSheet || window.sheetParent != nil {
                ResizableSheetWindowConfigurator.configureSheetWindow(window)
            }
        }
    }
}
