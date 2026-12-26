import AppKit

guard ProcessInfo.processInfo.environment["GITHUB_ACTIONS"] == "true" else { exit(2) }

final class TargetWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

final class TargetView: NSView {
    var clicks = 0
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with event: NSEvent) { clicks += 1 }
    override func draw(_ dirtyRect: NSRect) {
        NSColor(srgbRed: 215/255, green: 35/255, blue: 170/255, alpha: 1).setFill()
        bounds.fill()
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let frame = NSScreen.main!.visibleFrame
let window = TargetWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
let target = TargetView(frame: NSRect(origin: .zero, size: frame.size))
window.contentView = target
window.title = "AppKit click receiver"
window.makeKeyAndOrderFront(nil)
app.activate(ignoringOtherApps: true)
DispatchQueue.global().async {
    while readLine() == "state" {
        DispatchQueue.main.sync {
            let active = app.isActive && window.isKeyWindow
            print("\(getpid()) \(window.windowNumber) \(target.clicks) \(active ? 1 : 0)")
            fflush(stdout)
        }
    }
    DispatchQueue.main.async { app.terminate(nil) }
}
app.run()
