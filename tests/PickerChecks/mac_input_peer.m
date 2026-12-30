// Independent AppKit sender, reader and temporary foreground window. Only run
// on an ephemeral GitHub runner. No authorization requests.
#import <AppKit/AppKit.h>
#import <QuartzCore/QuartzCore.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <dispatch/dispatch.h>
#import <unistd.h>

// Only resize our own normal-level window. A borderless window avoids
// changing Spaces or hiding the system menu bar during the fullscreen test.
@interface FlyPinTraySource : NSWindow
@end
@implementation FlyPinTraySource
- (BOOL)canBecomeKeyWindow { return YES; }
- (BOOL)canBecomeMainWindow { return YES; }
- (NSRect)constrainFrameRect:(NSRect)frame toScreen:(NSScreen *)screen { return frame; }
@end

// The only image source for the delivery cases is the window we just made.
// Its two known halves let the receiver verify the crop and all four edges.
static void captureSource(NSWindow *window) {
    if (!CGPreflightScreenCaptureAccess()) exit(20);
    NSInteger number = window.windowNumber;
    [SCShareableContent getShareableContentExcludingDesktopWindows:YES onScreenWindowsOnly:YES
        completionHandler:^(SCShareableContent *content, NSError *error) {
            SCWindow *target = nil;
            for (SCWindow *candidate in content.windows) {
                if (candidate.windowID == number && candidate.owningApplication.processID == getpid()) {
                    target = candidate;
                    break;
                }
            }
            if (!target || error || target.frame.size.width != 800 || target.frame.size.height != 480) exit(21);
            SCContentFilter *filter = [[SCContentFilter alloc] initWithDesktopIndependentWindow:target];
            SCStreamConfiguration *config = [SCStreamConfiguration new];
            config.width = 800;
            config.height = 480;
            config.ignoreShadowsSingleWindow = YES;
            config.showsCursor = NO;
            [SCScreenshotManager captureImageWithFilter:filter configuration:config
                completionHandler:^(CGImageRef image, NSError *failure) {
                    if (!image || failure || CGImageGetWidth(image) != 800 || CGImageGetHeight(image) != 480) exit(22);
                    NSBitmapImageRep *rep = [[NSBitmapImageRep alloc] initWithCGImage:image];
                    NSData *png = [rep representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
                    if (![png writeToFile:@"source.png" atomically:YES]) exit(23);
                    dispatch_async(dispatch_get_main_queue(), ^{
                        if (window.windowNumber != number || !window.isKeyWindow || !NSApp.isActive) exit(24);
                        NSString *ready = [NSString stringWithFormat:@"%d %ld %.0f %.0f", getpid(),
                            (long)number, target.frame.origin.x, target.frame.origin.y];
                        if (![ready writeToFile:@"active" atomically:YES encoding:NSUTF8StringEncoding error:NULL]) exit(25);
                    });
                }];
        }];
}

static int deliverySource(void) {
    [NSApplication sharedApplication];
    if (!CGPreflightScreenCaptureAccess()) return 20;
    [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
    if (NSScreen.screens.count != 1 || NSScreen.mainScreen.frame.size.width < 960 ||
        NSScreen.mainScreen.frame.size.height < 640) return 26;
    FlyPinTraySource *window = [[FlyPinTraySource alloc] initWithContentRect:NSMakeRect(80,80,800,480)
        styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
    window.title = @"FlyPin delivery test";
    window.hasShadow = NO;
    window.backgroundColor = NSColor.blackColor;
    NSView *right = [[NSView alloc] initWithFrame:NSMakeRect(400,0,400,480)];
    right.wantsLayer = YES;
    right.layer.backgroundColor = NSColor.whiteColor.CGColor;
    [window.contentView addSubview:right];
    NSDate *end = [NSDate dateWithTimeIntervalSinceNow:24];
    __block BOOL started = NO, lost = NO;
    dispatch_async(dispatch_get_main_queue(), ^{
        [window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
        [window display];
    });
    [NSTimer scheduledTimerWithTimeInterval:0.04 repeats:YES block:^(NSTimer *timer) {
        if (end.timeIntervalSinceNow <= 0) exit(8);
        NSFileManager *files = NSFileManager.defaultManager;
        if ([files fileExistsAtPath:@"return"]) exit(0);
        BOOL front = NSApp.isActive && window.isKeyWindow &&
            NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier == getpid();
        if (!started && front) {
            started = YES;
            dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 300 * NSEC_PER_MSEC), dispatch_get_main_queue(),
                ^{ captureSource(window); });
        }
        if (![files fileExistsAtPath:@"active"]) return;
        if (!front) lost = YES;
        if (lost && front && [files fileExistsAtPath:@"delivered"] && ![files fileExistsAtPath:@"refocused"])
            [@"ok" writeToFile:@"refocused" atomically:YES encoding:NSUTF8StringEncoding error:NULL];
    }];
    [NSApp run];
    return 9;
}

static int trayWindow(void) {
    [NSApplication sharedApplication];
    [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
    NSRect screen = NSScreen.mainScreen.frame;
    NSRect ordinary = NSIntegralRect(NSMakeRect(NSMidX(screen) - 160, NSMidY(screen) - 90, 320, 180));
    FlyPinTraySource *window = [[FlyPinTraySource alloc] initWithContentRect:ordinary
        styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
    window.title = @"FlyPin tray test source";
    window.hasShadow = NO;
    window.backgroundColor = NSColor.systemTealColor;
    NSDate *end = [NSDate dateWithTimeIntervalSinceNow:16];
    __block int phase = 0;
    dispatch_async(dispatch_get_main_queue(), ^{
        [window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
    });
    [NSTimer scheduledTimerWithTimeInterval:0.05 repeats:YES block:^(NSTimer *timer) {
        if (end.timeIntervalSinceNow <= 0) exit(8);
        NSFileManager *files = NSFileManager.defaultManager;
        if ([files fileExistsAtPath:@"return"]) exit(phase == 3 ? 0 : 9);
        BOOL front = NSApp.isActive && window.isKeyWindow &&
            NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier == getpid();
        if (!front && phase != 0) exit(10);
        if (!front) return;
        if (phase == 0) {
            NSString *pid = [NSString stringWithFormat:@"%d", getpid()];
            if (![pid writeToFile:@"active" atomically:YES encoding:NSUTF8StringEncoding error:NULL]) exit(9);
            phase = 1;
        } else if (phase == 1 && [files fileExistsAtPath:@"cover"]) {
            [window setFrame:screen display:YES];
            phase = 2;
        } else if (phase == 2 && [files fileExistsAtPath:@"restore"]) {
            [window setFrame:ordinary display:YES];
            if (!NSEqualRects(window.frame, ordinary)) exit(11);
            if (![@"active" writeToFile:@"restored" atomically:YES encoding:NSUTF8StringEncoding error:NULL]) exit(9);
            phase = 3;
        }
    }];
    [NSApp run];
    return 9;
}

static int focusWindow(void) {
    [NSApplication sharedApplication];
    [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
    NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(80, 80, 300, 150)
        styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
    window.title = @"FlyPin focus peer";
    NSDate *end = [NSDate dateWithTimeIntervalSinceNow:6];
    dispatch_async(dispatch_get_main_queue(), ^{
        [window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
    });
    [NSTimer scheduledTimerWithTimeInterval:0.05 repeats:YES block:^(NSTimer *timer) {
        if (end.timeIntervalSinceNow <= 0) exit(8);
        if (![NSApp isActive] || ![window isKeyWindow]) return;
        if (![[NSFileManager defaultManager] fileExistsAtPath:@"active"])
            [@"active" writeToFile:@"active" atomically:YES encoding:NSUTF8StringEncoding error:NULL];
        if ([[NSFileManager defaultManager] fileExistsAtPath:@"return"]) exit(0);
    }];
    [NSApp run];
    return 9;
}

int main(int argc, char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        if (argc != 3 || geteuid() == 0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"]) return 2;
        NSString *op = [NSString stringWithUTF8String:argv[1]];
        NSString *value = [NSString stringWithUTF8String:argv[2]];
        if ([op isEqual:@"focus"]) return focusWindow();
        if ([op isEqual:@"tray-window"]) return trayWindow();
        if ([op isEqual:@"delivery-source"]) return deliverySource();
        NSPasteboard *board = [NSPasteboard generalPasteboard];
        if ([op isEqual:@"read-text"]) {
            NSString *text = [board stringForType:NSPasteboardTypeString];
            return [text isEqual:value] && ![board canReadObjectForClasses:@[NSImage.class] options:@{}] ? 0 : 3;
        }
        if ([op isEqual:@"read-image"]) {
            if ([board stringForType:NSPasteboardTypeString] != nil) return 4;
            NSData *image = [board dataForType:NSPasteboardTypePNG] ?: [board dataForType:NSPasteboardTypeTIFF];
            if (!image) return 5;
            NSBitmapImageRep *bitmap = [NSBitmapImageRep imageRepWithData:image];
            NSData *png = [bitmap representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
            return [png writeToFile:value atomically:YES] ? 0 : 5;
        }
        if ([op isEqual:@"check-files"]) {
            // Verify using a separate reader. Use both the raw typed URLs
            // and AppKit's list, without logging any clipboard content.
            NSArray *expected = [value componentsSeparatedByString:@"\n"];
            NSArray *items = [board pasteboardItems];
            NSArray *urls = [board readObjectsForClasses:@[NSURL.class]
                options:@{NSPasteboardURLReadingFileURLsOnlyKey: @YES}];
            NSUInteger typed = 0, exact = 0;
            for (NSPasteboardItem *item in items) {
                NSString *value = [item stringForType:NSPasteboardTypeFileURL];
                if (!value.length) continue;
                NSURL *url = [NSURL URLWithString:value];
                if (url.isFileURL && typed < expected.count && [url.path isEqual:expected[typed]]) exact++;
                typed++;
            }
            printf("::notice title=AppKit URL reader::expected=%lu items=%lu typed=%lu exact=%lu read=%lu\n",
                (unsigned long)expected.count, (unsigned long)items.count,
                (unsigned long)typed, (unsigned long)exact, (unsigned long)urls.count);
            if (urls.count != expected.count) return (int)(10 + MIN(urls.count, 3));
            for (NSUInteger i = 0; i < urls.count; i++)
                if (![[urls[i] path] isEqual:expected[i]]) return 14;
            return 0;
        }
        [board clearContents];
        BOOL written = NO;
        if ([op isEqual:@"write-text"]) {
            written = [board setString:value forType:NSPasteboardTypeString];
        } else if ([op isEqual:@"alpha"]) {
            NSImage *image = [[NSImage alloc] initWithContentsOfFile:value];
            if (image) written = [board writeObjects:@[image]];
        } else if ([op isEqual:@"file"] || [op isEqual:@"multi"] || [op isEqual:@"folder"] ||
                   [op isEqual:@"live-files"]) {
            NSMutableArray *files = [NSMutableArray array];
            for (NSString *path in [value componentsSeparatedByString:@"\n"]) {
                if (![[NSFileManager defaultManager] fileExistsAtPath:path]) return 6;
                NSURL *url = [NSURL fileURLWithPath:path];
                if ([op isEqual:@"live-files"]) {
                    NSPasteboardItem *item = [[NSPasteboardItem alloc] init];
                    if (![item setString:url.absoluteString forType:NSPasteboardTypeFileURL]) return 6;
                    [files addObject:item];
                } else {
                    [files addObject:url];
                }
            }
            written = [board writeObjects:files];
            if (written && [op isEqual:@"live-files"]) {
                // Like Finder, remain available while the other processes
                // request the items. Never republish after the handshake.
                NSInteger change = board.changeCount;
                if (![@"active" writeToFile:@"active" atomically:YES encoding:NSUTF8StringEncoding error:NULL]) return 9;
                NSDate *end = [NSDate dateWithTimeIntervalSinceNow:18];
                while (![[NSFileManager defaultManager] fileExistsAtPath:@"return"]) {
                    if (end.timeIntervalSinceNow <= 0) return 8;
                    [[NSRunLoop currentRunLoop] runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
                }
                if (board.changeCount != change) return 10;
            }
        }
        return written ? 0 : 7;
    }
}
