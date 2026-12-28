#import <Cocoa/Cocoa.h>
#import <math.h>

// AppKit returns bottom-left screen coordinates. The probe publishes the
// independent, top-left reference rectangles expected from the AX worker.
static void rect(NSRect r) {
    double height = NSScreen.screens.firstObject.frame.size.height;
    double left = floor(NSMinX(r)), top = floor(height - NSMaxY(r));
    printf(" %.0f %.0f %.0f %.0f", left, top,
           ceil(NSMaxX(r)) - left, ceil(height - NSMinY(r)) - top);
}

int main(void) {
    @autoreleasepool {
        NSApplication *app = NSApplication.sharedApplication;
        [app setActivationPolicy:NSApplicationActivationPolicyAccessory];
        NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,410,240)
            styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
        window.title = @"FlyPin AX test";
        NSButton *button = [NSButton buttonWithTitle:@"选择" target:nil action:NULL];
        button.bezelStyle = NSBezelStyleRegularSquare;
        button.frame = NSMakeRect(76,84,180,50);
        [window.contentView addSubview:button];
        [window center];
        [window orderFrontRegardless];
        [window display];
        dispatch_async(dispatch_get_main_queue(), ^{
            printf("%ld", (long)window.windowNumber);
            rect(window.frame);
            rect(button.accessibilityFrame);
            printf("\n");
            fflush(stdout);
        });
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
            if (getchar() == 'm') {
                dispatch_sync(dispatch_get_main_queue(), ^{
                    NSPoint p = window.frame.origin;
                    [window setFrameOrigin:NSMakePoint(p.x + 35, p.y + 16)];
                    puts("moved");
                    fflush(stdout);
                });
                getchar();
            }
            dispatch_async(dispatch_get_main_queue(), ^{ [app terminate:nil]; });
        });
        [app run];
    }
    return 0;
}
