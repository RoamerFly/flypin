// Ordinary level-zero foreign windows on the disposable portrait display.
#import <AppKit/AppKit.h>
#import <unistd.h>

@interface MultiSwatch : NSView
@property(nonatomic) BOOL moved;
@end
@implementation MultiSwatch
- (void)drawRect:(NSRect)dirty {
    [(self.moved ? NSColor.redColor : NSColor.blueColor) setFill];
    NSRectFill(self.bounds);
    [NSColor.greenColor setFill];
    NSRectFill(NSMakeRect(128,0,100,self.bounds.size.height));
}
@end

static NSWindow *target, *cover, *backdrop;
static NSRect initial, moved;
static NSInteger number;
static BOOL retakeChange, liveFocus, liveMulti;

static NSWindow *make(NSRect frame, BOOL decorated) {
    NSWindowStyleMask style = decorated ? NSWindowStyleMaskTitled | NSWindowStyleMaskMiniaturizable :
                                          NSWindowStyleMaskBorderless;
    NSWindow *window = [[NSWindow alloc] initWithContentRect:frame styleMask:style
                                                    backing:NSBackingStoreBuffered defer:NO];
    window.releasedWhenClosed = NO;
    window.animationBehavior = NSWindowAnimationBehaviorNone;
    window.hasShadow = NO;
    window.backgroundColor = NSColor.magentaColor;
    [window setFrame:frame display:NO];
    if (decorated) {
        window.contentView = [MultiSwatch new];
        if (liveFocus || [NSProcessInfo.processInfo.environment[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"live"])
            window.title = @"FlyPin Live Source";
    }
    [window orderFrontRegardless];
    [window display];
    return window;
}

static void change(NSString *command) {
    if ([command isEqual:@"ready"]) {
        backdrop = make(initial,liveMulti);
        target = make(initial,YES);
        number = target.windowNumber;
        if (liveFocus) [target makeKeyAndOrderFront:nil];
    } else if (liveMulti && [command isEqual:@"sibling"]) {
        NSRect overlap=moved;
        overlap.origin.y+=28;
        [backdrop setFrame:overlap display:YES animate:NO];
        [backdrop makeKeyAndOrderFront:nil];
        [backdrop orderFrontRegardless];
        cover=backdrop;
    } else if (liveFocus && [command isEqual:@"single"]) {
        [backdrop close];
        backdrop=nil;
    } else if (liveFocus && [command isEqual:@"focus"]) {
        printf("focus %d %ld %ld\n",NSApp.isActive,(long)NSApp.keyWindow.windowNumber,
               (long)NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier);
        fflush(stdout);
        return;
    } else if (retakeChange && ([command isEqual:@"main"] || [command isEqual:@"return"])) {
        [target setFrame:[command isEqual:@"main"] ? moved : initial display:YES animate:NO];
        [target orderFrontRegardless];
        [target display];
    } else if ([command isEqual:@"move"]) {
        [target setFrame:moved display:YES animate:NO];
        ((MultiSwatch *)target.contentView).moved = YES;
        [target.contentView setNeedsDisplay:YES];
        [target display];
    } else if ([command isEqual:@"cover"]) {
        cover = make(NSMakeRect(moved.origin.x+96,moved.origin.y+38,70,50),NO);
    } else if ([command isEqual:@"repaint"]) {
        MultiSwatch *view = (MultiSwatch *)target.contentView;
        view.moved = !view.moved;
        [view setNeedsDisplay:YES];
        [target display];
    } else if ([command isEqual:@"resize"]) {
        [cover close];
        cover = nil;
        NSRect larger = moved;
        larger.size.width += 24;
        [target setFrame:larger display:YES animate:NO];
    } else if ([command isEqual:@"minimize"]) {
        [target setFrame:moved display:YES animate:NO];
        [target miniaturize:nil];
    } else if ([command isEqual:@"replace"]) {
        [target close];
        target = make(moved,YES);
    } else exit(5);
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, ([command isEqual:@"minimize"] ? 900 : 220)*NSEC_PER_MSEC),
                   dispatch_get_main_queue(), ^{
        if (retakeChange)
            printf("%s %ld %ld %.0f\n",command.UTF8String,(long)number,(long)target.windowNumber,target.backingScaleFactor);
        else
            printf("%s %ld %ld %ld %d\n",command.UTF8String,(long)number,(long)target.windowNumber,
                   (long)(cover ? cover.windowNumber : 0),target.isMiniaturized);
        fflush(stdout);
    });
}

int main(void) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        liveMulti=[env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"livemulti"];
        liveFocus=liveMulti || [env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"livefocus"];
        retakeChange=[env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"retakechange"] ||
                     [env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"retakecombined"] ||
                     [env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"retakereturn"];
        if (geteuid()==0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![env[@"FLYPIN_NATIVE_PORTRAIT"] isEqual:@"1"] ||
            !(liveFocus || retakeChange || [@[@"live",@"retake"] containsObject:env[@"FLYPIN_MAC_MULTI_ROUTE"] ?: @""]) ||
            ![[env[@"HOME"] lastPathComponent] hasPrefix:@"flypin-multi-"] ||
            ![env[@"HOME"] isEqual:NSFileManager.defaultManager.currentDirectoryPath]) return 2;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:liveFocus ? NSApplicationActivationPolicyRegular : NSApplicationActivationPolicyAccessory];
        if (NSScreen.screens.count!=2) return 3;
        NSScreen *portrait = nil;
        for (NSScreen *screen in NSScreen.screens)
            if (retakeChange ? screen.backingScaleFactor==2 :
                NSEqualSizes(screen.frame.size,NSMakeSize(390,840))) portrait=screen;
        if (!portrait) return 4;
        initial = NSMakeRect(NSMinX(portrait.frame)+38,NSMaxY(portrait.frame)-300,256,190);
        moved = NSMakeRect(NSMinX(portrait.frame)+72,NSMaxY(portrait.frame)-615,256,190);
        if (retakeChange) moved = NSMakeRect(76,NSMaxY(NSScreen.screens.firstObject.frame)-300,256,190);
        dispatch_async(dispatch_get_main_queue(),^{ change(@"ready"); });
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
            char line[24];
            while (fgets(line,sizeof line,stdin)) {
                @autoreleasepool {
                    NSString *request = [[NSString stringWithUTF8String:line] stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
                    dispatch_async(dispatch_get_main_queue(),^{ change(request); });
                }
            }
            dispatch_async(dispatch_get_main_queue(),^{ [NSApp terminate:nil]; });
        });
        [NSApp run];
    }
    return 0;
}
