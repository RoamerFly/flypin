// Independent AppKit sender, reader and temporary foreground window. Only run
// on an ephemeral GitHub runner. No accessibility or screen recording grant.
#import <AppKit/AppKit.h>
#import <dispatch/dispatch.h>
#import <unistd.h>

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
            // A new process must still see the file URLs after the sender has
            // exited. Check order as well as count, without logging any paths.
            NSArray *expected = [value componentsSeparatedByString:@"\n"];
            NSArray *items = [board pasteboardItems];
            NSArray *urls = [board readObjectsForClasses:@[NSURL.class]
                options:@{NSPasteboardURLReadingFileURLsOnlyKey: @YES}];
            NSUInteger typed = 0;
            for (NSPasteboardItem *item in items)
                if ([item stringForType:NSPasteboardTypeFileURL].length > 0) typed++;
            printf("AppKit expected=%lu items=%lu file-url=%lu read=%lu\n",
                (unsigned long)expected.count, (unsigned long)items.count,
                (unsigned long)typed, (unsigned long)urls.count);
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
                   [op isEqual:@"explicit-files"]) {
            NSMutableArray *files = [NSMutableArray array];
            for (NSString *path in [value componentsSeparatedByString:@"\n"]) {
                if (![[NSFileManager defaultManager] fileExistsAtPath:path]) return 6;
                NSURL *url = [NSURL fileURLWithPath:path];
                if ([op isEqual:@"explicit-files"]) {
                    NSPasteboardItem *item = [[NSPasteboardItem alloc] init];
                    if (![item setString:url.absoluteString forType:NSPasteboardTypeFileURL]) return 6;
                    [files addObject:item];
                } else {
                    [files addObject:url];
                }
            }
            written = [board writeObjects:files];
        }
        return written ? 0 : 7;
    }
}
