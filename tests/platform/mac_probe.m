#import <Cocoa/Cocoa.h>
#import <Carbon/Carbon.h>
#import <CoreGraphics/CoreGraphics.h>

static void requireResult(BOOL ok, const char *step) {
    if (!ok) {
        fprintf(stderr, "Failed: %s\n", step);
        exit(1);
    }
}

static void testHotkey(void) {
    EventHotKeyID key = { 'FPin', 1 };
    EventHotKeyRef ref = NULL;
    OSStatus status = RegisterEventHotKey(kVK_F1, 0, key, GetApplicationEventTarget(), 0, &ref);
    if (status != noErr) {
        printf("P01 BLOCKED F1 registration status %d\n", (int)status);
        return;
    }
    requireResult(UnregisterEventHotKey(ref) == noErr, "release F1");
    requireResult(RegisterEventHotKey(kVK_F1, 0, key, GetApplicationEventTarget(), 0, &ref) == noErr,
                  "reacquire F1");
    requireResult(UnregisterEventHotKey(ref) == noErr, "release F1 again");
    puts("P01 PASS register/release/reacquire F1, delivery untested");
}

static void testPanel(void) {
    NSPanel *panel = [[NSPanel alloc] initWithContentRect:NSMakeRect(40, 60, 320, 160)
        styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
    panel.releasedWhenClosed = NO;
    panel.level = NSFloatingWindowLevel;
    panel.ignoresMouseEvents = YES;
    requireResult(panel.ignoresMouseEvents && panel.level == NSFloatingWindowLevel, "panel properties");
    panel.ignoresMouseEvents = NO;
    requireResult(!panel.ignoresMouseEvents, "restore panel interactions");
    [panel close];
    puts("P03 PASS panel properties, actual click routing untested");
}

static void testClipboard(void) {
    NSPasteboard *board = [NSPasteboard pasteboardWithUniqueName];
    NSBitmapImageRep *image = [[NSBitmapImageRep alloc] initWithBitmapDataPlanes:NULL pixelsWide:64
        pixelsHigh:32 bitsPerSample:8 samplesPerPixel:4 hasAlpha:YES isPlanar:NO
        colorSpaceName:NSDeviceRGBColorSpace bitmapFormat:NSBitmapFormatAlphaNonpremultiplied
        bytesPerRow:256 bitsPerPixel:32];
    requireResult(image != nil, "RGBA allocation");
    for (int i = 0; i < 2048; i++)
        memcpy(image.bitmapData + 4*i, "\x20\x80\xff\x80", 4);
    NSData *png = [image representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
    requireResult(png && [board setData:png forType:NSPasteboardTypePNG], "pasteboard write");
    NSData *read = [[NSPasteboard pasteboardWithName:board.name] dataForType:NSPasteboardTypePNG];
    requireResult([read isEqualToData:png], "pasteboard bytes");
    NSTask *reader = [NSTask new];
    reader.executableURL = [NSURL fileURLWithPath:NSProcessInfo.processInfo.arguments.firstObject];
    reader.arguments = @[board.name];
    NSPipe *pipe = [NSPipe pipe];
    reader.standardOutput = pipe;
    requireResult([reader launchAndReturnError:nil], "reader launch");
    NSData *copy = [pipe.fileHandleForReading readDataToEndOfFile];
    [reader waitUntilExit];
    requireResult(reader.terminationStatus == 0 && [copy isEqualToData:png], "cross-process PNG");
    [board releaseGlobally];
    puts("P03 PASS cross-process named pasteboard PNG roundtrip");
}

int main(int argc, char **argv) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        if (argc == 2) {
            NSPasteboard *board = [NSPasteboard pasteboardWithName:@(argv[1])];
            NSData *data = [board dataForType:NSPasteboardTypePNG];
            if (!data) return 1;
            [[NSFileHandle fileHandleWithStandardOutput] writeData:data];
            return 0;
        }
        testHotkey();
        printf("P02 screen permission=%d displays=%lu\n", CGPreflightScreenCaptureAccess(),
               (unsigned long)NSScreen.screens.count);
        for (NSScreen *screen in NSScreen.screens) {
            NSRect rect = NSMakeRect(0, 0, 320, 160);
            NSRect pixels = [screen convertRectToBacking:rect];
            requireResult(NSEqualRects([screen convertRectFromBacking:pixels], rect), "backing coordinates");
            printf("P02 PASS coordinate roundtrip scale=%.2f\n", screen.backingScaleFactor);
        }
        testPanel();
        testClipboard();
    }
    return 0;
}
