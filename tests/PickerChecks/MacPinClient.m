// Hosted runner only. Never request Accessibility access or modify Services preferences.
#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>

static NSString * const command = @"用 FlyPin 置顶图片";

static id attribute(id item, CFStringRef name) {
    CFTypeRef value = NULL;
    if (!item || AXUIElementCopyAttributeValue((__bridge AXUIElementRef)item, name, &value) != kAXErrorSuccess)
        return nil;
    return CFBridgingRelease(value);
}

static id child(id item, NSString *name) {
    for (id entry in attribute(item, kAXChildrenAttribute))
        if ([attribute(entry, kAXTitleAttribute) isEqual:name]) return entry;
    return nil;
}

static BOOL press(id item) {
    return item && AXUIElementPerformAction((__bridge AXUIElementRef)item, kAXPressAction) == kAXErrorSuccess;
}

static BOOL pressCommand(id entry) {
    id position = attribute(entry, kAXPositionAttribute);
    id size = attribute(entry, kAXSizeAttribute);
    CGPoint origin;
    CGSize extent;
    if (position && size && AXValueGetValue((__bridge AXValueRef)position, kAXValueCGPointType, &origin) &&
        AXValueGetValue((__bridge AXValueRef)size, kAXValueCGSizeType, &extent) && extent.width > 0 && extent.height > 0) {
        CGPoint center = CGPointMake(origin.x + extent.width / 2, origin.y + extent.height / 2);
        printf("AX command enabled frame=%.0f,%.0f %.0fx%.0f\n", origin.x, origin.y, extent.width, extent.height);
        // Only post a real click if this exact, currently visible Finder
        // item is under the pointer. Never click by coordinates alone.
        if (CGPreflightPostEventAccess()) {
            id system = CFBridgingRelease(AXUIElementCreateSystemWide());
            AXUIElementRef hit = NULL;
            AXUIElementCopyElementAtPosition((__bridge AXUIElementRef)system, center.x, center.y, &hit);
            id target = CFBridgingRelease(hit);
            if ([entry isEqual:target] && [attribute(target, kAXTitleAttribute) isEqual:command] &&
                [attribute(target, kAXEnabledAttribute) boolValue]) {
                // A direct down/up with no preceding motion can leave the
                // Services submenu open on Intel. Verify actual focus first.
                CGEventRef move = CGEventCreateMouseEvent(NULL, kCGEventMouseMoved, center, kCGMouseButtonLeft);
                if (!move) return NO;
                CGEventPost(kCGHIDEventTap, move);
                CFRelease(move);
                [NSThread sleepForTimeInterval:0.35];
                AXUIElementRef current = NULL;
                AXUIElementCopyElementAtPosition((__bridge AXUIElementRef)system, center.x, center.y, &current);
                id hovered = CFBridgingRelease(current);
                if (![hovered isEqual:entry] ||
                    ![NSWorkspace.sharedWorkspace.frontmostApplication.bundleIdentifier isEqual:@"com.apple.finder"] ||
                    ![attribute(entry,kAXEnabledAttribute) boolValue]) return NO;
                if ([attribute(entry, kAXMenuItemMarkCharAttribute) isKindOfClass:NSString.class])
                    puts("Finder marks the command");
                if ([attribute(entry, CFSTR("AXMenuItemSelected")) boolValue] ||
                    [attribute(entry, kAXSelectedAttribute) boolValue]) {
                    CGEventRef key = CGEventCreateKeyboardEvent(NULL,36,true);
                    CGEventRef release = CGEventCreateKeyboardEvent(NULL,36,false);
                    if (key && release) {
                        CGEventPost(kCGHIDEventTap,key);
                        [NSThread sleepForTimeInterval:0.08];
                        CGEventPost(kCGHIDEventTap,release);
                        CFRelease(key);
                        CFRelease(release);
                        puts("Return on selected Finder action");
                        return YES;
                    }
                    if (key) CFRelease(key);
                    if (release) CFRelease(release);
                    return NO;
                }
                CGEventRef down = CGEventCreateMouseEvent(NULL, kCGEventLeftMouseDown, center, kCGMouseButtonLeft);
                CGEventRef up = CGEventCreateMouseEvent(NULL, kCGEventLeftMouseUp, center, kCGMouseButtonLeft);
                if (down && up) {
                    CGEventSetIntegerValueField(down,kCGMouseEventClickState,1);
                    CGEventSetIntegerValueField(up,kCGMouseEventClickState,1);
                    CGEventPost(kCGHIDEventTap, down);
                    [NSThread sleepForTimeInterval:0.07];
                    CGEventPost(kCGHIDEventTap, up);
                    CFRelease(down);
                    CFRelease(up);
                    puts("CG verified menu hit");
                    return YES;
                }
                if (down) CFRelease(down);
                if (up) CFRelease(up);
            }
        }
    }
    puts("AXPress exact command");
    return press(entry);
}

static void printFinderAlert(id ax) {
    for (id window in attribute(ax, kAXWindowsAttribute)) {
        id sheet = [attribute(window, CFSTR("AXSheets")) firstObject];
        if (!sheet && ![attribute(window, kAXSubroleAttribute) isEqual:@"AXDialog"]) continue;
        for (id item in attribute(sheet ?: window, kAXChildrenAttribute))
            if ([attribute(item, kAXRoleAttribute) isEqual:@"AXStaticText"])
                printf("Finder alert: %s\n", [[attribute(item, kAXValueAttribute) description] UTF8String]);
    }
}

static BOOL clickService(NSURL *file) {
    if (!AXIsProcessTrusted()) { puts("AX unavailable"); return NO; }
    [[NSWorkspace sharedWorkspace] activateFileViewerSelectingURLs:@[file]];
    for (int i = 0; i < 30; i++) {
        [NSThread sleepForTimeInterval:0.2];
        if ([NSWorkspace.sharedWorkspace.frontmostApplication.bundleIdentifier isEqual:@"com.apple.finder"] &&
            i >= 6) break;
    }
    NSRunningApplication *finder = NSWorkspace.sharedWorkspace.frontmostApplication;
    if (![finder.bundleIdentifier isEqual:@"com.apple.finder"]) { puts("Finder not active"); return NO; }
    id ax = CFBridgingRelease(AXUIElementCreateApplication(finder.processIdentifier));
    id menu = child(attribute(ax, kAXMenuBarAttribute), finder.localizedName);
    // The Services submenu is built lazily. Retry discovery only. An AX
    // press on the command itself must never be sent twice.
    for (int attempt = 0; attempt < 3; attempt++) {
        if (!press(menu)) { puts("Finder menu unavailable"); return NO; }
        [NSThread sleepForTimeInterval:0.4];
        id items = [attribute(menu, kAXChildrenAttribute) firstObject];
        id services = child(items, @"Services") ?: child(items, @"服务");
        if (press(services)) {
            for (int poll = 0; poll < 8; poll++) {
                [NSThread sleepForTimeInterval:0.2];
                id submenu = [attribute(services, kAXChildrenAttribute) firstObject];
                id entry = child(submenu, command);
                if (![attribute(entry, kAXEnabledAttribute) boolValue]) continue;
                if (!pressCommand(entry)) { puts("Finder press failed"); exit(4); }
                puts("Finder menu pressed");
                [NSThread sleepForTimeInterval:1.5];
                printf("menu selected after=%d\n", [attribute(menu, kAXSelectedAttribute) boolValue]);
                printFinderAlert(ax);
                return YES;
            }
        }
        if (items) AXUIElementPerformAction((__bridge AXUIElementRef)items, kAXCancelAction);
        [NSThread sleepForTimeInterval:0.4];
    }
    puts("Service menu item unavailable");
    return NO;
}

int main(int argc, char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        NSString *home = env[@"HOME"];
        if (argc != 2 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![home.lastPathComponent hasPrefix:@"flypin-finder-"] ||
            ![home.stringByDeletingLastPathComponent isEqual:env[@"RUNNER_TEMP"]] ||
            ![[home stringByAppendingPathComponent:@"Finder check.png"] isEqual:@(argv[1])]) return 2;
        [NSApplication sharedApplication];
        NSString *pidFile = [home stringByAppendingPathComponent:@"service-ready"];
        int expected = [[NSString stringWithContentsOfFile:pidFile encoding:NSUTF8StringEncoding error:nil] intValue];
        NSArray *apps = [NSRunningApplication runningApplicationsWithBundleIdentifier:@"app.flypin.desktop"];
        NSRunningApplication *app = apps.firstObject;
        printf("FlyPin count=%lu pid=%d expected=%d launched=%d\n", (unsigned long)apps.count,
               app.processIdentifier, expected, app.finishedLaunching);
        if (apps.count != 1 || app.processIdentifier != expected ||
            ![app.bundleURL.path.stringByResolvingSymlinksInPath
                isEqual:[home stringByAppendingPathComponent:@"FlyPin.app"].stringByResolvingSymlinksInPath]) return 5;
        NSURL *file = [NSURL fileURLWithPath:@(argv[1])];
        if (clickService(file)) return 0;
        // Only a private pasteboard is used. No general pasteboard or service
        // registration, menu visibility changes or Finder settings writes.
        NSPasteboard *board = [NSPasteboard pasteboardWithUniqueName];
        BOOL sent = [board writeObjects:@[file]] && NSPerformService(command, board);
        [board releaseGlobally];
        puts(sent ? "NSPerformService sent" : "NSPerformService unavailable");
        return sent ? 0 : 3;
    }
}
