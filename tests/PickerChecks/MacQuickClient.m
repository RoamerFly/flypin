// Hosted-only, prompt-free. Read the selected Finder item, never infer it
// from an open folder or from FlyPin's outgoing /usr/bin/open arguments.
#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>

static id attr(id item, CFStringRef name) {
    CFTypeRef value = NULL;
    if (!item || AXUIElementCopyAttributeValue((__bridge AXUIElementRef)item, name, &value) != kAXErrorSuccess)
        return nil;
    return CFBridgingRelease(value);
}

static NSArray *children(id item) {
    NSArray *list = attr(item, kAXChildrenAttribute);
    return [list isKindOfClass:NSArray.class] ? list : @[];
}

static BOOL identifies(id node, NSURL *file, int depth) {
    id url = attr(node, kAXURLAttribute);
    if ([url isKindOfClass:NSURL.class] && [url isFileURL])
        return [[url path] isEqual:file.path];
    for (NSString *key in @[@"AXTitle", @"AXValue", @"AXDescription", @"AXFilename"]) {
        id value = attr(node, (__bridge CFStringRef)key);
        if ([value isKindOfClass:NSString.class] &&
            ([value isEqual:file.lastPathComponent] || [value isEqual:file.lastPathComponent.stringByDeletingPathExtension] ||
             [value isEqual:file.path] || [value isEqual:file.absoluteString])) return YES;
    }
    if (depth > 0)
        for (id child in children(node))
            if (identifies(child, file, depth-1)) return YES;
    return NO;
}

static NSString *diagnostic;
static BOOL selected(id finder, NSURL *file) {
    id window = attr(finder, kAXFocusedWindowAttribute);
    NSURL *folder = file.URLByDeletingLastPathComponent;
    NSString *title = attr(window, kAXTitleAttribute);
    NSString *doc = [attr(window,kAXDocumentAttribute) description];
    if (![title isEqual:folder.lastPathComponent] && ![doc isEqual:folder.absoluteString]) {
        diagnostic = [NSString stringWithFormat:@"unexpected Finder window %@", title];
        return NO;
    }
    NSMutableArray *pending = [NSMutableArray arrayWithObject:window];
    NSMutableSet *roles = [NSMutableSet set];
    int scanned = 0;
    while (pending.count && ++scanned < 400) {
        id node = pending.lastObject;
        [pending removeLastObject];
        NSString *role = attr(node,kAXRoleAttribute);
        if (role) [roles addObject:role];
        if ([role isEqual:@"AXToolbar"] || [role isEqual:@"AXButton"]) continue;
        for (NSString *key in @[@"AXSelectedChildren", @"AXSelectedRows", @"AXSelectedItems"]) {
            NSArray *items = attr(node, (__bridge CFStringRef)key);
            if ([items isKindOfClass:NSArray.class] && items.count == 1 && identifies(items.firstObject,file,4)) {
                printf("Finder %s %s unique %s\n", role.UTF8String, key.UTF8String, file.lastPathComponent.UTF8String);
                return YES;
            }
        }
        NSArray *nodes = children(node);
        NSMutableArray *marked = [NSMutableArray array];
        for (id child in nodes)
            if ([attr(child,kAXSelectedAttribute) boolValue]) [marked addObject:child];
        if (marked.count == 1 && identifies(marked.firstObject,file,4)) {
            printf("Finder %s unique AXSelected %s\n", role.UTF8String, file.lastPathComponent.UTF8String);
            return YES;
        }
        [pending addObjectsFromArray:nodes];
    }
    diagnostic = [NSString stringWithFormat:@"Finder scanned=%d roles=%@",scanned,roles.allObjects];
    return NO;
}

static BOOL waitSelected(NSURL *file) {
    NSDate *end = [NSDate dateWithTimeIntervalSinceNow:7];
    do {
        [NSThread sleepForTimeInterval:0.18];
        NSRunningApplication *app = NSWorkspace.sharedWorkspace.frontmostApplication;
        if (![app.bundleIdentifier isEqual:@"com.apple.finder"]) continue;
        id finder = CFBridgingRelease(AXUIElementCreateApplication(app.processIdentifier));
        if (selected(finder,file)) return YES;
    } while (end.timeIntervalSinceNow > 0);
    printf("Selection missing: %s\n", (diagnostic ?: @"Finder not active").UTF8String);
    return NO;
}

static BOOL clickPopup(int pid) {
    if (![NSWorkspace.sharedWorkspace.frontmostApplication.bundleIdentifier isEqual:@"com.apple.finder"]) {
        puts("Popup stole foreground");
        return NO;
    }
    NSArray *windows = CFBridgingRelease(CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenOnly,
                                                                  kCGNullWindowID));
    for (NSDictionary *entry in windows) {
        if ([entry[(__bridge NSString *)kCGWindowOwnerPID] intValue] != pid) continue;
        CGRect frame;
        if (!CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)entry[(__bridge NSString *)kCGWindowBounds], &frame) ||
            frame.size.width < 310 || frame.size.width > 360 || frame.size.height < 86 || frame.size.height > 230) continue;
        CGPoint center = CGPointMake(CGRectGetMidX(frame), CGRectGetMidY(frame));
        id system = CFBridgingRelease(AXUIElementCreateSystemWide());
        AXUIElementRef hit = NULL;
        AXUIElementCopyElementAtPosition((__bridge AXUIElementRef)system,center.x,center.y,&hit);
        pid_t owner = 0;
        if (hit) { AXUIElementGetPid(hit,&owner); CFRelease(hit); }
        if (owner != pid) { printf("Popup hit wrong owner %d\n", owner); return NO; }
        printf("Finder retained focus. Popup %.0fx%.0f center %.0f,%.0f owner %d\n",
               frame.size.width, frame.size.height, center.x, center.y, pid);
        for (NSNumber *type in @[@(kCGEventMouseMoved), @(kCGEventLeftMouseDown), @(kCGEventLeftMouseUp)]) {
            CGEventRef event = CGEventCreateMouseEvent(NULL,type.unsignedIntValue,center,kCGMouseButtonLeft);
            if (!event) return NO;
            CGEventSetIntegerValueField(event,kCGMouseEventClickState,1);
            CGEventPost(kCGHIDEventTap,event);
            CFRelease(event);
            [NSThread sleepForTimeInterval:0.08];
        }
        return YES;
    }
    puts("No visible popup frame");
    return NO;
}

int main(int argc, char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        NSString *home = env[@"HOME"];
        if (argc != 2 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![home.lastPathComponent hasPrefix:@"flypin-quick-"] ||
            ![home.stringByDeletingLastPathComponent isEqual:env[@"RUNNER_TEMP"]] ||
            ![NSFileManager.defaultManager.currentDirectoryPath isEqual:home] ||
            !AXIsProcessTrusted() || !CGPreflightPostEventAccess()) return 2;
        [NSApplication sharedApplication];
        NSURL *folder = [NSURL fileURLWithPath:[home stringByAppendingPathComponent:@"Pictures"] isDirectory:YES];
        NSURL *decoy = [folder URLByAppendingPathComponent:@"中文, 目标2.png"];
        NSURL *target = [folder URLByAppendingPathComponent:@"中文, 目标.png"];
        [NSWorkspace.sharedWorkspace activateFileViewerSelectingURLs:@[decoy]];
        if (!waitSelected(decoy)) return 3;
        if ([NSFileManager.defaultManager fileExistsAtPath:target.path]) return 4;
        [NSData.data writeToFile:@"begin" atomically:YES];
        for (int i=0; i<300; i++) {
            NSString *ready = [NSString stringWithContentsOfFile:@"ready" encoding:NSUTF8StringEncoding error:nil];
            if ([ready isEqual:target.path]) break;
            if (i == 299) return 5;
            [NSThread sleepForTimeInterval:0.02];
        }
        if (!clickPopup(atoi(argv[1]))) return 6;
        if (!waitSelected(target)) return 7;
        [NSData.data writeToFile:@"selected" atomically:YES];
        return 0;
    }
}
