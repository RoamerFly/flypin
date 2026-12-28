import AppKit

// Only drive the window owned by the temporary copy launched by the test.
guard ProcessInfo.processInfo.environment["GITHUB_ACTIONS"] == "true",
      CommandLine.arguments.count == 3,
      let pid = Int32(CommandLine.arguments[1]) else { exit(2) }

func editor() -> CGRect? {
    guard let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                   kCGNullWindowID) as? [[String: Any]] else { return nil }
    for info in windows {
        guard info[kCGWindowOwnerPID as String] as? Int32 == pid,
              info[kCGWindowLayer as String] as? Int == 0,
              let box = info[kCGWindowBounds as String] as? NSDictionary,
              let frame = CGRect(dictionaryRepresentation:box),
              frame.width >= 820, frame.height >= 595 else { continue }
        return frame
    }
    return nil
}

for _ in 0..<150 {
    if editor() != nil { break }
    Thread.sleep(forTimeInterval: 0.1)
}
guard editor() != nil else { print("Timed out waiting for FlyPin editor"); exit(3) }
guard let app = NSRunningApplication(processIdentifier: pid) else { print("No AppKit process"); exit(4) }
// Compare application windows at the editor's normal window level. WindowServer
// also lists system overlays (including non-interactive surfaces) above apps.
func frontEditor(_ point: CGPoint) -> Bool {
    guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                kCGNullWindowID) as? [[String: Any]] else { return false }
    for info in list {
        guard info[kCGWindowLayer as String] as? Int == 0,
              let box = info[kCGWindowBounds as String] as? NSDictionary,
              let frame = CGRect(dictionaryRepresentation:box), frame.contains(point) else { continue }
        return info[kCGWindowOwnerPID as String] as? Int32 == pid
    }
    return false
}

func panelOpen() -> Bool {
    guard app.isActive, let frame = editor(),
          let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly,.excludeDesktopElements],
                                                     kCGNullWindowID) as? [[String:Any]] else { return false }
    for info in windows {
        guard let owner = info[kCGWindowOwnerPID as String] as? Int32,
              let box = info[kCGWindowBounds as String] as? NSDictionary,
              let bounds = CGRect(dictionaryRepresentation:box),
              bounds != frame, bounds.width >= 350, bounds.height >= 200,
              bounds.intersects(frame) else { continue }
        if owner == pid || NSRunningApplication(processIdentifier:owner)?.bundleIdentifier ==
            "com.apple.appkit.xpc.openAndSavePanelService" { return true }
    }
    return false
}
let action = CommandLine.arguments[2]
if ["cancel", "choose", "confirm-current"].contains(action) {
    for _ in 0..<100 {
        if panelOpen() { break }
        Thread.sleep(forTimeInterval:0.1)
    }
    guard panelOpen() else {
        print("Missing native folder sheet", app.isActive)
        if let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly,.excludeDesktopElements],
                                                 kCGNullWindowID) as? [[String:Any]] {
            for info in list {
                guard let owner = info[kCGWindowOwnerPID as String] as? Int32,
                      let box = info[kCGWindowBounds as String] as? NSDictionary,
                      let bounds = CGRect(dictionaryRepresentation:box), bounds.width > 200 else { continue }
                print("Window",owner,NSRunningApplication(processIdentifier:owner)?.bundleIdentifier ?? "-",bounds)
            }
        }
        exit(11)
    }
    func key(_ code: CGKeyCode, _ flags: CGEventFlags = []) {
        guard panelOpen() else { exit(12) }
        func send(_ vk: CGKeyCode, _ down: Bool, _ mask: CGEventFlags) {
            guard let event = CGEvent(keyboardEventSource:nil,virtualKey:vk,keyDown:down) else { exit(13) }
            event.flags = mask
            event.post(tap:.cghidEventTap)
            Thread.sleep(forTimeInterval:0.07)
        }
        if flags.contains(.maskCommand) { send(55,true,.maskCommand) }
        send(code,true,flags)
        send(code,false,flags)
        if flags.contains(.maskCommand) { send(55,false,[]) }
        RunLoop.current.run(until:Date(timeIntervalSinceNow:0.75))
    }
    Thread.sleep(forTimeInterval:0.7)
    if action == "cancel" { key(53) }
    else if action == "confirm-current" { key(36) }
    else {
        guard let folder = ProcessInfo.processInfo.environment["FLYPIN_TEST_FOLDER"],
              FileManager.default.fileExists(atPath:folder) else { exit(14) }
        // Slash opens Go to Folder. Replace that initial slash with the full path.
        key(44)
        key(0,.maskCommand)
        // Type directly in the focused Go to Folder field. The remote panel
        // may ignore pasteboard changes made by a background helper.
        key(51)
        for char in folder {
            guard panelOpen() else { exit(12) }
            let units = Array(String(char).utf16)
            for down in [true,false] {
                guard let event = CGEvent(keyboardEventSource:nil,virtualKey:0,keyDown:down) else { exit(13) }
                event.flags = []
                event.keyboardSetUnicodeString(stringLength:units.count,unicodeString:units)
                event.post(tap:.cghidEventTap)
            }
            Thread.sleep(forTimeInterval:0.018)
        }
        Thread.sleep(forTimeInterval:0.6)
        key(0,.maskCommand)
        NSPasteboard.general.clearContents()
        key(8,.maskCommand)
        let pasted = NSPasteboard.general.string(forType:.string)
        // The panel may copy paths containing spaces in shell-quoted form.
        var candidates: Set<String> = []
        for path in [folder,folder + "/"] {
            candidates.insert(path)
            candidates.insert("'" + path + "'")
            candidates.insert(path.replacingOccurrences(of:" ",with:"\\ "))
        }
        let matches = candidates.contains(pasted ?? "")
        print("Go to Folder matches requested path", matches, pasted?.count ?? 0)
        guard matches else {
            print("Refusing to confirm a different folder", String(reflecting:pasted), "requested",folder)
            exit(15)
        }
        key(124)
        // Allow the Go to Folder sheet to finish resolving path completions.
        Thread.sleep(forTimeInterval:1.5)
        key(36)
        Thread.sleep(forTimeInterval:1.5)
        if panelOpen() { key(36) }
        Thread.sleep(forTimeInterval:1.5)
        if panelOpen() {
            print("Folder sheet still open after navigation, confirming selection")
            key(36)
        }
    }
    for _ in 0..<80 {
        if !panelOpen() { exit(0) }
        Thread.sleep(forTimeInterval:0.1)
    }
    print("Native folder sheet did not close")
    exit(16)
}

// Closing a second application process can leave Finder active. Pump AppKit
// notifications and click the exposed title bar before sending an editor action.
app.activate(options: [])
RunLoop.current.run(until: Date(timeIntervalSinceNow:1))
if !app.isActive, let frame = editor() {
    let title = CGPoint(x:frame.midX, y:frame.minY+14)
    guard frontEditor(title) else { print("FlyPin title is covered"); exit(8) }
    for kind: CGEventType in [.mouseMoved,.leftMouseDown,.leftMouseUp] {
        guard let event = CGEvent(mouseEventSource:nil, mouseType:kind, mouseCursorPosition:title,
                                  mouseButton:.left) else { exit(9) }
        event.setIntegerValueField(.mouseEventClickState, value:1)
        event.post(tap:.cghidEventTap)
        RunLoop.current.run(until: Date(timeIntervalSinceNow:0.12))
    }
    for _ in 0..<30 {
        if app.isActive { break }
        RunLoop.current.run(until: Date(timeIntervalSinceNow:0.1))
    }
    print("refocused exposed editor",app.isActive)
}
// Mouse events can activate a visible window. Require the exact frontmost
// normal window, even for activation clicks. Never type into an inactive app.
func mouseReady(_ point: CGPoint) -> Bool {
    guard frontEditor(point) else { return false }
    if app.isActive { return true }
    guard CommandLine.arguments[2] != "recent",
          let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                kCGNullWindowID) as? [[String: Any]],
          let top = list.first(where: { $0[kCGWindowLayer as String] as? Int == 0 }) else { return false }
    return top[kCGWindowOwnerPID as String] as? Int32 == pid
}

func target(_ rect: CGRect) -> CGPoint {
    let point: CGPoint
    switch CommandLine.arguments[2] {
    case "change": point = CGPoint(x:rect.maxX-53, y:rect.minY+145)
    case "read-folder": point = CGPoint(x:rect.maxX-190, y:rect.minY+145)
    case "recent": point = CGPoint(x:rect.maxX-210, y:rect.minY+188)
    case "favorite": point = CGPoint(x:rect.maxX-62, y:rect.minY+188)
    case "relink": point = CGPoint(x:rect.maxX-265, y:rect.maxY-95)
    case "save": point = CGPoint(x:rect.maxX-145, y:rect.maxY-42)
    case "close": point = CGPoint(x:rect.minX+14, y:rect.minY+14)
    default: exit(2)
    }
    return point
}

// WindowServer can report a provisional frame during startup or focus changes.
func readyFrame() -> CGRect? {
    var last: CGRect?
    var stable = 0
    for _ in 0..<80 {
        if let frame = editor(), mouseReady(target(frame)) {
            stable = last == frame ? stable + 1 : 1
            last = frame
            if stable >= 5 { return frame }
        } else {
            stable = 0
        }
        RunLoop.current.run(until: Date(timeIntervalSinceNow:0.1))
    }
    return nil
}
guard let rect = readyFrame() else {
    print("Editor not ready", pid, app.isActive, String(describing:editor()))
    exit(5)
}
let point = target(rect)
print("editor", pid, rect, point, "active", app.isActive)
for kind: CGEventType in [.mouseMoved, .leftMouseDown, .leftMouseUp] {
    guard editor() == rect, mouseReady(point),
          let event = CGEvent(mouseEventSource:nil, mouseType:kind, mouseCursorPosition:point,
                              mouseButton:.left) else {
        print("Lost test target", kind.rawValue, app.isActive, String(describing:editor()), frontEditor(point))
        exit(10)
    }
    event.setIntegerValueField(.mouseEventClickState, value:1)
    event.post(tap:.cghidEventTap)
    Thread.sleep(forTimeInterval:0.12)
}

if action == "read-folder" {
    // Copy the actual editor field, including whitespace, on the disposable runner.
    guard app.isActive, !panelOpen(), frontEditor(point) else { exit(17) }
    NSPasteboard.general.clearContents()
    for key: CGKeyCode in [0, 8] {
        guard app.isActive, editor() == rect, !panelOpen(), frontEditor(point) else { exit(17) }
        for down in [true,false] {
            guard let event = CGEvent(keyboardEventSource:nil, virtualKey:key, keyDown:down) else { exit(7) }
            event.flags = .maskCommand
            event.post(tap:.cghidEventTap)
            Thread.sleep(forTimeInterval:0.07)
        }
        RunLoop.current.run(until:Date(timeIntervalSinceNow:0.4))
    }
    guard let value = NSPasteboard.general.string(forType:.string), !value.isEmpty else { exit(18) }
    print("folder64=" + Data(value.utf8).base64EncodedString())
}

if CommandLine.arguments[2] == "recent" {
    for key: CGKeyCode in [125, 36] {
        Thread.sleep(forTimeInterval:0.3)
        guard app.isActive else { exit(6) }
        for down in [true,false] {
            guard let event = CGEvent(keyboardEventSource:nil, virtualKey:key, keyDown:down) else { exit(7) }
            event.post(tap:.cghidEventTap)
        }
    }
}
