#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#include <unistd.h>

// Read-only status item identification. Change the tooltip through Avalonia
// once in the harness, then require the same native button after it is reset.
static __weak NSStatusBarButton *bound;
static id beginToken, endToken;
static __weak NSMenu *tracking;
static int starts, stops, cancelled;

// Read the actual hover cursor using AppKit's image renderer independently
// of the product's Core Graphics cursor sampler. Never move the pointer.
int statusCursorSnapshot(int x, int y, int scale, int *left, int *top, unsigned char *out, int capacity) {
    if (NSScreen.screens.count != 1 || (scale != 1 && scale != 2)) return -1;
    NSPoint point = NSEvent.mouseLocation;
    if (lrint(point.x) != x || lrint(NSMaxY(NSScreen.mainScreen.frame) - point.y) != y) return -2;
    NSCursor *cursor = NSCursor.currentSystemCursor;
    NSImage *image = cursor.image;
    NSPoint hot = cursor.hotSpot;
    NSInteger width = lrint(image.size.width * scale), height = lrint(image.size.height * scale);
    if (!image || width <= 0 || height <= 0 || width > 512 || height > 512) return -3;
    *left = (int)lrint((x - hot.x) * scale);
    *top = (int)lrint((y - hot.y) * scale);
    NSBitmapImageRep *bitmap = [[NSBitmapImageRep alloc] initWithBitmapDataPlanes:NULL
        pixelsWide:width pixelsHigh:height bitsPerSample:8 samplesPerPixel:4 hasAlpha:YES
        isPlanar:NO colorSpaceName:NSDeviceRGBColorSpace bytesPerRow:0 bitsPerPixel:0];
    if (!bitmap) return -4;
    [NSGraphicsContext saveGraphicsState];
    NSGraphicsContext.currentContext = [NSGraphicsContext graphicsContextWithBitmapImageRep:bitmap];
    [image drawInRect:NSMakeRect(0,0,width,height) fromRect:NSZeroRect
        operation:NSCompositingOperationCopy fraction:1.0];
    [NSGraphicsContext restoreGraphicsState];
    NSData *png = [bitmap representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
    if (!png.length || png.length > capacity) return -5;
    [png getBytes:out length:png.length];
    return (int)png.length;
}

// Preserve native premultiplied alpha for an exact comparison, including
// translucent edges. This reference has no knowledge of the stitched origin.
int statusScrollCursor(int x, int y, int scale, int width, int height, unsigned char *out, int capacity) {
    if (NSScreen.screens.count != 1 || (scale != 1 && scale != 2) || width < 1 || height < 1 ||
        width > 512 || height > 512 || width*height*4 != capacity) return -1;
    NSPoint point = NSEvent.mouseLocation;
    if (lrint(point.x) != x || lrint(NSMaxY(NSScreen.mainScreen.frame)-point.y) != y) return -2;
    NSCursor *cursor = NSCursor.currentSystemCursor;
    NSImage *image = cursor.image;
    if (!image || lrint(image.size.width*scale) != width || lrint(image.size.height*scale) != height ||
        cursor.hotSpot.x < image.size.width/4 || cursor.hotSpot.y < image.size.height/4 ||
        cursor.hotSpot.x > image.size.width*3/4 || cursor.hotSpot.y > image.size.height*3/4) return -3;
    CGImageRef icon = [image CGImageForProposedRect:NULL context:nil hints:nil];
    if (!icon) return -4;
    CGColorSpaceRef rgb = CGColorSpaceCreateDeviceRGB();
    CGContextRef context = CGBitmapContextCreate(out,width,height,8,width*4,rgb,kCGImageAlphaPremultipliedLast);
    CGColorSpaceRelease(rgb);
    if (!context) return -5;
    CGRect rect = CGRectMake(0,0,width,height);
    CGContextClearRect(context,rect);
    CGContextDrawImage(context,rect,icon);
    CGContextRelease(context);
    return 1;
}

static void findButtons(NSView *view, NSMutableArray<NSStatusBarButton *> *buttons) {
    if ([view isKindOfClass:NSStatusBarButton.class]) [buttons addObject:(NSStatusBarButton *)view];
    for (NSView *child in view.subviews) findButtons(child, buttons);
}

static BOOL ownStatusHit(int x, int y) {
    AXUIElementRef system = AXUIElementCreateSystemWide();
    if (!system) return NO;
    AXUIElementSetMessagingTimeout(system, 0.3);
    AXUIElementRef hit = NULL;
    AXError result = AXUIElementCopyElementAtPosition(system, x, y, &hit);
    CFRelease(system);
    if (!hit) return NO;
    pid_t owner = 0;
    CFTypeRef role = NULL;
    BOOL same = result == kAXErrorSuccess && AXUIElementGetPid(hit, &owner) == kAXErrorSuccess &&
        owner == getpid() && AXUIElementCopyAttributeValue(hit, kAXRoleAttribute, &role) == kAXErrorSuccess &&
        role && (CFEqual(role, kAXMenuBarItemRole) || CFEqual(role, kAXButtonRole));
    if (role) CFRelease(role);
    CFRelease(hit);
    return same;
}

// Return a stage code instead of any unrelated process, window or AX data.
int statusPoint(const char *tip, int bind, int *x, int *y) {
    NSDictionary *env = NSProcessInfo.processInfo.environment;
    if (!NSThread.isMainThread || geteuid() == 0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
        ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] || !CGPreflightScreenCaptureAccess() ||
        !CGPreflightPostEventAccess() || !AXIsProcessTrusted() || NSApp.modalWindow ||
        NSScreen.screens.count != 1 || !tip) return -1;
    NSMutableArray *buttons = [NSMutableArray array];
    for (NSWindow *window in NSApp.windows) findButtons(window.contentView, buttons);
    if (buttons.count != 1) return buttons.count ? -3 : -2;
    NSStatusBarButton *button = buttons.firstObject;
    NSWindow *window = button.window;
    if (!window || !window.visible || !button.enabled || !button.image || button.hiddenOrHasHiddenAncestor)
        return -4;
    if (![button.toolTip isEqual:[NSString stringWithUTF8String:tip]]) return -5;
    if (bind) bound = button;
    if (button != bound) return -6;
    NSScreen *screen = NSScreen.screens.firstObject;
    NSRect display = screen.frame;
    NSRect rect = [window convertRectToScreen:[button convertRect:button.bounds toView:nil]];
    if (window.screen != screen || !NSEqualPoints(display.origin, NSZeroPoint) ||
        !NSContainsRect(display, rect) || NSWidth(rect) < 12 || NSWidth(rect) > 64 ||
        NSHeight(rect) < 12 || NSHeight(rect) > 64 || NSMidY(rect) <= NSMaxY(screen.visibleFrame)) return -7;
    NSPoint point = NSMakePoint(floor(NSMidX(rect)), floor(NSMidY(rect)));
    NSPoint local = [window convertPointFromScreen:point];
    NSView *content = window.contentView;
    if (content.superview) local = [content.superview convertPoint:local fromView:nil];
    NSView *hit = [content hitTest:local];
    if (hit != button && ![hit isDescendantOf:button]) return -8;
    *x = (int)point.x;
    *y = (int)(NSMaxY(display) - point.y);
    NSInteger top = [NSWindow windowNumberAtPoint:point belowWindowWithWindowNumber:0];
    if (top > 0 && top == window.windowNumber) return 1;
    // Some macOS versions embed status buttons in a menu-bar host window.
    // Do not trust its geometry without an independent hit on this process.
    return ownStatusHit(*x, *y) ? 2 : -9;
}

// Check both the live AppKit target and the display stack. A lowered or
// hidden pin must never count as routing an event through its own surface.
int statusPinTarget(NSWindow *window, int sourcePID, int number, int x, int y, int through) {
    if (!NSThread.isMainThread || !window || ![NSApp.windows containsObject:window] ||
        !window.visible || window.ignoresMouseEvents != (through != 0) || NSApp.modalWindow ||
        NSScreen.screens.count != 1 || !CGPreflightPostEventAccess() || !CGPreflightScreenCaptureAccess() ||
        !AXIsProcessTrusted()) return -1;
    pid_t front = NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier;
    if (front != sourcePID && front != getpid()) return -2;
    CGPoint point = CGPointMake(x,y);
    NSPoint native = NSMakePoint(x,NSMaxY(NSScreen.mainScreen.frame)-y);
    if (!NSPointInRect(native,window.frame) || window.windowNumber <= 0) return -3;
    NSInteger hit = [NSWindow windowNumberAtPoint:native belowWindowWithWindowNumber:0];
    // Report only the category of a mismatched target. No foreign title
    // or window number is recorded while a transparent pin is appearing.
    if (hit != window.windowNumber && !(through && hit == number)) {
        if (hit == number) return -10;
        if (hit <= 0) return -11;
        return [NSApp windowWithWindowNumber:hit] ? -12 : -4;
    }
    if (through && hit == window.windowNumber &&
        [NSWindow windowNumberAtPoint:native belowWindowWithWindowNumber:hit] != number) return -5;
    // A WindowServer rectangle may cover the whole screen without taking
    // mouse input. AppKit checks the actual target above. Compare only our
    // NSWindow and the source for the independent stacking-order assertion.
    NSArray *stack = CFBridgingRelease(CGWindowListCopyWindowInfo(
        kCGWindowListOptionOnScreenOnly | kCGWindowListExcludeDesktopElements,kCGNullWindowID));
    BOOL pin = NO;
    for (NSDictionary *row in stack) {
        NSInteger wid = [row[(__bridge id)kCGWindowNumber] integerValue];
        if (wid != window.windowNumber && wid != number) continue;
        CGRect rect;
        if (!CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)row[(__bridge id)kCGWindowBounds],&rect)
            || !CGRectContainsPoint(rect,point)) return -6;
        pid_t pid = [row[(__bridge id)kCGWindowOwnerPID] intValue];
        if (wid == number) return pin && pid == sourcePID ? (through ? 2 : 1) : -7;
        if (pid != getpid()) return -8;
        pin = YES;
    }
    return -9;
}

static NSString *trackedTitle;
static int copyStage;
int statusCopyStage(void) { return copyStage; }

// The NSMenuItem must belong to FlyPin's own currently tracked menu. Use
// its accessibility frame, then independently hit-test the screen position
// for the same application, menu-item role and exact title before posting.
static BOOL copyPoint(NSMenu *menu, int sourcePID, CGPoint *point) {
    pid_t front = NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier;
    NSMenuItem *item = [menu itemWithTitle:trackedTitle];
    if (!bound || menu != tracking || !tracking || NSApp.modalWindow || !NSThread.isMainThread ||
        (front != getpid() && front != sourcePID) || NSScreen.screens.count != 1 || !AXIsProcessTrusted() ||
        !CGPreflightPostEventAccess() || !CGPreflightScreenCaptureAccess() ||
        item.menu != menu || item.hidden || !item.enabled || item.submenu) { copyStage = -1; return NO; }
    NSRect display = NSScreen.screens.firstObject.frame;
    NSRect frame = [item accessibilityFrame];
    if (!NSContainsRect(display, frame) || NSWidth(frame) < 40 || NSHeight(frame) < 12 || NSHeight(frame) > 64)
        { copyStage = -2; return NO; }
    *point = CGPointMake(floor(NSMidX(frame)),floor(NSMaxY(display) - NSMidY(frame)));
    AXUIElementRef system = AXUIElementCreateSystemWide();
    if (!system) { copyStage = -3; return NO; }
    AXUIElementRef hit = NULL;
    AXUIElementSetMessagingTimeout(system, 0.3);
    AXError result = AXUIElementCopyElementAtPosition(system,point->x,point->y,&hit);
    CFRelease(system);
    if (!hit) { copyStage = -4; return NO; }
    pid_t owner = 0;
    CFTypeRef role = NULL, title = NULL;
    BOOL same = result == kAXErrorSuccess && AXUIElementGetPid(hit,&owner) == kAXErrorSuccess && owner == getpid();
    if (!same) copyStage = -5;
    else if (AXUIElementCopyAttributeValue(hit,kAXRoleAttribute,&role) != kAXErrorSuccess ||
            !role || !CFEqual(role,kAXMenuItemRole)) { copyStage = -6; same = NO; }
    else if (AXUIElementCopyAttributeValue(hit,kAXTitleAttribute,&title) != kAXErrorSuccess ||
            !title || !CFEqual(title,(__bridge CFStringRef)item.title)) { copyStage = -7; same = NO; }
    if (title) CFRelease(title);
    if (role) CFRelease(role);
    CFRelease(hit);
    return same;
}

static void afterTrackingDelay(double delay, void (^action)(void)) {
    NSTimer *timer = [NSTimer timerWithTimeInterval:delay repeats:NO block:^(NSTimer *timer) { action(); }];
    [NSRunLoop.mainRunLoop addTimer:timer forMode:NSEventTrackingRunLoopMode];
    [NSRunLoop.mainRunLoop addTimer:timer forMode:NSDefaultRunLoopMode];
}

static BOOL postCopyMouse(CGEventType type, NSMenu *menu, int sourcePID) {
    CGPoint point;
    if (!copyPoint(menu,sourcePID,&point)) return NO;
    if (type != kCGEventMouseMoved) {
        CGEventRef current = CGEventCreate(NULL);
        BOOL valid = current && CGPointEqualToPoint(CGEventGetLocation(current),point) &&
            menu.highlightedItem == [menu itemWithTitle:trackedTitle];
        if (current) CFRelease(current);
        if (!valid) { copyStage = -8; return NO; }
    }
    CGEventRef event = CGEventCreateMouseEvent(NULL,type,point,kCGMouseButtonLeft);
    if (!event) { copyStage = -9; return NO; }
    CGEventSetFlags(event,0);
    if (type != kCGEventMouseMoved) CGEventSetIntegerValueField(event,kCGMouseEventClickState,1);
    CGEventPost(kCGHIDEventTap,event);
    CFRelease(event);
    return YES;
}

// Only return the just-published bitmap, never arbitrary pasteboard text,
// files or a prior generation. The harness compares pixels in memory.
int statusCopiedPNG(NSInteger generation, unsigned char *output, int capacity) {
    NSPasteboard *board = NSPasteboard.generalPasteboard;
    if (board.changeCount != generation || board.pasteboardItems.count != 1) return -1;
    NSData *png = [board dataForType:NSPasteboardTypePNG];
    if (!png) {
        NSData *tiff = [board dataForType:NSPasteboardTypeTIFF];
        if (!tiff) return -2;
        NSBitmapImageRep *bitmap = [NSBitmapImageRep imageRepWithData:tiff];
        png = [bitmap representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
    }
    if (!png.length || png.length > capacity || board.changeCount != generation) return -3;
    [png getBytes:output length:png.length];
    return (int)png.length;
}

// Observe tracking only in this application. Only an allowlisted command
// posts a mouse click into the menu, never a direct action invocation.
void observeStatusMenu(const char *directory, int sourcePID) {
    NSString *root = [NSString stringWithUTF8String:directory];
    NSString *name = NSProcessInfo.processInfo.environment[@"FLYPIN_CI_STATUS_CASE"];
    trackedTitle = [name isEqual:@"status-copy"] ? @"截图并复制" :
        [name isEqual:@"status-through"] ? @"退出全部贴图的鼠标穿透" : nil;
    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    beginToken = [center addObserverForName:NSMenuDidBeginTrackingNotification object:nil queue:nil
        usingBlock:^(NSNotification *n) {
            NSMenu *menu = n.object;
            if (![menu isKindOfClass:NSMenu.class] || !bound || ![menu itemWithTitle:@"打开工作台"] ||
                ![menu itemWithTitle:@"退出 FlyPin"]) return;
            tracking = menu;
            starts++;
            afterTrackingDelay(0.25,^{
                if (tracking == menu) {
                    // The normal dispatcher may pause during nested menu
                    // tracking. Save the independent source's own state
                    // before dismissal, while the native menu is still live.
                    pid_t front = NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier;
                    if (front == sourcePID || front == getpid()) {
                        NSData *state = [NSData dataWithContentsOfFile:[root stringByAppendingPathComponent:@"state"]];
                        if (state.length > 0 && state.length < 512)
                            [state writeToFile:[root stringByAppendingPathComponent:@"menu-state"] atomically:YES];
                    }
                    if (trackedTitle && starts == 1 && postCopyMouse(kCGEventMouseMoved,menu,sourcePID)) {
                        copyStage = 1;
                        afterTrackingDelay(0.18,^{
                            if (tracking != menu) return;
                            if (postCopyMouse(kCGEventLeftMouseDown,menu,sourcePID) &&
                                postCopyMouse(kCGEventLeftMouseUp,menu,sourcePID)) copyStage = 2;
                        });
                        afterTrackingDelay(1.8,^{
                            if (tracking == menu) { cancelled++; [menu cancelTracking]; }
                        });
                        return;
                    }
                    cancelled++;
                    [menu cancelTracking];
                }
            });
        }];
    endToken = [center addObserverForName:NSMenuDidEndTrackingNotification object:nil queue:nil
        usingBlock:^(NSNotification *n) {
            if (tracking && n.object == tracking) {
                stops++;
                tracking = nil;
            }
        }];
}

void statusMenuCounts(int *began, int *ended, int *dismissed, int finish) {
    *began = starts;
    *ended = stops;
    *dismissed = cancelled;
    if (finish) {
        [NSNotificationCenter.defaultCenter removeObserver:beginToken];
        [NSNotificationCenter.defaultCenter removeObserver:endToken];
        beginToken = endToken = nil;
    }
}
