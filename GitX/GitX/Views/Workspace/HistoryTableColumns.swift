import AppKit
import SwiftUI

enum HistoryTableColumn: String, CaseIterable, Hashable, Sendable {
    case graph
    case commit
    case author
    case date

    var minWidth: CGFloat {
        switch self {
        case .graph: return 56
        case .commit: return 58
        case .author: return 64
        case .date: return 56
        }
    }

    var maxSavedWidth: CGFloat {
        switch self {
        case .graph: return 960
        case .commit: return 180
        case .author: return 320
        case .date: return 200
        }
    }

    func helpText(in lang: AppLanguage) -> String {
        switch self {
        case .graph:
            return lang.t("拖拽调整图表列宽，双击恢复默认", "Drag to resize Graph column, double-click to reset")
        case .commit:
            return lang.t("拖拽调整提交列宽，双击恢复默认", "Drag to resize Commit column, double-click to reset")
        case .author:
            return lang.t("拖拽调整作者列宽，双击恢复默认", "Drag to resize Author column, double-click to reset")
        case .date:
            return lang.t("拖拽调整时间列宽，双击恢复默认", "Drag to resize Date column, double-click to reset")
        }
    }
}

struct HistoryTableColumnPreferences: Equatable, Sendable {
    var graph: CGFloat?
    var commit: CGFloat?
    var author: CGFloat?
    var date: CGFloat?

    init(graph: CGFloat? = nil, commit: CGFloat? = nil, author: CGFloat? = nil, date: CGFloat? = nil) {
        self.graph = graph
        self.commit = commit
        self.author = author
        self.date = date
    }

    init(from layout: HistoryPaneLayout) {
        self.graph = layout.graphColumnWidth
        self.commit = layout.commitColumnWidth
        self.author = layout.authorColumnWidth
        self.date = layout.dateColumnWidth
    }

    func width(for column: HistoryTableColumn) -> CGFloat? {
        switch column {
        case .graph: return graph
        case .commit: return commit
        case .author: return author
        case .date: return date
        }
    }

    func setting(_ value: CGFloat?, for column: HistoryTableColumn) -> HistoryTableColumnPreferences {
        var copy = self
        switch column {
        case .graph: copy.graph = value
        case .commit: copy.commit = value
        case .author: copy.author = value
        case .date: copy.date = value
        }
        return copy
    }

    func applying(to layout: inout HistoryPaneLayout) {
        layout.graphColumnWidth = graph
        layout.commitColumnWidth = commit
        layout.authorColumnWidth = author
        layout.dateColumnWidth = date
    }
}

struct ResolvedHistoryColumnWidths: Equatable, Sendable {
    let graph: CGFloat
    let description: CGFloat
    let commit: CGFloat
    let author: CGFloat
    let date: CGFloat
    let graphContentWidth: CGFloat

    var maxGraphScrollOffset: CGFloat {
        max(0, graphContentWidth - graph)
    }

    var totalFixedWidth: CGFloat {
        graph + commit + author + date
    }

    func width(for column: HistoryTableColumn) -> CGFloat {
        switch column {
        case .graph: return graph
        case .commit: return commit
        case .author: return author
        case .date: return date
        }
    }
}

enum HistoryTableColumnLayout {
    static let laneSpacing: CGFloat = 14
    static let defaultAutoMaxLanes: Int = 8
    static let leadingPadding: CGFloat = 12
    static let trailingPadding: CGFloat = 14

    static func minDescriptionWidth(isCompact: Bool) -> CGFloat {
        isCompact ? 120 : 180
    }

    static func laneCount(for rows: [CommitGraphRow]) -> Int {
        max(2, rows.map(\.maxLaneCount).max() ?? 2)
    }

    static func graphContentWidth(laneCount: Int) -> CGFloat {
        max(HistoryTableColumn.graph.minWidth, CGFloat(max(2, laneCount)) * laneSpacing + 18)
    }

    static func defaultGraphWidth(laneCount: Int) -> CGFloat {
        max(HistoryTableColumn.graph.minWidth, CGFloat(min(defaultAutoMaxLanes, max(2, laneCount))) * laneSpacing + 18)
    }

    static func defaultCommitWidth(isCompact: Bool, detailFontSize: CGFloat) -> CGFloat {
        max(isCompact ? 72 : 84, (detailFontSize * 5.5 + 14).rounded(.up))
    }

    static func defaultAuthorWidth(isCompact: Bool) -> CGFloat {
        isCompact ? 92 : 118
    }

    static func defaultDateWidth(isCompact: Bool) -> CGFloat {
        isCompact ? 70 : 88
    }

    static func sanitizedSavedWidth(_ width: CGFloat?, for column: HistoryTableColumn) -> CGFloat? {
        guard let width, width.isFinite, width > 0 else { return nil }
        return min(column.maxSavedWidth, max(column.minWidth, width))
    }

    static func resolve(
        cardWidth: CGFloat,
        isCompact: Bool,
        detailFontSize: CGFloat,
        laneCount: Int,
        preferences: HistoryTableColumnPreferences
    ) -> ResolvedHistoryColumnWidths {
        let usableWidth = max(0, cardWidth - leadingPadding - trailingPadding)
        let contentWidth = graphContentWidth(laneCount: laneCount)

        let desiredGraph = sanitizedSavedWidth(preferences.graph, for: .graph)
            ?? defaultGraphWidth(laneCount: laneCount)
        let desiredCommit = sanitizedSavedWidth(preferences.commit, for: .commit)
            ?? defaultCommitWidth(isCompact: isCompact, detailFontSize: detailFontSize)
        let desiredAuthor = sanitizedSavedWidth(preferences.author, for: .author)
            ?? defaultAuthorWidth(isCompact: isCompact)
        let desiredDate = sanitizedSavedWidth(preferences.date, for: .date)
            ?? defaultDateWidth(isCompact: isCompact)

        let minDesc = minDescriptionWidth(isCompact: isCompact)
        let maxFixedSum = max(0, usableWidth - minDesc)
        let desiredSum = desiredGraph + desiredCommit + desiredAuthor + desiredDate

        let resolvedGraph: CGFloat
        let resolvedCommit: CGFloat
        let resolvedAuthor: CGFloat
        let resolvedDate: CGFloat

        if desiredSum <= maxFixedSum {
            resolvedGraph = desiredGraph.rounded()
            resolvedCommit = desiredCommit.rounded()
            resolvedAuthor = desiredAuthor.rounded()
            resolvedDate = desiredDate.rounded()
        } else {
            let excess = desiredSum - maxFixedSum
            let slackGraph = max(0, desiredGraph - HistoryTableColumn.graph.minWidth)
            let slackCommit = max(0, desiredCommit - HistoryTableColumn.commit.minWidth)
            let slackAuthor = max(0, desiredAuthor - HistoryTableColumn.author.minWidth)
            let slackDate = max(0, desiredDate - HistoryTableColumn.date.minWidth)
            let totalSlack = slackGraph + slackCommit + slackAuthor + slackDate

            if totalSlack > 0 {
                let ratio = min(1, excess / totalSlack)
                resolvedGraph = max(HistoryTableColumn.graph.minWidth, desiredGraph - slackGraph * ratio).rounded()
                resolvedCommit = max(HistoryTableColumn.commit.minWidth, desiredCommit - slackCommit * ratio).rounded()
                resolvedAuthor = max(HistoryTableColumn.author.minWidth, desiredAuthor - slackAuthor * ratio).rounded()
                resolvedDate = max(HistoryTableColumn.date.minWidth, desiredDate - slackDate * ratio).rounded()
            } else {
                resolvedGraph = HistoryTableColumn.graph.minWidth
                resolvedCommit = HistoryTableColumn.commit.minWidth
                resolvedAuthor = HistoryTableColumn.author.minWidth
                resolvedDate = HistoryTableColumn.date.minWidth
            }
        }

        let fixedSum = resolvedGraph + resolvedCommit + resolvedAuthor + resolvedDate
        let resolvedDesc = max(0, usableWidth - fixedSum)

        return ResolvedHistoryColumnWidths(
            graph: resolvedGraph,
            description: resolvedDesc,
            commit: resolvedCommit,
            author: resolvedAuthor,
            date: resolvedDate,
            graphContentWidth: contentWidth
        )
    }

    static func clampedDraggedWidth(
        for column: HistoryTableColumn,
        startWidth: CGFloat,
        translationX: CGFloat,
        current: ResolvedHistoryColumnWidths,
        cardWidth: CGFloat,
        isCompact: Bool
    ) -> CGFloat {
        let proposed: CGFloat
        switch column {
        case .graph:
            proposed = startWidth + translationX
        case .commit, .author, .date:
            proposed = startWidth - translationX
        }

        let usableWidth = max(0, cardWidth - leadingPadding - trailingPadding)
        let otherFixed = current.totalFixedWidth - current.width(for: column)
        let maxAllowed = min(
            column.maxSavedWidth,
            max(column.minWidth, usableWidth - minDescriptionWidth(isCompact: isCompact) - otherFixed)
        )
        return min(maxAllowed, max(column.minWidth, proposed)).rounded()
    }

    static func guideX(
        for column: HistoryTableColumn,
        resolved: ResolvedHistoryColumnWidths,
        cardWidth: CGFloat
    ) -> CGFloat {
        switch column {
        case .graph:
            return leadingPadding + resolved.graph
        case .commit:
            return cardWidth - trailingPadding - resolved.date - resolved.author - resolved.commit
        case .author:
            return cardWidth - trailingPadding - resolved.date - resolved.author
        case .date:
            return cardWidth - trailingPadding - resolved.date
        }
    }
}

@Observable
@MainActor
final class HistoryGraphScrollState {
    var offset: CGFloat = 0

    func clamp(maxOffset: CGFloat) {
        let limit = max(0, maxOffset)
        let next = min(limit, max(0, offset))
        if abs(next - offset) > 0.01 { offset = next }
    }

    func scroll(byDeltaX deltaX: CGFloat, maxOffset: CGFloat) {
        let limit = max(0, maxOffset)
        guard limit > 0 else {
            if offset != 0 { offset = 0 }
            return
        }
        let next = min(limit, max(0, offset - deltaX))
        if abs(next - offset) > 0.01 { offset = next }
    }

    func setOffset(_ value: CGFloat, maxOffset: CGFloat) {
        let limit = max(0, maxOffset)
        let next = min(limit, max(0, value))
        if abs(next - offset) > 0.01 { offset = next }
    }
}

struct HistoryColumnResizeHandle: View {
    let column: HistoryTableColumn
    var accentColor: Color = Color(hex: 0x3B82F6)
    let coordinateSpaceName: AnyHashable
    let onDragChanged: (CGFloat) -> Void
    let onDragEnded: () -> Void
    let onDoubleClick: () -> Void

    @Environment(\.colorScheme) private var scheme
    @Environment(\.appLanguage) private var lang
    @State private var isHovering = false
    @State private var isDragging = false
    @State private var didDrag = false
    @State private var pressWasDoubleClick = false

    var body: some View {
        let pillWidth: CGFloat = isDragging ? 2.5 : (isHovering ? 2 : 1)
        let pillHeight: CGFloat = isDragging ? 18 : (isHovering ? 16 : 12)
        let pillColor: Color = {
            if isDragging {
                return accentColor
            }
            if isHovering {
                return scheme == .dark ? Color.white.opacity(0.45) : Color.black.opacity(0.30)
            }
            return scheme == .dark ? Color.white.opacity(0.14) : Color.black.opacity(0.11)
        }()

        ZStack {
            Color.clear
            Capsule(style: .continuous)
                .fill(pillColor)
                .frame(width: pillWidth, height: pillHeight)
                .shadow(
                    color: isDragging ? accentColor.opacity(0.4) : .clear,
                    radius: isDragging ? 4 : 0
                )
                .animation(.spring(response: 0.2, dampingFraction: 0.8), value: isHovering)
                .animation(.spring(response: 0.16, dampingFraction: 0.82), value: isDragging)
        }
        .frame(width: 12)
        .frame(maxHeight: .infinity)
        .contentShape(Rectangle())
        .pointerStyle(.columnResize)
        .help(column.helpText(in: lang))
        .onHover { hovering in
            isHovering = hovering
        }
        .gesture(
            DragGesture(minimumDistance: 0, coordinateSpace: .named(coordinateSpaceName))
                .onChanged { value in
                    if !didDrag {
                        if !pressWasDoubleClick && (NSApp.currentEvent?.clickCount ?? 1) >= 2 {
                            pressWasDoubleClick = true
                        }
                        guard abs(value.translation.width) >= 1 else { return }
                        didDrag = true
                        isDragging = true
                    }
                    NSCursor.resizeLeftRight.set()
                    onDragChanged(value.translation.width)
                }
                .onEnded { _ in
                    let wasDragging = didDrag
                    let wasDoubleClick = pressWasDoubleClick || (NSApp.currentEvent?.clickCount ?? 1) >= 2
                    didDrag = false
                    pressWasDoubleClick = false
                    isDragging = false
                    if wasDragging {
                        onDragEnded()
                    } else if wasDoubleClick {
                        onDoubleClick()
                    }
                }
        )
        .onDisappear {
            isHovering = false
            isDragging = false
            didDrag = false
            pressWasDoubleClick = false
        }
    }
}

struct HistoryGraphWheelMonitor: NSViewRepresentable {
    let scrollState: HistoryGraphScrollState
    let maxOffset: CGFloat

    func makeNSView(context: Context) -> MonitorView {
        let view = MonitorView()
        view.scrollState = scrollState
        view.maxOffset = maxOffset
        return view
    }

    func updateNSView(_ nsView: MonitorView, context: Context) {
        nsView.scrollState = scrollState
        nsView.maxOffset = maxOffset
    }

    static func dismantleNSView(_ nsView: MonitorView, coordinator: ()) {
        nsView.removeMonitor()
    }

    @MainActor
    final class MonitorView: NSView {
        weak var scrollState: HistoryGraphScrollState?
        var maxOffset: CGFloat = 0
        private var eventMonitor: Any?

        override func hitTest(_ point: NSPoint) -> NSView? {
            nil
        }

        override func viewWillMove(toWindow newWindow: NSWindow?) {
            if newWindow == nil {
                removeMonitor()
            }
            super.viewWillMove(toWindow: newWindow)
        }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if window != nil {
                installMonitor()
            } else {
                removeMonitor()
            }
        }

        private func installMonitor() {
            guard eventMonitor == nil else { return }
            eventMonitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { [weak self] event in
                guard let self else { return event }
                return MainActor.assumeIsolated {
                    self.handleScrollEvent(event)
                }
            }
        }

        func removeMonitor() {
            if let monitor = eventMonitor {
                NSEvent.removeMonitor(monitor)
                eventMonitor = nil
            }
        }

        private func handleScrollEvent(_ event: NSEvent) -> NSEvent? {
            guard let hostWindow = window,
                  hostWindow === event.window,
                  !isHiddenOrHasHiddenAncestor,
                  bounds.width > 1,
                  bounds.height > 1,
                  maxOffset > 0.5,
                  let scrollState else {
                return event
            }

            let localPoint = convert(event.locationInWindow, from: nil)
            guard bounds.contains(localPoint) else {
                return event
            }

            var deltaX = event.scrollingDeltaX
            let deltaY = event.scrollingDeltaY
            if event.modifierFlags.contains(.shift) && abs(deltaX) < 0.01 && abs(deltaY) > 0.01 {
                deltaX = deltaY
            } else if abs(deltaX) <= 0.01 || abs(deltaX) < abs(deltaY) {
                return event
            }

            let scaledDeltaX = event.hasPreciseScrollingDeltas ? deltaX : deltaX * 16
            scrollState.scroll(byDeltaX: scaledDeltaX, maxOffset: maxOffset)
            return nil
        }
    }
}

struct HistoryGraphHorizontalScrollbar: View {
    let scrollState: HistoryGraphScrollState
    let visibleWidth: CGFloat
    let contentWidth: CGFloat
    var accentColor: Color = Color(hex: 0x3B82F6)

    @Environment(\.colorScheme) private var scheme
    @Environment(\.appLanguage) private var lang
    @State private var isHovering = false
    @State private var isDragging = false
    @State private var dragStartOffset: CGFloat?
    @State private var trackSpaceId = UUID()

    var body: some View {
        let maxOffset = max(0, contentWidth - visibleWidth)
        let clampedOffset = min(maxOffset, max(0, scrollState.offset))
        let trackWidth = max(1, visibleWidth)
        let thumbWidth = min(trackWidth, max(24, trackWidth * (visibleWidth / max(visibleWidth, contentWidth))))
        let travel = max(0, trackWidth - thumbWidth)
        let thumbX = maxOffset > 0 ? travel * (clampedOffset / maxOffset) : 0
        let barHeight: CGFloat = (isHovering || isDragging) ? 6 : 4.5

        let thumbColor: Color = {
            if isDragging {
                return accentColor
            }
            if isHovering {
                return scheme == .dark ? Color.white.opacity(0.46) : Color.black.opacity(0.34)
            }
            return scheme == .dark ? Color.white.opacity(0.24) : Color.black.opacity(0.18)
        }()

        ZStack(alignment: .leading) {
            Capsule(style: .continuous)
                .fill(scheme == .dark ? Color.white.opacity(0.06) : Color.black.opacity(0.04))
                .frame(height: barHeight)

            Capsule(style: .continuous)
                .fill(thumbColor)
                .frame(width: thumbWidth, height: barHeight)
                .offset(x: thumbX)
                .shadow(color: isDragging ? accentColor.opacity(0.35) : .clear, radius: isDragging ? 4 : 0)
        }
        .frame(width: trackWidth, height: 14)
        .coordinateSpace(name: trackSpaceId)
        .contentShape(Rectangle())
        .help(lang.t("横向滚动或拖动滚动条查看全部图表分支", "Scroll horizontally or drag the bar to view all graph lanes"))
        .animation(.easeOut(duration: 0.14), value: isHovering)
        .animation(.easeOut(duration: 0.12), value: isDragging)
        .onHover { isHovering = $0 }
        .gesture(
            DragGesture(minimumDistance: 0, coordinateSpace: .named(trackSpaceId))
                .onChanged { value in
                    guard maxOffset > 0, travel > 0 else { return }
                    if !isDragging {
                        isDragging = true
                        let insideThumb = value.startLocation.x >= thumbX && value.startLocation.x <= thumbX + thumbWidth
                        if insideThumb {
                            dragStartOffset = clampedOffset
                        } else {
                            let targetX = min(travel, max(0, value.startLocation.x - thumbWidth / 2))
                            let jumpedOffset = (targetX / travel) * maxOffset
                            scrollState.setOffset(jumpedOffset, maxOffset: maxOffset)
                            dragStartOffset = jumpedOffset
                        }
                    }
                    let base = dragStartOffset ?? clampedOffset
                    let deltaOffset = (value.translation.width / travel) * maxOffset
                    scrollState.setOffset(base + deltaOffset, maxOffset: maxOffset)
                }
                .onEnded { _ in
                    isDragging = false
                    dragStartOffset = nil
                }
        )
    }
}

struct HistoryGraphOverflowEdges: View {
    let scrollState: HistoryGraphScrollState
    let visibleWidth: CGFloat
    let maxOffset: CGFloat

    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let clampedOffset = min(max(0, maxOffset), max(0, scrollState.offset))
        let hasLeftOverflow = clampedOffset > 0.5
        let hasRightOverflow = maxOffset > 0.5 && clampedOffset < maxOffset - 0.5
        let surface = GitXTheme.cardSurface(scheme: scheme)

        HStack(spacing: 0) {
            if hasLeftOverflow {
                LinearGradient(
                    colors: [surface.opacity(0.92), surface.opacity(0)],
                    startPoint: .leading,
                    endPoint: .trailing
                )
                .frame(width: 10)
            }
            Spacer(minLength: 0)
            if hasRightOverflow {
                LinearGradient(
                    colors: [surface.opacity(0), surface.opacity(0.92)],
                    startPoint: .leading,
                    endPoint: .trailing
                )
                .frame(width: 12)
            }
        }
        .frame(width: visibleWidth)
        .frame(maxHeight: .infinity)
        .allowsHitTesting(false)
    }
}
