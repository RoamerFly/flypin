// F05-23. AppKit owns the receiving controls. The sender must remain alive
// until both native paste and paste-special operations have been inspected.
#import <AppKit/AppKit.h>
#import <unistd.h>

static void check(BOOL condition, NSString *message) {
    if (!condition) @throw [NSException exceptionWithName:@"Feedback" reason:message userInfo:nil];
}

static NSString *readFile(NSString *name) {
    return [NSString stringWithContentsOfFile:name encoding:NSUTF8StringEncoding error:NULL];
}

static NSString *textOf(NSTextView *view) {
    return [[view.string stringByReplacingOccurrencesOfString:@"\r\n" withString:@"\n"]
                         stringByReplacingOccurrencesOfString:@"\r" withString:@"\n"];
}

static NSTextAttachment *attachment(NSTextView *view) {
    if (view.textStorage.length != 1 || [view.string characterAtIndex:0] != NSAttachmentCharacter) return nil;
    return [view.textStorage attribute:NSAttachmentAttributeName atIndex:0 effectiveRange:NULL];
}

static NSData *rgba(CGImageRef image, size_t width, size_t height) {
    NSMutableData *data = [NSMutableData dataWithLength:width * height * 4];
    CGColorSpaceRef rgb = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    CGContextRef context = CGBitmapContextCreate(data.mutableBytes, width, height, 8, width * 4, rgb,
        kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big);
    CGColorSpaceRelease(rgb);
    check(context != NULL, @"Cannot create sRGB context");
    CGContextDrawImage(context, CGRectMake(0, 0, width, height), image);
    CGContextRelease(context);
    return data;
}

static size_t verifyPicture(NSTextView *view) {
    NSTextAttachment *item = attachment(view);
    check(item != nil, @"Expected a single inline NSTextAttachment");
    NSData *content = item.fileWrapper.isRegularFile ? item.fileWrapper.regularFileContents : item.contents;
    NSBitmapImageRep *actual = content ? [NSBitmapImageRep imageRepWithData:content] : nil;
    if (!actual) {
        NSImage *image = item.image;
        if (!image && [item.attachmentCell isKindOfClass:NSCell.class])
            image = ((NSCell *)item.attachmentCell).image;
        if (image) actual = [NSBitmapImageRep imageRepWithData:image.TIFFRepresentation];
    }
    NSBitmapImageRep *expected = [NSBitmapImageRep imageRepWithData:[NSData dataWithContentsOfFile:@"expected.png"]];
    NSInteger w = expected.pixelsWide, h = expected.pixelsHigh;
    check(expected.CGImage && actual.CGImage && w == 516 && h > 182 && h < 1000 &&
        actual.pixelsWide == w && actual.pixelsHigh == h,
        [NSString stringWithFormat:@"Attachment size %ldx%ld, reference %ldx%ld",
            (long)actual.pixelsWide, (long)actual.pixelsHigh, (long)w, (long)h]);
    NSData *got = rgba(actual.CGImage, w, h), *reference = rgba(expected.CGImage, w, h);
    const unsigned char *pixels = got.bytes, *ref = reference.bytes;
    for (NSInteger i = 0; i < w * h; i++)
        if (memcmp(pixels + i * 4, ref + i * 4, 3))
            check(NO, [NSString stringWithFormat:@"Embedded RGB mismatch at %ld,%ld", (long)(i % w), (long)(i / w)]);
    unsigned char before[] = {20,60,90}, mark[] = {202,36,48};
    check(!memcmp(pixels + 4 * (42*w + 42), before, 3) && memcmp(pixels + 4 * (42*w + 294), before, 3) &&
          !memcmp(pixels + 4 * (76*w + 62), mark, 3) && !memcmp(pixels + 4 * (76*w + 314), mark, 3),
          @"Incorrect baseline, retake or paired annotations");
    check([[actual representationUsingType:NSBitmapImageFileTypePNG properties:@{}]
        writeToFile:@"embedded.png" atomically:YES], @"Cannot archive embedded image");
    return w * h;
}

static void receive(NSString *mode, NSPasteboard *board) {
    const BOOL text = ![mode isEqual:@"image"], image = ![mode isEqual:@"text"];
    NSString *expected = text ? readFile(@"expected.txt") : @"";
    NSInteger generation = board.changeCount;
    NSArray *types = board.types;
    BOOL hasText = [types containsObject:NSPasteboardTypeString];
    BOOL hasImage = [types containsObject:NSPasteboardTypePNG] || [types containsObject:NSPasteboardTypeTIFF];
    check((!text || expected.length) && hasText == text && hasImage == image,
        [NSString stringWithFormat:@"Offered text=%d image=%d", hasText, hasImage]);
    NSWindow *host = [[NSWindow alloc] initWithContentRect:NSMakeRect(100,100,670,550)
        styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
    host.releasedWhenClosed = NO;
    host.title = @"FlyPin feedback receiver";
    NSTextView *plain = [[NSTextView alloc] initWithFrame:NSMakeRect(0,420,670,130)];
    NSTextView *rich = [[NSTextView alloc] initWithFrame:NSMakeRect(0,0,670,420)];
    plain.importsGraphics = NO;
    plain.richText = NO;
    rich.richText = YES;
    rich.importsGraphics = YES;
    [host.contentView addSubview:plain];
    [host.contentView addSubview:rich];
    [host orderFront:nil];
    check([host makeFirstResponder:plain], @"Plain editor unavailable");
    [plain paste:nil];
    check([textOf(plain) isEqual:expected] && !attachment(plain), @"Plain paste mismatch");
    [textOf(plain) writeToFile:@"plain.txt" atomically:YES encoding:NSUTF8StringEncoding error:NULL];
    check([host makeFirstResponder:rich], @"Rich editor unavailable");
    [rich paste:nil];
    BOOL inlineImage = attachment(rich) != nil;
    size_t count = 0;
    if (inlineImage && image) count = verifyPicture(rich);
    else check(text && [textOf(rich) isEqual:expected],
        [NSString stringWithFormat:@"Rich default paste mismatch length=%lu", (unsigned long)rich.string.length]);
    if (text) {
        rich.string = @"";
        check([rich readSelectionFromPasteboard:board type:NSPasteboardTypeString] &&
              [textOf(rich) isEqual:expected] && !attachment(rich), @"Rich text paste-special mismatch");
    }
    NSString *chosen = @"none";
    if (image) {
        for (NSString *type in @[NSPasteboardTypeTIFF, NSPasteboardTypePNG]) {
            if (![types containsObject:type]) continue;
            rich.string = @"";
            if (![rich readSelectionFromPasteboard:board type:type] || !attachment(rich)) continue;
            count = verifyPicture(rich);
            chosen = type;
            break;
        }
        check(![chosen isEqual:@"none"], [NSString stringWithFormat:
            @"Native image paste-special unavailable, rich default=%@ PNG=%d TIFF=%d",
            inlineImage ? @"image" : @"text", [types containsObject:NSPasteboardTypePNG],
            [types containsObject:NSPasteboardTypeTIFF]]);
    }
    check(board.changeCount == generation, @"Pasteboard changed during paste");
    printf("plain=%lu rich=%s specialText=%d specialImage=%s RGB=%zu dates, note, %s\n",
        (unsigned long)textOf(plain).length, inlineImage ? "attachment" : "text", text,
        chosen.UTF8String, count, image ? "left baseline, right retake, two marks" : "no difference");
    [host close];
}

int main(int argc, char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        NSString *mode = env[@"FLYPIN_FEEDBACK_MODE"], *root = env[@"FLYPIN_FEEDBACK_ROOT"];
        if (argc != 1 || geteuid() == 0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![root.stringByDeletingLastPathComponent isEqual:env[@"RUNNER_TEMP"]] ||
            ![root.lastPathComponent hasPrefix:@"flypin-feedback-"] ||
            ![root isEqual:NSFileManager.defaultManager.currentDirectoryPath] ||
            ![@[@"both",@"image",@"text"] containsObject:mode]) return 2;
        @try {
            [NSApplication sharedApplication];
            [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
            [NSApp finishLaunching];
            NSPasteboard *board = NSPasteboard.generalPasteboard;
            NSInteger before = board.changeCount;
            check([[@(getpid()) stringValue] writeToFile:@"receiver" atomically:YES
                encoding:NSUTF8StringEncoding error:NULL], @"Receiver handshake failed");
            NSDate *deadline = [NSDate dateWithTimeIntervalSinceNow:37];
            while (!readFile(@"ready")) {
                check(deadline.timeIntervalSinceNow > 0, @"Sender timeout");
                [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.03]];
            }
            check([readFile(@"ready") hasPrefix:@"Avalonia.Native "] && board.changeCount != before,
                  @"No native clipboard publication");
            receive(mode, board);
            check([@"ok" writeToFile:@"pasted" atomically:YES encoding:NSUTF8StringEncoding error:NULL],
                  @"Could not acknowledge sender");
            return 0;
        } @catch (NSException *error) {
            fprintf(stderr, "%s: %s\n", error.name.UTF8String, error.reason.UTF8String);
            return 1;
        }
    }
}
