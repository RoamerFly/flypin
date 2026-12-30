#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#include <unistd.h>

// Read-only status item identification. Change the tooltip through Avalonia
// once in the harness, then require the same native button after it is reset.
static __weak NSStatusBarButton *bound;
static id beginToken, endToken;
static __weak NSMenu *tracking;
static int starts, stops, cancelled;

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

// Observe tracking only in this application. Cancel the identified menu
// through AppKit while its nested tracking loop runs. No item is invoked.
void observeStatusMenu(const char *directory, int sourcePID) {
    NSString *root = [NSString stringWithUTF8String:directory];
    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    beginToken = [center addObserverForName:NSMenuDidBeginTrackingNotification object:nil queue:nil
        usingBlock:^(NSNotification *n) {
            NSMenu *menu = n.object;
            if (![menu isKindOfClass:NSMenu.class] || !bound || ![menu itemWithTitle:@"打开工作台"] ||
                ![menu itemWithTitle:@"退出 FlyPin"]) return;
            tracking = menu;
            starts++;
            NSTimer *cancel = [NSTimer timerWithTimeInterval:0.25 repeats:NO block:^(NSTimer *timer) {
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
                    cancelled++;
                    [menu cancelTracking];
                }
            }];
            [NSRunLoop.mainRunLoop addTimer:cancel forMode:NSEventTrackingRunLoopMode];
            [NSRunLoop.mainRunLoop addTimer:cancel forMode:NSDefaultRunLoopMode];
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
