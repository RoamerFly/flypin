// Test only on an isolated runner. No prompts or permission changes.
#import <Cocoa/Cocoa.h>
#import <Carbon/Carbon.h>

static int presses;
static NSWindow *recipient;
static int clicks;

static void check(BOOL ok, const char *what) {
    if (!ok) {
        fprintf(stderr, "FAIL %s\n", what);
        exit(1);
    }
}

static OSStatus hotkey(EventHandlerCallRef next, EventRef event, void *context) {
    EventHotKeyID key;
    if (GetEventParameter(event, kEventParamDirectObject, typeEventHotKeyID,
                          NULL, sizeof(key), NULL, &key) != noErr ||
        key.signature != 'FPin' || key.id != 1) return eventNotHandledErr;
    presses++;
    return noErr;
}

static void pump(double seconds) {
    NSDate *end = [NSDate dateWithTimeIntervalSinceNow:seconds];
    while (end.timeIntervalSinceNow > 0) {
        NSEvent *event = [NSApp nextEventMatchingMask:NSEventMaskAny untilDate:end
                                               inMode:NSDefaultRunLoopMode dequeue:YES];
        if (event.type == NSEventTypeLeftMouseDown) {
            clicks++;
            recipient = event.window;
        }
        if (event) [NSApp sendEvent:event];
    }
}

static void post(CGEventRef event) {
    check(event != NULL, "event creation");
    CGEventPost(kCGHIDEventTap, event);
    CFRelease(event);
}

static void testKey(void) {
    EventTypeSpec spec = {kEventClassKeyboard, kEventHotKeyPressed};
    EventHandlerRef handler;
    check(InstallApplicationEventHandler(hotkey, 1, &spec, NULL, &handler) == noErr, "handler");
    EventHotKeyRef ref;
    EventHotKeyID key = {'FPin', 1};
    check(RegisterEventHotKey(kVK_F1, 0, key, GetApplicationEventTarget(), 0, &ref) == noErr, "register");
    post(CGEventCreateKeyboardEvent(NULL, kVK_F1, true));
    post(CGEventCreateKeyboardEvent(NULL, kVK_F1, false));
    pump(0.6);
    check(presses == 1, "expected one F1 event");
    check(UnregisterEventHotKey(ref) == noErr, "unregister");
    RemoveEventHandler(handler);
    puts("P01 PASS synthesized F1 delivered once through Carbon");
}

static void click(NSWindow *expected, CGPoint point) {
    clicks = 0;
    recipient = nil;
    post(CGEventCreateMouseEvent(NULL, kCGEventMouseMoved, point, kCGMouseButtonLeft));
    post(CGEventCreateMouseEvent(NULL, kCGEventLeftMouseDown, point, kCGMouseButtonLeft));
    post(CGEventCreateMouseEvent(NULL, kCGEventLeftMouseUp, point, kCGMouseButtonLeft));
    pump(0.45);
    check(clicks == 1 && recipient == expected, "click recipient");
}

static void testClick(void) {
    NSRect area = NSMakeRect(150, 150, 200, 120);
    NSWindow *base = [[NSWindow alloc] initWithContentRect:area styleMask:NSWindowStyleMaskBorderless
                                                  backing:NSBackingStoreBuffered defer:NO];
    NSPanel *pin = [[NSPanel alloc] initWithContentRect:area styleMask:NSWindowStyleMaskBorderless
                                                backing:NSBackingStoreBuffered defer:NO];
    pin.hidesOnDeactivate = NO;
    pin.level = NSFloatingWindowLevel;
    [base orderFrontRegardless];
    [pin orderFrontRegardless];
    CGPoint point = CGPointMake(NSMidX(area), NSMaxY(NSScreen.screens.firstObject.frame)-NSMidY(area));
    for (int step = 0; step < 3; step++) {
        pin.ignoresMouseEvents = step == 1;
        pump(0.25);
        click(step == 1 ? base : pin, point);
    }
    puts("P03 PASS mouse delivery pin -> underlying window -> pin");
}

int main(void) {
    @autoreleasepool {
        if (!getenv("GITHUB_ACTIONS")) return 2;
        if (!CGPreflightPostEventAccess()) {
            puts("P01 P03 BLOCKED event posting permission unavailable");
            return 0;
        }
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        [NSApp finishLaunching];
        [NSApp activateIgnoringOtherApps:YES];
        pump(0.5);
        testKey();
        testClick();
    }
    return 0;
}
