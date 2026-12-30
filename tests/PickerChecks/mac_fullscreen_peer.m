// Observe only events sent to our own window. No global monitors or changes
// to Spaces, system preferences, permissions, menu bar or dock visibility.
#import <AppKit/AppKit.h>
#import <Carbon/Carbon.h>
#import <unistd.h>

// The calibration binding exists only in this independent foreground app.
// Remove it before FlyPin registers F1 in the background.
static int controlF1;
static OSStatus observeControl(EventHandlerCallRef next, EventRef event, void *context) {
    EventHotKeyID key;
    if (GetEventParameter(event, kEventParamDirectObject, typeEventHotKeyID, NULL, sizeof(key),
        NULL, &key) != noErr || key.signature != 'FCal' || key.id != 1) return eventNotHandledErr;
    controlF1++;
    return noErr;
}

@interface FocusSource : NSWindow
@property int downs, ups, scrolls, f6, escapes, enters, f1, losses;
@property BOOL ready;
@end

@implementation FocusSource
- (BOOL)canBecomeKeyWindow { return YES; }
- (BOOL)canBecomeMainWindow { return YES; }
- (NSRect)constrainFrameRect:(NSRect)frame toScreen:(NSScreen *)screen { return frame; }
- (void)resignKeyWindow {
    if (self.ready) self.losses++;
    [super resignKeyWindow];
}
- (void)sendEvent:(NSEvent *)event {
    if (event.window == self) {
        switch (event.type) {
            case NSEventTypeLeftMouseDown: self.downs++; break;
            case NSEventTypeLeftMouseUp: self.ups++; break;
            case NSEventTypeScrollWheel:
                if (event.scrollingDeltaY != 0) self.scrolls++;
                return;
            case NSEventTypeKeyDown:
                switch (event.keyCode) {
                    case 97: self.f6++; return;
                    case 53: self.escapes++; return;
                    case 36: self.enters++; return;
                    case 122: self.f1++; return;
                }
                break;
            default: break;
        }
    }
    [super sendEvent:event];
}
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        if (argc != 2 || geteuid() == 0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"]) return 2;
        NSString *name = [NSString stringWithUTF8String:argv[1]];
        BOOL full = [name isEqual:@"fullscreen"];
        if (!full && ![name isEqual:@"maximized"]) return 2;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        NSScreen *screen = NSScreen.mainScreen;
        NSRect display = screen.frame, work = screen.visibleFrame;
        if (NSScreen.screens.count != 1 || !NSEqualPoints(display.origin, NSZeroPoint) ||
            !NSContainsRect(display, work) || work.size.width < 900 || work.size.height < 560 ||
            (!full && NSEqualRects(display, work))) return 3;
        NSRect expected = full ? display : work;
        NSWindowStyleMask style = full ? NSWindowStyleMaskBorderless :
            (NSWindowStyleMaskTitled | NSWindowStyleMaskResizable);
        FocusSource *window = [[FocusSource alloc] initWithContentRect:NSMakeRect(90,90,400,300)
            styleMask:style backing:NSBackingStoreBuffered defer:NO];
        window.title = @"FlyPin focus source";
        window.hasShadow = NO;
        window.backgroundColor = NSColor.systemTealColor;
        EventTypeSpec spec = { kEventClassKeyboard, kEventHotKeyPressed };
        EventHotKeyID control = { 'FCal', 1 };
        EventHandlerRef handler;
        EventHotKeyRef hotkey;
        if (InstallApplicationEventHandler(observeControl, 1, &spec, NULL, &handler) != noErr ||
            RegisterEventHotKey(kVK_F1, 0, control, GetApplicationEventTarget(), 0, &hotkey) != noErr) return 6;
        __block BOOL calibrating = YES;
        NSDate *end = [NSDate dateWithTimeIntervalSinceNow:38];
        dispatch_async(dispatch_get_main_queue(), ^{
            [window setFrame:expected display:YES];
            [window makeKeyAndOrderFront:nil];
            [NSApp activateIgnoringOtherApps:YES];
        });
        [NSTimer scheduledTimerWithTimeInterval:0.03 repeats:YES block:^(NSTimer *timer) {
            if (end.timeIntervalSinceNow <= 0) exit(8);
            if ([NSFileManager.defaultManager fileExistsAtPath:@"return"]) exit(0);
            BOOL front = NSApp.isActive && window.isKeyWindow && NSApp.keyWindow == window &&
                NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier == getpid();
            if (!window.ready && !front) return;
            if (!NSEqualRects(window.frame, expected) || !NSEqualRects(screen.frame, display) ||
                !NSEqualRects(screen.visibleFrame, work) || !window.isVisible) exit(4);
            window.ready = YES;
            // Exclude the title bar and all display edges from test locations.
            NSRect area = NSInsetRect(NSIntersectionRect(work,
                [window contentRectForFrameRect:window.frame]), 24, 24);
            NSString *state = [NSString stringWithFormat:@"%ld %d %d %d %d %d %d %d %d %d %.0f %.0f %.0f %.0f",
                (long)window.windowNumber, front, window.losses, window.downs, window.ups, window.scrolls,
                window.f6, window.escapes, window.enters, window.f1, ceil(NSMinX(area)),
                ceil(NSMaxY(display) - NSMaxY(area)), floor(NSMaxX(area)), floor(NSMaxY(display) - NSMinY(area))];
            if (![state writeToFile:@"state" atomically:YES encoding:NSUTF8StringEncoding error:NULL]) exit(5);
            if (calibrating && (controlF1 || window.f1)) {
                if (controlF1 + window.f1 != 1 || UnregisterEventHotKey(hotkey) != noErr ||
                    RemoveEventHandler(handler) != noErr) exit(7);
                calibrating = NO;
                NSString *recipient = controlF1 ? @"Carbon" : @"window";
                if (![recipient writeToFile:@"f1-calibration" atomically:YES encoding:NSUTF8StringEncoding error:NULL])
                    exit(5);
            }
        }];
        [NSApp run];
        return 9;
    }
}
