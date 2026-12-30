// Private, ordinary level-zero windows. FlyPin must see a foreign process,
// keep the same window number on a move and reject a replacement at the old rect.
#import <AppKit/AppKit.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

@interface FlyPinOriginSample : NSView
@property(nonatomic) int imageKind;
@end

static void paint(NSRect area, unsigned rgb) {
    [[NSColor colorWithSRGBRed:(rgb>>16)/255.0 green:((rgb>>8)&255)/255.0
                          blue:(rgb&255)/255.0 alpha:1] setFill];
    [NSBezierPath fillRect:area];
}
@implementation FlyPinOriginSample
- (BOOL)isFlipped { return YES; }
- (void)drawRect:(NSRect)dirty {
    paint(self.bounds, self.imageKind==0 ? 0xda33c4 : 0x184460);
    if (self.imageKind==1) paint(NSMakeRect(24,24,224,128),0x2266bb);
    if (self.imageKind==2) {
        paint(NSMakeRect(24,24,76,46),0xed4435);
        paint(NSMakeRect(100,24,148,46),0x27c668);
        paint(NSMakeRect(24,70,76,82),0x2766de);
        paint(NSMakeRect(100,70,148,82),0xf5c628);
    }
}
@end

static NSWindow *original, *backdrop, *current, *obstruction;
static NSRect first, second;
static NSWindow *sample(NSRect box,int kind) {
    if (!NSContainsRect(NSScreen.mainScreen.visibleFrame,box)) exit(4);
    NSWindow *w=[[NSWindow alloc] initWithContentRect:box styleMask:NSWindowStyleMaskBorderless
                                            backing:NSBackingStoreBuffered defer:NO];
    [w setReleasedWhenClosed:NO];
    w.hasShadow=NO;
    w.animationBehavior=NSWindowAnimationBehaviorNone;
    if (w.level!=0) exit(6);
    FlyPinOriginSample *content=[[FlyPinOriginSample alloc] initWithFrame:NSMakeRect(0,0,box.size.width,box.size.height)];
    content.imageKind=kind;
    w.contentView=content;
    [w orderFrontRegardless];
    [w display];
    return w;
}

static void command(NSString *name) {
    if ([name isEqualToString:@"ready"]) {
        backdrop=sample(first,0);
        original=sample(first,1);
    } else if ([name isEqualToString:@"new"]) {
        current=sample(second,1);
    } else if ([name isEqualToString:@"covered"]) {
        obstruction=sample(NSMakeRect(first.origin.x+92,first.origin.y+70,60,42),0);
    } else if ([name isEqualToString:@"closed"]) {
        [original close];
        original=nil;
    } else if ([name isEqualToString:@"move"] || [name isEqualToString:@"fresh"]) {
        if (current) {
            [original close];
            original=nil;
        } else {
            current=original;
            [current setFrame:second display:YES animate:NO];
        }
        ((FlyPinOriginSample *)current.contentView).imageKind=2;
        [current.contentView setNeedsDisplay:YES];
        [current orderFrontRegardless];
        [current display];
    } else exit(5);
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW,120*NSEC_PER_MSEC),dispatch_get_main_queue(),^{
        printf("%s %ld %ld %ld %ld\n",name.UTF8String,(long)original.windowNumber,
            (long)current.windowNumber,(long)backdrop.windowNumber,(long)obstruction.windowNumber);
        fflush(stdout);
    });
}

int main(int argc,char **argv) {
    @autoreleasepool {
        if (argc!=5 || geteuid()==0 || !getenv("FLYPIN_CI_MAC_ORIGIN") ||
            strcmp(getenv("FLYPIN_CI_MAC_ORIGIN"),"native")) return 2;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
        if (NSScreen.screens.count!=1) return 3;
        CGFloat h=NSScreen.mainScreen.frame.size.height;
        first=NSMakeRect(atoi(argv[1]),h-atoi(argv[2])-176,272,176);
        second=NSMakeRect(atoi(argv[3]),h-atoi(argv[4])-176,272,176);
        dispatch_async(dispatch_get_main_queue(),^{ command(@"ready"); });
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
            char line[24];
            while (fgets(line,sizeof line,stdin)) {
                @autoreleasepool {
                    NSString *name=[[NSString stringWithUTF8String:line]
                        stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
                    dispatch_async(dispatch_get_main_queue(),^{ command(name); });
                }
            }
            dispatch_async(dispatch_get_main_queue(),^{ [NSApp terminate:nil]; });
        });
        [NSApp run];
    }
    return 0;
}
