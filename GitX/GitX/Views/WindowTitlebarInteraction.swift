import AppKit
import QuartzCore
import SwiftUI

@MainActor
private final class DisplayLinkWindowFrameAnimator: NSObject {
    private weak var window: NSWindow?
    private let startFrame: NSRect
    private let targetFrame: NSRect
    private let duration: TimeInterval
    private let maxFPS: Float
    private var displayLink: CADisplayLink?
    private var startTimestamp: CFTimeInterval?
    private var onComplete: (() -> Void)?

    init(
        window: NSWindow,
        from startFrame: NSRect,
        to targetFrame: NSRect,
        duration: TimeInterval = 0.24,
        onComplete: @escaping () -> Void
    ) {
        self.window = window
        self.startFrame = startFrame
        self.targetFrame = targetFrame
        self.duration = duration
        let screenMaxFPS = window.screen?.maximumFramesPerSecond ?? 120
        self.maxFPS = Float(max(60, screenMaxFPS))
        self.onComplete = onComplete
        super.init()
    }

    func start() {
        guard let window else {
            finish()
            return
        }
        let link = window.displayLink(target: self, selector: #selector(handleTick(_:)))
        link.preferredFrameRateRange = CAFrameRateRange(
            minimum: 60,
            maximum: maxFPS,
            preferred: maxFPS
        )
        link.add(to: .main, forMode: .common)
        self.displayLink = link
    }

    func cancel() {
        displayLink?.invalidate()
        displayLink = nil
        onComplete = nil
    }

    @objc private func handleTick(_ link: CADisplayLink) {
        guard let window else {
            cancel()
            return
        }

        let start: CFTimeInterval
        if let existing = startTimestamp {
            start = existing
        } else {
            let initialStep = max(link.duration, 1.0 / Double(maxFPS))
            start = link.timestamp - initialStep
            startTimestamp = start
        }

        let now = link.targetTimestamp > 0 ? link.targetTimestamp : link.timestamp
        let rawProgress = min(1.0, max(0.0, (now - start) / duration))

        if rawProgress >= 1.0 {
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            window.setFrame(targetFrame, display: true)
            CATransaction.commit()
            finish()
            return
        }

        let nextFrame = WindowTitlebarZoom.interpolatedFrame(
            from: startFrame,
            to: targetFrame,
            progress: rawProgress
        )
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        window.setFrame(nextFrame, display: false)
        CATransaction.commit()
    }

    private func finish() {
        let completion = onComplete
        displayLink?.invalidate()
        displayLink = nil
        onComplete = nil
        completion?()
    }
}

@MainActor
enum WindowTitlebarZoom {
    private static let restoreFrames = NSMapTable<NSWindow, NSValue>.weakToStrongObjects()
    private static let activeAnimators = NSMapTable<NSWindow, DisplayLinkWindowFrameAnimator>.weakToStrongObjects()

    static func easedProgress(_ progress: Double) -> Double {
        let t = min(1.0, max(0.0, progress))
        return 1.0 - pow(1.0 - t, 3.0)
    }

    static func interpolatedFrame(from start: NSRect, to target: NSRect, progress: Double) -> NSRect {
        let k = CGFloat(easedProgress(progress))
        return NSRect(
            x: start.origin.x + (target.origin.x - start.origin.x) * k,
            y: start.origin.y + (target.origin.y - start.origin.y) * k,
            width: start.size.width + (target.size.width - start.size.width) * k,
            height: start.size.height + (target.size.height - start.size.height) * k
        )
    }

    static func cancelAnimation(for window: NSWindow) {
        if let existing = activeAnimators.object(forKey: window) {
            existing.cancel()
            activeAnimators.removeObject(forKey: window)
        }
    }

    static func isEffectivelyMaximized(
        frame: NSRect,
        visibleFrame: NSRect,
        tolerance: CGFloat = 2.0
    ) -> Bool {
        abs(frame.minX - visibleFrame.minX) <= tolerance
            && abs(frame.minY - visibleFrame.minY) <= tolerance
            && abs(frame.width - visibleFrame.width) <= tolerance
            && abs(frame.height - visibleFrame.height) <= tolerance
    }

    static func clampFrame(_ frame: NSRect, within visibleFrame: NSRect) -> NSRect {
        let width = min(frame.width, visibleFrame.width)
        let height = min(frame.height, visibleFrame.height)
        let maxX = visibleFrame.maxX - width
        let maxY = visibleFrame.maxY - height
        let x = min(max(frame.minX, visibleFrame.minX), maxX)
        let y = min(max(frame.minY, visibleFrame.minY), maxY)
        return NSRect(x: x, y: y, width: width, height: height)
    }

    static func nextFrame(
        currentFrame: NSRect,
        visibleFrame: NSRect,
        savedRestoreFrame: NSRect?
    ) -> (targetFrame: NSRect, newSavedRestoreFrame: NSRect?) {
        if !isEffectivelyMaximized(frame: currentFrame, visibleFrame: visibleFrame) {
            return (targetFrame: visibleFrame, newSavedRestoreFrame: currentFrame)
        }

        if let saved = savedRestoreFrame,
           !isEffectivelyMaximized(frame: saved, visibleFrame: visibleFrame) {
            return (targetFrame: clampFrame(saved, within: visibleFrame), newSavedRestoreFrame: nil)
        }

        let fallbackWidth = min(1320, visibleFrame.width * 0.85)
        let fallbackHeight = min(840, visibleFrame.height * 0.85)
        let fallbackOrigin = NSPoint(
            x: visibleFrame.midX - fallbackWidth / 2,
            y: visibleFrame.midY - fallbackHeight / 2
        )
        let fallbackFrame = NSRect(origin: fallbackOrigin, size: NSSize(width: fallbackWidth, height: fallbackHeight))
        return (targetFrame: clampFrame(fallbackFrame, within: visibleFrame), newSavedRestoreFrame: nil)
    }

    static func toggle(_ window: NSWindow) {
        guard !window.styleMask.contains(.fullScreen),
              let screen = window.screen ?? NSScreen.main else {
            return
        }

        cancelAnimation(for: window)

        let saved = restoreFrames.object(forKey: window)?.rectValue
        let decision = nextFrame(
            currentFrame: window.frame,
            visibleFrame: screen.visibleFrame,
            savedRestoreFrame: saved
        )

        if let newSaved = decision.newSavedRestoreFrame {
            restoreFrames.setObject(NSValue(rect: newSaved), forKey: window)
        } else {
            restoreFrames.removeObject(forKey: window)
        }

        if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            window.setFrame(decision.targetFrame, display: true, animate: false)
            return
        }

        let animator = DisplayLinkWindowFrameAnimator(
            window: window,
            from: window.frame,
            to: decision.targetFrame
        ) { [weak window] in
            if let window {
                activeAnimators.removeObject(forKey: window)
            }
        }
        activeAnimators.setObject(animator, forKey: window)
        animator.start()
    }
}

struct TitlebarDragZoomArea: NSViewRepresentable {
    func makeNSView(context: Context) -> TitlebarDragZoomNSView {
        TitlebarDragZoomNSView()
    }

    func updateNSView(_ nsView: TitlebarDragZoomNSView, context: Context) {}
}

@MainActor
final class TitlebarDragZoomNSView: NSView {
    override var mouseDownCanMoveWindow: Bool { false }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func mouseDown(with event: NSEvent) {
        guard let window else { return }
        if event.clickCount == 2 {
            WindowTitlebarZoom.toggle(window)
            return
        }
        if event.clickCount == 1 {
            WindowTitlebarZoom.cancelAnimation(for: window)
            window.performDrag(with: event)
        }
    }
}
