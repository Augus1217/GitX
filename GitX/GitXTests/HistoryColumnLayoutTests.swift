import Foundation
import Testing
@testable import GitX

@MainActor
struct HistoryColumnLayoutTests {
    private func makeCommit(hash: String, parents: [String] = [], subject: String = "commit") -> GitCommit {
        GitCommit(
            hash: hash,
            shortHash: String(hash.prefix(7)),
            parents: parents,
            authorName: "Tester",
            authorEmail: "tester@example.com",
            authorDate: Date(timeIntervalSince1970: 1_700_000_000),
            subject: subject,
            body: "",
            refs: []
        )
    }

    @Test func wideGraphLaneCountIsUncappedWhileDefaultColumnCapsAtEightLanes() {
        let parents = (1...12).map { String(format: "%040x", $0) }
        var commits: [GitCommit] = [
            makeCommit(hash: String(format: "%040x", 0), parents: parents, subject: "octopus merge")
        ]
        for (idx, hash) in parents.enumerated() {
            commits.append(makeCommit(hash: hash, parents: [], subject: "branch \(idx)"))
        }

        let rows = CommitGraphLayout.build(commits: commits)
        let lanes = HistoryTableColumnLayout.laneCount(for: rows)
        #expect(lanes >= 12)

        let contentWidth = HistoryTableColumnLayout.graphContentWidth(laneCount: lanes)
        let defaultWidth = HistoryTableColumnLayout.defaultGraphWidth(laneCount: lanes)
        #expect(defaultWidth == CGFloat(8) * HistoryTableColumnLayout.laneSpacing + 18)
        #expect(contentWidth > defaultWidth)

        let resolved = HistoryTableColumnLayout.resolve(
            cardWidth: 1200,
            isCompact: false,
            detailFontSize: 11,
            laneCount: lanes,
            preferences: HistoryTableColumnPreferences()
        )
        #expect(resolved.graph == defaultWidth)
        #expect(resolved.graphContentWidth == contentWidth)
        #expect(resolved.maxGraphScrollOffset == contentWidth - defaultWidth)
        #expect(resolved.maxGraphScrollOffset > 0)
    }

    @Test func resolvePreservesSavedWidthsAndProtectsDescriptionOnNarrowCards() {
        let prefs = HistoryTableColumnPreferences(graph: 320, commit: 120, author: 200, date: 140)
        let wide = HistoryTableColumnLayout.resolve(
            cardWidth: 1200,
            isCompact: false,
            detailFontSize: 11,
            laneCount: 16,
            preferences: prefs
        )
        #expect(wide.graph == 320)
        #expect(wide.commit == 120)
        #expect(wide.author == 200)
        #expect(wide.date == 140)
        #expect(wide.description == 1200 - HistoryTableColumnLayout.leadingPadding - HistoryTableColumnLayout.trailingPadding - wide.totalFixedWidth)

        let narrow = HistoryTableColumnLayout.resolve(
            cardWidth: 560,
            isCompact: true,
            detailFontSize: 11,
            laneCount: 16,
            preferences: prefs
        )
        let minDesc = HistoryTableColumnLayout.minDescriptionWidth(isCompact: true)
        #expect(narrow.description >= minDesc - 2)
        #expect(narrow.graph >= HistoryTableColumn.graph.minWidth)
        #expect(narrow.commit >= HistoryTableColumn.commit.minWidth)
        #expect(narrow.author >= HistoryTableColumn.author.minWidth)
        #expect(narrow.date >= HistoryTableColumn.date.minWidth)
        #expect(narrow.totalFixedWidth < wide.totalFixedWidth)

        // Widening again restores exact saved preferences without mutating them.
        let restored = HistoryTableColumnLayout.resolve(
            cardWidth: 1200,
            isCompact: false,
            detailFontSize: 11,
            laneCount: 16,
            preferences: prefs
        )
        #expect(restored == wide)
    }

    @Test func dragClampingRespectsDirectionBoundsAndDescriptionMinimum() {
        let cardWidth: CGFloat = 900
        let current = HistoryTableColumnLayout.resolve(
            cardWidth: cardWidth,
            isCompact: false,
            detailFontSize: 11,
            laneCount: 14,
            preferences: HistoryTableColumnPreferences(graph: 160, commit: 90, author: 120, date: 90)
        )

        // Graph divider sits on the right edge: positive delta widens.
        let widenedGraph = HistoryTableColumnLayout.clampedDraggedWidth(
            for: .graph,
            startWidth: current.graph,
            translationX: 80,
            current: current,
            cardWidth: cardWidth,
            isCompact: false
        )
        #expect(widenedGraph == 240)

        let narrowedGraph = HistoryTableColumnLayout.clampedDraggedWidth(
            for: .graph,
            startWidth: current.graph,
            translationX: -400,
            current: current,
            cardWidth: cardWidth,
            isCompact: false
        )
        #expect(narrowedGraph == HistoryTableColumn.graph.minWidth)

        // Right-side columns have dividers on the left edge: negative delta widens.
        let usable = cardWidth - HistoryTableColumnLayout.leadingPadding - HistoryTableColumnLayout.trailingPadding
        let minDesc = HistoryTableColumnLayout.minDescriptionWidth(isCompact: false)

        for column in [HistoryTableColumn.commit, .author, .date] {
            let start = current.width(for: column)
            let widened = HistoryTableColumnLayout.clampedDraggedWidth(
                for: column,
                startWidth: start,
                translationX: -30,
                current: current,
                cardWidth: cardWidth,
                isCompact: false
            )
            #expect(widened == start + 30)

            let narrowed = HistoryTableColumnLayout.clampedDraggedWidth(
                for: column,
                startWidth: start,
                translationX: 500,
                current: current,
                cardWidth: cardWidth,
                isCompact: false
            )
            #expect(narrowed == column.minWidth)

            let maxed = HistoryTableColumnLayout.clampedDraggedWidth(
                for: column,
                startWidth: start,
                translationX: -2000,
                current: current,
                cardWidth: cardWidth,
                isCompact: false
            )
            let otherFixed = current.totalFixedWidth - start
            #expect(maxed <= column.maxSavedWidth)
            #expect(usable - otherFixed - maxed >= minDesc)
        }

        // Graph also cannot exceed maxSavedWidth or squeeze Description below minDescriptionWidth.
        let maxedGraph = HistoryTableColumnLayout.clampedDraggedWidth(
            for: .graph,
            startWidth: current.graph,
            translationX: 2000,
            current: current,
            cardWidth: cardWidth,
            isCompact: false
        )
        let otherForGraph = current.totalFixedWidth - current.graph
        #expect(maxedGraph <= HistoryTableColumn.graph.maxSavedWidth)
        #expect(usable - otherForGraph - maxedGraph >= minDesc)
    }

    @Test func persistsColumnWidthsPerRepositoryAndDecodesLegacyLayouts() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let persistence = RepoStorePersistence(baseDirectory: root)
        let store = AppStore(persistence: persistence)
        let repo = SavedRepository(name: "WideGraph", path: root.path)
        let model = RepositoryWorkspaceModel(repository: repo, appStore: store)

        model.historyLayout = HistoryPaneLayout(
            focus: .firstOnly,
            graphFraction: 0.68,
            fileListWidth: 360,
            refDrawerWidth: 240,
            graphColumnWidth: 280,
            commitColumnWidth: 96,
            authorColumnWidth: 164,
            dateColumnWidth: 112
        )

        let reloaded = RepositoryWorkspaceModel(repository: repo, appStore: store)
        #expect(reloaded.historyLayout == model.historyLayout)
        #expect(store.loadHistoryLayout(for: UUID()) == HistoryPaneLayout())

        // Resetting one column leaves every other saved dimension untouched.
        reloaded.historyLayout.graphColumnWidth = nil
        let afterReset = store.loadHistoryLayout(for: repo.id)
        #expect(afterReset.graphColumnWidth == nil)
        #expect(afterReset.commitColumnWidth == 96)
        #expect(afterReset.authorColumnWidth == 164)
        #expect(afterReset.dateColumnWidth == 112)
        #expect(afterReset.focus == .firstOnly)
        #expect(afterReset.graphFraction == 0.68)
        #expect(afterReset.fileListWidth == 360)
        #expect(afterReset.refDrawerWidth == 240)

        // Legacy layout JSON without column width keys decodes cleanly.
        let legacyData = Data(#"{"focus":"both","graphFraction":0.6}"#.utf8)
        let legacy = try JSONDecoder().decode(HistoryPaneLayout.self, from: legacyData)
        #expect(legacy.graphColumnWidth == nil)
        #expect(legacy.commitColumnWidth == nil)
        #expect(legacy.authorColumnWidth == nil)
        #expect(legacy.dateColumnWidth == nil)
        #expect(legacy.graphFraction == 0.6)

        // Invalid/out-of-range values are sanitized on load.
        let id = UUID()
        persistence.saveHistoryLayout(
            HistoryPaneLayout(
                graphColumnWidth: -10,
                commitColumnWidth: 0,
                authorColumnWidth: 24,
                dateColumnWidth: 999
            ),
            for: id
        )
        let sanitized = persistence.loadHistoryLayout(for: id)
        #expect(sanitized.graphColumnWidth == nil)
        #expect(sanitized.commitColumnWidth == nil)
        #expect(sanitized.authorColumnWidth == HistoryTableColumn.author.minWidth)
        #expect(sanitized.dateColumnWidth == HistoryTableColumn.date.maxSavedWidth)

        #expect(HistoryTableColumnLayout.sanitizedSavedWidth(.nan, for: .graph) == nil)
        #expect(HistoryTableColumnLayout.sanitizedSavedWidth(.infinity, for: .commit) == nil)
        #expect(HistoryTableColumnLayout.sanitizedSavedWidth(1200, for: .graph) == HistoryTableColumn.graph.maxSavedWidth)
    }

    @Test func graphScrollStateRespectsDirectionAndClampsBounds() {
        let state = HistoryGraphScrollState()
        #expect(state.offset == 0)

        // Negative deltaX (scrolling right on macOS trackpad/wheel) increases offset.
        state.scroll(byDeltaX: -45, maxOffset: 120)
        #expect(state.offset == 45)

        // Clamp upper bound.
        state.scroll(byDeltaX: -200, maxOffset: 120)
        #expect(state.offset == 120)

        // Positive deltaX scrolls back toward left edge and clamps at 0.
        state.scroll(byDeltaX: 50, maxOffset: 120)
        #expect(state.offset == 70)

        // Widening the Graph column pulls offset back into the new range.
        state.clamp(maxOffset: 30)
        #expect(state.offset == 30)

        // When graph fits completely, offset snaps back to 0.
        state.scroll(byDeltaX: -20, maxOffset: 0)
        #expect(state.offset == 0)

        // Direct setOffset (scrollbar drag/click) also clamps cleanly.
        state.setOffset(250, maxOffset: 100)
        #expect(state.offset == 100)
        state.setOffset(-20, maxOffset: 100)
        #expect(state.offset == 0)
    }
}
