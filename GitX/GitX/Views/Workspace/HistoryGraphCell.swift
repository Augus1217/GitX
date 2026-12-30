import SwiftUI

struct HistoryGraphCell: View {
    let model: RepositoryWorkspaceModel
    let row: CommitGraphRow
    let spacing: CGFloat
    var scrollState: HistoryGraphScrollState? = nil
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let horizontalOffset = scrollState?.offset ?? 0
        let segments = model.mergeInsights.layout.segments[row.id] ?? []
        ZStack(alignment: .leading) {
            // Graph Canvas
            Canvas { context, size in
                let midY = size.height / 2
                func xFor(_ lane: Int) -> CGFloat {
                    10 + CGFloat(lane) * spacing - horizontalOffset
                }

                // Pass-through vertical lines
                for edge in row.passThroughEdges {
                    let x = xFor(edge.fromLane)
                    guard x >= -6 && x <= size.width + 6 else { continue }
                    var path = Path()
                    path.move(to: CGPoint(x: x, y: 0))
                    path.addLine(to: CGPoint(x: x, y: size.height))
                    context.stroke(path, with: .color(GitXTheme.graphLaneColor(edge.colorIndex)), lineWidth: 2)
                }

                // Incoming curves (top -> node)
                for edge in row.incomingEdges {
                    let fromX = xFor(edge.fromLane)
                    let toX = xFor(edge.toLane)
                    guard max(fromX, toX) >= -6 && min(fromX, toX) <= size.width + 6 else { continue }
                    var path = Path()
                    path.move(to: CGPoint(x: fromX, y: 0))
                    if edge.fromLane == edge.toLane {
                        path.addLine(to: CGPoint(x: toX, y: midY))
                    } else {
                        path.addCurve(
                            to: CGPoint(x: toX, y: midY),
                            control1: CGPoint(x: fromX, y: midY * 0.55),
                            control2: CGPoint(x: toX, y: midY * 0.45)
                        )
                    }
                    context.stroke(path, with: .color(GitXTheme.graphLaneColor(edge.colorIndex)), lineWidth: 2)
                }

                // Outgoing curves (node -> bottom)
                for edge in row.outgoingEdges {
                    let fromX = xFor(edge.fromLane)
                    let toX = xFor(edge.toLane)
                    guard max(fromX, toX) >= -6 && min(fromX, toX) <= size.width + 6 else { continue }
                    var path = Path()
                    path.move(to: CGPoint(x: fromX, y: midY))
                    if edge.fromLane == edge.toLane {
                        path.addLine(to: CGPoint(x: toX, y: size.height))
                    } else {
                        path.addCurve(
                            to: CGPoint(x: toX, y: size.height),
                            control1: CGPoint(x: fromX, y: midY + (size.height - midY) * 0.45),
                            control2: CGPoint(x: toX, y: midY + (size.height - midY) * 0.55)
                        )
                    }
                    context.stroke(path, with: .color(GitXTheme.graphLaneColor(edge.colorIndex)), lineWidth: 2)
                }

                // The dashed rail is independent of incoming and outgoing Git edges.
                for segment in segments {
                    let rail = xFor(segment.lane)
                    let node = xFor(row.lane)
                    guard max(rail, node) >= -6 && min(rail, node) <= size.width + 6 else { continue }
                    var path = Path()
                    switch segment.part {
                    case .top:
                        path.move(to: CGPoint(x: node, y: midY))
                        path.addCurve(to: CGPoint(x: rail, y: size.height),
                                      control1: CGPoint(x: rail, y: midY),
                                      control2: CGPoint(x: rail, y: midY + 3))
                    case .bottom:
                        path.move(to: CGPoint(x: rail, y: 0))
                        path.addCurve(to: CGPoint(x: node, y: midY),
                                      control1: CGPoint(x: rail, y: midY - 3),
                                      control2: CGPoint(x: rail, y: midY))
                    case .middle:
                        path.move(to: CGPoint(x: rail, y: 0))
                        path.addLine(to: CGPoint(x: rail, y: size.height))
                    }
                    context.stroke(path, with: .color(scheme == .dark ? .cyan : Color(hex: 0x087F86)),
                                   style: StrokeStyle(lineWidth: 1.8, lineCap: .round, dash: [3, 4]))
                }

                // Commit Node Dot
                let cx = xFor(row.lane)
                let dotRadius: CGFloat = row.commit.refs.isEmpty ? 3.6 : 4.8
                guard cx + dotRadius >= -2 && cx - dotRadius <= size.width + 2 else { return }
                let dotRect = CGRect(x: cx - dotRadius, y: midY - dotRadius, width: dotRadius * 2, height: dotRadius * 2)
                context.fill(Path(ellipseIn: dotRect), with: .color(GitXTheme.graphLaneColor(row.colorIndex)))
                if !row.commit.refs.isEmpty || row.commit.isMerge {
                    context.stroke(Path(ellipseIn: dotRect), with: .color(scheme == .dark ? Color(hex: 0x181B24) : .white), lineWidth: 1.5)
                }
            }
            ForEach(segments, id: \.lane) { segment in
                MergeBadge(model: model, info: segment.merge, style: .rail)
                    .offset(x: 4 + CGFloat(segment.lane) * spacing - horizontalOffset)
            }
        }
        .clipped()
    }
}

struct HistoryUncommittedGraphCell: View {
    let scrollState: HistoryGraphScrollState
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let horizontalOffset = scrollState.offset
        Canvas { context, size in
            let midY = size.height / 2
            let cx: CGFloat = 10 - horizontalOffset
            let r: CGFloat = 4.6
            guard cx + r >= -2 && cx - r <= size.width + 2 else { return }

            var line = Path()
            line.move(to: CGPoint(x: cx, y: midY))
            line.addLine(to: CGPoint(x: cx, y: size.height))
            context.stroke(line, with: .color(Color(hex: 0xF06A4E).opacity(0.65)), style: StrokeStyle(lineWidth: 2, dash: [3, 2]))

            let dotRect = CGRect(x: cx - r, y: midY - r, width: r * 2, height: r * 2)
            context.fill(Path(ellipseIn: dotRect), with: .color(scheme == .dark ? Color(hex: 0x161A24) : .white))
            context.stroke(Path(ellipseIn: dotRect), with: .color(Color(hex: 0xF06A4E)), style: StrokeStyle(lineWidth: 1.8, dash: [2.5, 1.8]))
        }
        .clipped()
    }
}
