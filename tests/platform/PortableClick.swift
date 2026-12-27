import AppKit

// Only drive the window owned by the temporary copy launched by the test.
guard ProcessInfo.processInfo.environment["GITHUB_ACTIONS"] == "true",
      CommandLine.arguments.count == 3,
      let pid = Int32(CommandLine.arguments[1]),
      let app = NSRunningApplication(processIdentifier: pid) else { exit(2) }

func editor() -> CGRect? {
    guard let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                   kCGNullWindowID) as? [[String: Any]] else { return nil }
    for info in windows {
        guard info[kCGWindowOwnerPID as String] as? Int32 == pid,
              info[kCGWindowLayer as String] as? Int == 0,
              let box = info[kCGWindowBounds as String] as? [String: CGFloat],
              let x = box["X"], let y = box["Y"], let w = box["Width"], let h = box["Height"],
              w >= 820, h >= 595 else { continue }
        return CGRect(x:x, y:y, width:w, height:h)
    }
    return nil
}

for _ in 0..<150 {
    if editor() != nil { break }
    Thread.sleep(forTimeInterval: 0.1)
}
app.activate(options: [.activateIgnoringOtherApps])
Thread.sleep(forTimeInterval: 1)
guard let rect = editor(), app.isActive else { fatalError("No active FlyPin editor") }
print("editor", rect)
let point: CGPoint
switch CommandLine.arguments[2] {
case "favorite": point = CGPoint(x:rect.maxX-62, y:rect.minY+188)
case "save": point = CGPoint(x:rect.maxX-145, y:rect.maxY-42)
case "close": point = CGPoint(x:rect.minX+14, y:rect.minY+14)
default: exit(2)
}
for kind: CGEventType in [.mouseMoved, .leftMouseDown, .leftMouseUp] {
    guard app.isActive, editor() == rect,
          let event = CGEvent(mouseEventSource:nil, mouseType:kind, mouseCursorPosition:point,
                              mouseButton:.left) else { fatalError("Lost test target") }
    event.setIntegerValueField(.mouseEventClickState, value:1)
    event.post(tap:.cghidEventTap)
    Thread.sleep(forTimeInterval:0.12)
}
