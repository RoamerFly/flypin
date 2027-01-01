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

static BOOL clickService(NSURL *file) {
    if (!AXIsProcessTrusted()) { puts("AX unavailable"); return NO; }
    [[NSWorkspace sharedWorkspace] activateFileViewerSelectingURLs:@[file]];
    [NSThread sleepForTimeInterval:1.5];
    NSRunningApplication *finder = NSWorkspace.sharedWorkspace.frontmostApplication;
    if (![finder.bundleIdentifier isEqual:@"com.apple.finder"]) { puts("Finder not active"); return NO; }
    id ax = CFBridgingRelease(AXUIElementCreateApplication(finder.processIdentifier));
    id menu = child(attribute(ax, kAXMenuBarAttribute), finder.localizedName);
    if (!press(menu)) { puts("Finder menu unavailable"); return NO; }
    [NSThread sleepForTimeInterval:0.4];
    id items = [attribute(menu, kAXChildrenAttribute) firstObject];
    id services = child(items, @"Services") ?: child(items, @"服务");
    if (press(services)) {
        [NSThread sleepForTimeInterval:0.6];
        id submenu = [attribute(services, kAXChildrenAttribute) firstObject];
        id entry = child(submenu, command);
        if ([attribute(entry, kAXEnabledAttribute) boolValue] && press(entry)) {
            puts("Finder menu pressed");
            return YES;
        }
    }
    if (items) AXUIElementPerformAction((__bridge AXUIElementRef)items, kAXCancelAction);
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
