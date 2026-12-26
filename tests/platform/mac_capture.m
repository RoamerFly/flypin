#import <Cocoa/Cocoa.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>

static void check(BOOL result, NSString *label) {
    if (!result) {
        NSLog(@"FAIL %@", label);
        exit(1);
    }
}

static void untilReady(BOOL (^done)(void)) {
    NSDate *limit = [NSDate dateWithTimeIntervalSinceNow:12];
    while (!done() && limit.timeIntervalSinceNow > 0)
        [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.02]];
    check(done(), @"Window capture timed out");
}

static void sample(NSWindow *window) {
    __block SCWindow *target = nil;
    __block BOOL listed = NO;
    NSInteger number = window.windowNumber;
    [SCShareableContent getShareableContentExcludingDesktopWindows:YES onScreenWindowsOnly:YES
        completionHandler:^(SCShareableContent *list, NSError *error) {
            dispatch_async(dispatch_get_main_queue(), ^{
                check(list != nil, error.localizedDescription);
                for (SCWindow *item in list.windows)
                    if (item.windowID == number) target = item;
                listed = YES;
            });
        }];
    untilReady(^BOOL{ return listed; });
    check(target != nil, @"Test window missing");
    NSRect expected = window.frame;
    check(target.frame.origin.x == expected.origin.x &&
          target.frame.origin.y == NSMaxY(NSScreen.screens.firstObject.frame) - NSMaxY(expected),
          @"Window position mismatch");
    SCContentFilter *filter = [[SCContentFilter alloc] initWithDesktopIndependentWindow:target];
    SCStreamConfiguration *config = [SCStreamConfiguration new];
    config.width = 320;
    config.height = 160;
    config.showsCursor = NO;
    config.ignoreShadowsSingleWindow = YES;
    __block BOOL finished = NO;
    [SCScreenshotManager captureImageWithFilter:filter configuration:config
        completionHandler:^(CGImageRef image, NSError *error) {
            check(image != NULL, error.localizedDescription);
            check(CGImageGetWidth(image) == 320 && CGImageGetHeight(image) == 160, @"Wrong dimensions");
            unsigned char *bytes = calloc(320*160, 4);
            CGColorSpaceRef space = CGColorSpaceCreateDeviceRGB();
            CGContextRef context = CGBitmapContextCreate(bytes, 320, 160, 8, 1280, space,
                kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big);
            check(context != NULL, @"Bitmap allocation failed");
            CGContextDrawImage(context, CGRectMake(0, 0, 320, 160), image);
            unsigned mismatches = 0;
            for (int i = 0; i < 320*160; i++) {
                int expectedValue = (i % 320 < 160) ? 0 : 255;
                for (int c = 0; c < 3; c++)
                    if (abs(bytes[4*i+c]-expectedValue) > 2) { mismatches++; break; }
            }
            CGContextRelease(context);
            CGColorSpaceRelease(space);
            free(bytes);
            check(mismatches == 0, [NSString stringWithFormat:@"%u pixel mismatches", mismatches]);
            dispatch_async(dispatch_get_main_queue(), ^{ finished = YES; });
        }];
    untilReady(^BOOL{ return finished; });
    printf("P02 PASS ScreenCaptureKit 51200 pixels at %.0f,%.0f\n", expected.origin.x, expected.origin.y);
}

int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        [NSApp finishLaunching];
        check(CGPreflightScreenCaptureAccess(), @"Screen access unavailable");
        NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(80,60,320,160)
            styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        window.hasShadow = NO;
        window.backgroundColor = NSColor.blackColor;
        NSView *right = [[NSView alloc] initWithFrame:NSMakeRect(160,0,160,160)];
        right.wantsLayer = YES;
        right.layer.backgroundColor = NSColor.whiteColor.CGColor;
        [window.contentView addSubview:right];
        [window orderFrontRegardless];
        for (int i = 0; i < 2; i++) {
            if (i) [window setFrameOrigin:NSMakePoint(212,180)];
            [window display];
            [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.4]];
            sample(window);
        }
    }
    return 0;
}
