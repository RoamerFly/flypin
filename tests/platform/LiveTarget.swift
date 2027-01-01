import AppKit

final class LiveTarget: NSView {
    var changed = false
    override var isFlipped: Bool { true }
    override func draw(_ dirtyRect: NSRect) {
        NSColor.red.setFill()
        bounds.fill()
        (changed ? NSColor.blue : NSColor.green).setFill()
        NSRect(x: 32, y: 20, width: 192, height: 60).fill()
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let frame = NSRect(x: NSScreen.main!.visibleFrame.midX - 160,
                   y: NSScreen.main!.visibleFrame.midY - 100, width: 320, height: 200)
let window = NSWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
let cover = NSWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
let view = LiveTarget(frame: NSRect(origin: .zero, size: frame.size))
window.contentView = view
window.title = CommandLine.arguments[1]
window.hasShadow = false
window.isReleasedWhenClosed = false
window.colorSpace = .sRGB
cover.backgroundColor = .yellow
cover.level = .floating
window.orderFrontRegardless()
window.display()
print("READY")
fflush(stdout)
DispatchQueue.global().async {
    while let action = readLine() {
        DispatchQueue.main.sync {
            switch action {
            case "move":
                window.setFrameOrigin(NSPoint(x: frame.minX + 40, y: frame.minY + 20))
            case "cover":
                cover.setFrame(window.frame, display: true)
                cover.orderFrontRegardless()
                view.changed = true
                view.needsDisplay = true
                window.display()
            case "resize": window.setContentSize(NSSize(width: 330, height: 200))
            case "hide": window.orderOut(nil)
            case "close": window.close()
            default: exit(2)
            }
            print("OK")
            fflush(stdout)
        }
    }
    DispatchQueue.main.async { app.terminate(nil) }
}
app.run()
