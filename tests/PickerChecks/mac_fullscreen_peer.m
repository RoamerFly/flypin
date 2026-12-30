// Observe only events sent to our own window. No global monitors or changes
// to Spaces, system preferences, permissions, menu bar or dock visibility.
#import <AppKit/AppKit.h>
#import <Carbon/Carbon.h>
#import <unistd.h>

// Calibrate one unmodified key at a time in this independent foreground app.
// Release each Carbon binding before advancing to the next one or FlyPin.
static UInt32 calibrationKeyCode;
static int controlHits;
static OSStatus observeControl(EventHandlerCallRef next, EventRef event, void *context) {
    EventHotKeyID key;
    if (GetEventParameter(event, kEventParamDirectObject, typeEventHotKeyID, NULL, sizeof(key),
        NULL, &key) != noErr || key.signature != 'FCal' || key.id != calibrationKeyCode) return eventNotHandledErr;
    controlHits++;
    return noErr;
}

@interface FocusSource : NSWindow
@property int downs, ups, scrolls, f6, escapes, enters, f1, losses;
@property BOOL ready;
@property(strong) NSScrollView *longPage;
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
            case NSEventTypeLeftMouseUp:
                self.ups++;
                if (self.longPage && [NSProcessInfo.processInfo.environment[@"FLYPIN_CI_STATUS_CASE"]
                    isEqual:@"status-scroll-layout"]) {
                    NSPoint p = [self convertPointToScreen:event.locationInWindow];
                    NSString *seen = [NSString stringWithFormat:@"%d %.0f %.0f",self.ups,
                        p.x, NSMaxY(NSScreen.mainScreen.frame)-p.y];
                    if (![seen writeToFile:@"layout-click" atomically:YES encoding:NSUTF8StringEncoding error:NULL])
                        exit(5);
                }
                break;
            case NSEventTypeScrollWheel:
                if (event.scrollingDeltaY != 0) self.scrolls++;
                if (self.longPage && event.scrollingDeltaY != 0) {
                    // Only a delivered native wheel event advances this document.
                    NSClipView *clip = self.longPage.contentView;
                    CGFloat y = NSMinY(clip.bounds) + (event.scrollingDeltaY < 0 ? 60 : -60);
                    [clip scrollToPoint:NSMakePoint(0,y)];
                    [self.longPage reflectScrolledClipView:clip];
                    [self.longPage displayIfNeeded];
                    NSPoint p = [self convertPointToScreen:event.locationInWindow];
                    NSString *seen = [NSString stringWithFormat:@"%d %.0f %.0f %.0f",self.scrolls,
                        NSMinY(clip.bounds), p.x, NSMaxY(NSScreen.mainScreen.frame)-p.y];
                    if (![seen writeToFile:@"wheel" atomically:YES encoding:NSUTF8StringEncoding error:NULL])
                        exit(5);
                }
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

// Only the test view's interior uses a crosshair. The key case uses
// AppKit's default arrow, independently of the picker cursor.
@interface PointerSourceView : NSView
@end
@implementation PointerSourceView
- (void)resetCursorRects { [self addCursorRect:self.bounds cursor:NSCursor.crosshairCursor]; }
@end

// F06-11. Every scanline has an independent pattern. The initial native
// frame includes 120 more rows below the crop for a separate pixel oracle.
@interface LongDocument : PointerSourceView
@end
@implementation LongDocument
- (BOOL)isFlipped { return YES; }
- (BOOL)isOpaque { return YES; }
- (void)drawRect:(NSRect)dirty {
    [NSColor.whiteColor setFill];
    NSRectFill(dirty);
    [NSColor.blackColor setFill];
    for (uint32_t y=0; y<500; y++) {
        uint32_t bits = (y+73) * 2654435761u;
        bits = (bits ^ (bits >> 16)) * 2246822519u;
        for (unsigned x=0; x<32; x++)
            if ((bits >> x) & 1) NSRectFill(NSMakeRect(64+x*20,y,20,1));
    }
    [[NSColor colorWithSRGBRed:0.18 green:0.72 blue:0.57 alpha:1] setFill];
    NSRectFill(NSMakeRect(372,188,32,32));
}
@end

// Record each actual click in the independent receiving view, in addition
// to FocusSource's raw NSWindow delivery counts. Accept an activating click.
@interface ThroughSourceView : NSView
@property NSInteger received;
@property NSPoint down;
@end
@implementation ThroughSourceView
- (BOOL)acceptsFirstMouse:(NSEvent *)event { return YES; }
- (void)mouseDown:(NSEvent *)event { self.down = event.locationInWindow; }
- (void)mouseUp:(NSEvent *)event {
    if (!NSEqualPoints(self.down,event.locationInWindow)) exit(14);
    NSPoint at = [self.window convertPointToScreen:self.down];
    NSString *point = [NSString stringWithFormat:@"%.0f %.0f",at.x,NSMaxY(NSScreen.mainScreen.frame)-at.y];
    self.received++;
    NSString *file = [NSString stringWithFormat:@"click-%ld",(long)self.received];
    if (![point writeToFile:file atomically:YES encoding:NSUTF8StringEncoding error:NULL]) exit(5);
}
@end

// F01-18 uses an independent native scroll view. The backing pages are
// static. Only the clip-view offset changes while the picker has focus.
@interface RefreshPages : NSView
@end
@implementation RefreshPages
- (BOOL)isFlipped { return YES; }
- (BOOL)isOpaque { return YES; }
- (void)drawRect:(NSRect)dirty {
    NSRect half = self.bounds;
    half.size.height /= 2;
    [[NSColor colorWithSRGBRed:0.18 green:0.72 blue:0.57 alpha:1] setFill];
    [NSBezierPath fillRect:half];
    half.origin.y += half.size.height;
    [[NSColor colorWithSRGBRed:0.16 green:0.24 blue:0.80 alpha:1] setFill];
    [NSBezierPath fillRect:half];
}
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        if (argc != 2 || geteuid() == 0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"]) return 2;
        NSString *name = [NSString stringWithUTF8String:argv[1]];
        BOOL leave = [name isEqual:@"fullscreen-exit"];
        BOOL full = leave || [name isEqual:@"fullscreen"];
        BOOL conflict = [name isEqual:@"status-conflict"];
        BOOL status = conflict || [name isEqual:@"status-click"];
        BOOL scrolling = status && [env[@"FLYPIN_CI_STATUS_CASE"] hasPrefix:@"status-scroll-"];
        BOOL refresh = status && ([env[@"FLYPIN_CI_STATUS_CASE"] isEqual:@"status-refresh"] ||
                                  [env[@"FLYPIN_CI_STATUS_CASE"] isEqual:@"status-refresh-button"]);
        if (!full && !status && ![name isEqual:@"maximized"]) return 2;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        NSScreen *screen = NSScreen.mainScreen;
        NSRect display = screen.frame, work = screen.visibleFrame;
        if (NSScreen.screens.count != 1 || !NSEqualPoints(display.origin, NSZeroPoint) ||
            !NSContainsRect(display, work) || work.size.width < 900 || work.size.height < 560 ||
            ((!full || leave) && NSEqualRects(display, work))) return 3;
        __block NSRect expected = full ? display : work;
        NSWindowStyleMask style = full ? NSWindowStyleMaskBorderless :
            (NSWindowStyleMaskTitled | NSWindowStyleMaskResizable);
        FocusSource *window = [[FocusSource alloc] initWithContentRect:NSMakeRect(90,90,400,300)
            styleMask:style backing:NSBackingStoreBuffered defer:NO];
        window.title = @"FlyPin focus source";
        window.hasShadow = NO;
        window.backgroundColor = status
            ? [NSColor colorWithSRGBRed:0.18 green:0.72 blue:0.57 alpha:1] : NSColor.systemTealColor;
        EventTypeSpec spec = { kEventClassKeyboard, kEventHotKeyPressed };
        calibrationKeyCode = full ? kVK_Escape : kVK_F1;
        EventHotKeyID control = { 'FCal', calibrationKeyCode };
        EventHandlerRef handler = NULL;
        __block EventHotKeyRef hotkey;
        // The normal resident app already owns its shortcuts. A status item
        // click neither needs calibration nor has an F1 fallback.
        // For F01-01 only, reserve F1 before FlyPin starts. Release it on
        // the first real Carbon delivery. The next press belongs to FlyPin.
        if ((!status || conflict) && (InstallApplicationEventHandler(observeControl, 1, &spec, NULL, &handler) != noErr ||
            RegisterEventHotKey(calibrationKeyCode, 0, control, GetApplicationEventTarget(),
                conflict ? kEventHotKeyExclusive : 0, &hotkey) != noErr)) return 6;
        __block BOOL calibrating = !status || conflict;
        __block NSScrollView *scroll;
        __block NSInteger step = 0;
        NSDate *end = [NSDate dateWithTimeIntervalSinceNow:scrolling ? 105 : 38];
        dispatch_async(dispatch_get_main_queue(), ^{
            [window setFrame:expected display:YES];
            if (status && [env[@"FLYPIN_CI_STATUS_CASE"] isEqual:@"status-pointer-menu"])
                window.contentView = [[PointerSourceView alloc] initWithFrame:window.contentView.bounds];
            if (status && [env[@"FLYPIN_CI_STATUS_CASE"] isEqual:@"status-through"])
                window.contentView = [[ThroughSourceView alloc] initWithFrame:window.contentView.bounds];
            if (refresh || scrolling) {
                scroll = [[NSScrollView alloc] initWithFrame:window.contentView.bounds];
                scroll.borderType = NSNoBorder;
                window.contentView = scroll;
                NSRect pages = scroll.contentView.bounds;
                pages.size.height *= 2;
                if (scrolling) {
                    window.longPage = scroll;
                    scroll.documentView = [[LongDocument alloc] initWithFrame:pages];
                } else scroll.documentView = [[RefreshPages alloc] initWithFrame:pages];
                [scroll.contentView scrollToPoint:NSZeroPoint];
                [scroll reflectScrolledClipView:scroll.contentView];
            }
            if (status && [env[@"FLYPIN_CI_STATUS_CASE"] isEqual:@"status-copy"]) {
                // Distinguish a wrong crop, scale or flipped bitmap from
                // the requested source area without using desktop fixtures.
                NSView *content = window.contentView;
                NSBox *mark = [[NSBox alloc] initWithFrame:NSMakeRect(180,NSHeight(content.bounds)-150,90,40)];
                mark.boxType = NSBoxCustom;
                mark.borderWidth = 0;
                mark.fillColor = [NSColor colorWithSRGBRed:0.91 green:0.25 blue:0.09 alpha:1];
                [content addSubview:mark];
            }
            [window makeKeyAndOrderFront:nil];
            [NSApp activateIgnoringOtherApps:YES];
        });
        [NSTimer scheduledTimerWithTimeInterval:0.03 repeats:YES block:^(NSTimer *timer) {
            if (end.timeIntervalSinceNow <= 0) exit(8);
            if ([NSFileManager.defaultManager fileExistsAtPath:@"return"]) exit(0);
            BOOL front = NSApp.isActive && window.isKeyWindow && NSApp.keyWindow == window &&
                NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier == getpid();
            if (!window.ready && !front) return;
            if (leave && NSEqualRects(expected, display) &&
                [NSFileManager.defaultManager fileExistsAtPath:@"leave-fullscreen"]) {
                if (!front || window.losses || calibrating) exit(10);
                // Only resize this source window. Keep the same app and
                // window number, and never reactivate it to get a pass.
                expected = work;
                [window setFrame:expected display:YES];
            }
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
            if (refresh && scroll && step < 3) {
                NSString *request = [NSString stringWithFormat:@"scroll-%ld",(long)step + 1];
                if ([NSFileManager.defaultManager fileExistsAtPath:request]) {
                    if (front || window.losses != 1) exit(11);
                    step++;
                    CGFloat y = (step % 2) * NSHeight(scroll.contentView.bounds);
                    [scroll.contentView scrollToPoint:NSMakePoint(0,y)];
                    [scroll reflectScrolledClipView:scroll.contentView];
                    [scroll displayIfNeeded];
                    if (NSMinY(scroll.contentView.bounds) != y) exit(12);
                    // Read just the center of the independent scroll view.
                    // Distinguish missing native redraws from an opaque picker.
                    NSRect clip = scroll.contentView.bounds;
                    NSRect sample = NSMakeRect(NSMidX(clip), NSMidY(clip), 2, 2);
                    NSBitmapImageRep *pixels = [scroll.contentView bitmapImageRepForCachingDisplayInRect:sample];
                    if (pixels) [scroll.contentView cacheDisplayInRect:sample toBitmapImageRep:pixels];
                    NSColor *color = [[pixels colorAtX:0 y:0] colorUsingColorSpace:NSColorSpace.sRGBColorSpace];
                    NSString *page = !color ? @"unknown" : color.blueComponent > 0.7 && color.greenComponent < 0.4
                        ? @"blue" : color.greenComponent > 0.6 && color.blueComponent < 0.7 ? @"teal" : @"other";
                    NSString *proof = [NSString stringWithFormat:@"%@ visible=%d", page,
                        (window.occlusionState & NSWindowOcclusionStateVisible) != 0];
                    if (![proof writeToFile:@"peer-color" atomically:YES encoding:NSUTF8StringEncoding error:NULL])
                        exit(5);
                    if (![request writeToFile:@"scrolled" atomically:YES encoding:NSUTF8StringEncoding error:NULL])
                        exit(5);
                }
            }
            if (leave && NSEqualRects(expected, work) &&
                ![NSFileManager.defaultManager fileExistsAtPath:@"left-fullscreen"] &&
                ![@"resized" writeToFile:@"left-fullscreen" atomically:YES encoding:NSUTF8StringEncoding error:NULL])
                exit(5);
            int raw = calibrationKeyCode == kVK_Escape ? window.escapes : calibrationKeyCode == kVK_Return ? window.enters : window.f1;
            if (calibrating && (controlHits || raw)) {
                if (controlHits + raw != 1 || UnregisterEventHotKey(hotkey) != noErr) exit(7);
                NSString *marker = calibrationKeyCode == kVK_Escape ? @"esc-calibration" :
                    calibrationKeyCode == kVK_Return ? @"enter-calibration" : @"f1-calibration";
                NSString *recipient = controlHits ? @"Carbon" : @"window";
                if (calibrationKeyCode == kVK_F1 || raw) {
                    if (RemoveEventHandler(handler) != noErr) exit(7);
                    calibrating = NO;
                } else {
                    calibrationKeyCode = calibrationKeyCode == kVK_Escape ? kVK_Return : kVK_F1;
                    controlHits = 0;
                    EventHotKeyID next = { 'FCal', calibrationKeyCode };
                    if (RegisterEventHotKey(calibrationKeyCode, 0, next, GetApplicationEventTarget(), 0, &hotkey) != noErr)
                        exit(6);
                }
                if (![recipient writeToFile:marker atomically:YES encoding:NSUTF8StringEncoding error:NULL])
                    exit(5);
            }
        }];
        [NSApp run];
        return 9;
    }
}
