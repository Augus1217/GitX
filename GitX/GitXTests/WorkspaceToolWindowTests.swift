import AppKit
import Foundation
import Testing
@testable import GitX

@MainActor
struct WorkspaceToolWindowTests {
    private func makeStore() -> (store: AppStore, root: URL) {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let store = AppStore(persistence: RepoStorePersistence(baseDirectory: root))
        return (store, root)
    }

    @Test func sessionTitlesSizesAndDeduplicationRules() {
        let repoA = UUID()
        let repoB = UUID()

        let compareReq = CompareRequest(
            base: .head(branchName: "main"),
            target: .workingTree(),
            mode: .twoDot
        )
        let compare1 = WorkspaceToolWindowSession(repositoryId: repoA, kind: .compare(compareReq))
        let compare2 = WorkspaceToolWindowSession(repositoryId: repoA, kind: .compare(compareReq))
        #expect(!compare1.matchesExisting(compare2))
        #expect(compare1.minSize == CGSize(width: 920, height: 580))
        #expect(compare1.defaultSize == CGSize(width: 1180, height: 740))
        #expect(compare1.windowTitle(repositoryName: "GitX", language: .zhHans) == "版本对比 — GitX")
        #expect(compare1.windowTitle(repositoryName: "GitX", language: .en) == "Compare Revisions — GitX")

        let inspector1 = WorkspaceToolWindowSession(
            repositoryId: repoA,
            kind: .fileInspector(FileInspectorRequest(mode: .history, filePath: "Sources/Foo.swift", initialRevision: "abc"))
        )
        let inspectorSame = WorkspaceToolWindowSession(
            repositoryId: repoA,
            kind: .fileInspector(FileInspectorRequest(mode: .history, filePath: "Sources/Foo.swift", initialRevision: "abc"))
        )
        let inspectorDiffMode = WorkspaceToolWindowSession(
            repositoryId: repoA,
            kind: .fileInspector(FileInspectorRequest(mode: .blame, filePath: "Sources/Foo.swift", initialRevision: "abc"))
        )
        let inspectorDiffPath = WorkspaceToolWindowSession(
            repositoryId: repoA,
            kind: .fileInspector(FileInspectorRequest(mode: .history, filePath: "Sources/Bar.swift", initialRevision: "abc"))
        )
        let inspectorDiffRev = WorkspaceToolWindowSession(
            repositoryId: repoA,
            kind: .fileInspector(FileInspectorRequest(mode: .history, filePath: "Sources/Foo.swift", initialRevision: "def"))
        )
        let inspectorOtherRepo = WorkspaceToolWindowSession(
            repositoryId: repoB,
            kind: .fileInspector(FileInspectorRequest(mode: .history, filePath: "Sources/Foo.swift", initialRevision: "abc"))
        )
        #expect(inspector1.matchesExisting(inspectorSame))
        #expect(!inspector1.matchesExisting(inspectorDiffMode))
        #expect(!inspector1.matchesExisting(inspectorDiffPath))
        #expect(!inspector1.matchesExisting(inspectorDiffRev))
        #expect(!inspector1.matchesExisting(inspectorOtherRepo))
        #expect(inspector1.minSize == CGSize(width: 880, height: 560))
        #expect(inspector1.defaultSize == CGSize(width: 1120, height: 700))
        #expect(inspector1.windowTitle(repositoryName: "GitX", language: .en) == "Foo.swift — GitX")

        let reflogA1 = WorkspaceToolWindowSession(repositoryId: repoA, kind: .reflog)
        let reflogA2 = WorkspaceToolWindowSession(repositoryId: repoA, kind: .reflog)
        let reflogB = WorkspaceToolWindowSession(repositoryId: repoB, kind: .reflog)
        #expect(reflogA1.matchesExisting(reflogA2))
        #expect(!reflogA1.matchesExisting(reflogB))
        #expect(reflogA1.minSize == CGSize(width: 860, height: 540))
        #expect(reflogA1.defaultSize == CGSize(width: 1140, height: 720))

        let rebaseA1 = WorkspaceToolWindowSession(
            repositoryId: repoA,
            kind: .interactiveRebase(InteractiveRebaseRequest(baseRef: "main", baseDisplayName: "main"))
        )
        let rebaseA2 = WorkspaceToolWindowSession(
            repositoryId: repoA,
            kind: .interactiveRebase(InteractiveRebaseRequest(baseRef: "develop", baseDisplayName: "develop"))
        )
        let rebaseB = WorkspaceToolWindowSession(
            repositoryId: repoB,
            kind: .interactiveRebase(InteractiveRebaseRequest(baseRef: "main", baseDisplayName: "main"))
        )
        #expect(rebaseA1.matchesExisting(rebaseA2))
        #expect(!rebaseA1.matchesExisting(rebaseB))
        #expect(!rebaseA1.matchesExisting(reflogA1))
        #expect(rebaseA1.minSize == CGSize(width: 740, height: 520))
        #expect(rebaseA1.defaultSize == CGSize(width: 920, height: 660))
    }

    @Test func appStoreOpensReusesAndCleansUpToolWindows() {
        let (store, root) = makeStore()
        defer { try? FileManager.default.removeItem(at: root) }

        let repoA = SavedRepository(name: "RepoA", path: root.appendingPathComponent("a").path)
        let repoB = SavedRepository(name: "RepoB", path: root.appendingPathComponent("b").path)
        store.repositories = [repoA, repoB]

        // Multiple compare windows for the same repo are independent.
        let compareKind = WorkspaceToolWindowKind.compare(
            CompareRequest(base: .head(branchName: "main"), target: .workingTree(), mode: .twoDot)
        )
        let c1 = store.openToolWindow(for: repoA.id, kind: compareKind)
        let c2 = store.openToolWindow(for: repoA.id, kind: compareKind)
        #expect(c1.id != c2.id)
        #expect(!c1.reusedExisting)
        #expect(!c2.reusedExisting)

        // Identical fileInspector reuses existing session when window is registered.
        let inspectKind = WorkspaceToolWindowKind.fileInspector(
            FileInspectorRequest(mode: .blame, filePath: "README.md", initialRevision: nil)
        )
        let i1 = store.openToolWindow(for: repoA.id, kind: inspectKind)
        let mockWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 900, height: 600),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        store.registerToolWindow(mockWindow, for: i1.id)
        let i2 = store.openToolWindow(for: repoA.id, kind: inspectKind)
        #expect(i2.id == i1.id)
        #expect(i2.reusedExisting)

        // Different mode/path opens a separate session.
        let i3 = store.openToolWindow(
            for: repoA.id,
            kind: .fileInspector(FileInspectorRequest(mode: .history, filePath: "README.md", initialRevision: nil))
        )
        #expect(i3.id != i1.id)
        #expect(!i3.reusedExisting)

        // Reflog & rebase deduplicate per repository and remain independent across repos.
        let rA1 = store.openToolWindow(for: repoA.id, kind: .reflog)
        let rA2 = store.openToolWindow(for: repoA.id, kind: .reflog)
        let rB = store.openToolWindow(for: repoB.id, kind: .reflog)
        #expect(rA1.id == rA2.id)
        #expect(rA1.id != rB.id)

        // Tool window keeps cached workspace alive even after secondary window closes.
        let secondaryId = store.openNewWindow(with: repoB.id)
        let cachedB = store.workspaceModel(for: repoB)
        store.unregisterSecondarySession(secondaryId)
        #expect(store.workspaceModel(for: repoB) === cachedB)

        // After closing the tool window for repoB, workspace cache is evicted cleanly.
        store.unregisterToolWindow(rB.id)
        #expect(store.toolWindowSession(for: rB.id) == nil)
        #expect(store.workspaceModel(for: repoB) !== cachedB)
    }

    @Test func configuratorsEnableResizableFullScreenAndAppearances() {
        let toolWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 1000, height: 700),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        WorkspaceToolWindowConfigurator.configureWindow(toolWindow, themeMode: .dark)
        #expect(toolWindow.styleMask.contains(.resizable))
        #expect(toolWindow.collectionBehavior.contains(.fullScreenPrimary))
        #expect(toolWindow.titlebarAppearsTransparent)
        #expect(toolWindow.titleVisibility == .hidden)
        #expect(toolWindow.appearance?.name == .darkAqua)

        WorkspaceToolWindowConfigurator.configureWindow(toolWindow, themeMode: .light)
        #expect(toolWindow.appearance?.name == .aqua)

        WorkspaceToolWindowConfigurator.configureWindow(toolWindow, themeMode: .system)
        #expect(toolWindow.appearance == nil)

        let sheetWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 480, height: 320),
            styleMask: [.titled],
            backing: .buffered,
            defer: false
        )
        #expect(!sheetWindow.styleMask.contains(.resizable))
        ResizableSheetWindowConfigurator.configureSheetWindow(sheetWindow)
        #expect(sheetWindow.styleMask.contains(.resizable))
    }
}
