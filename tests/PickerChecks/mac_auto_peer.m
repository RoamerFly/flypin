// A separate AppKit document. Only actual scrollWheel: deliveries advance the view.
#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#include <unistd.h>

static NSString *root;
static BOOL sideways;
static int origin=60,events;
static void save(NSString *name,NSString *value) {
    if (![value writeToFile:[root stringByAppendingPathComponent:name] atomically:YES
        encoding:NSUTF8StringEncoding error:NULL]) exit(3);
}
@interface ScrollPeerWindow:NSWindow
@end
@implementation ScrollPeerWindow
- (BOOL)canBecomeKeyWindow { return YES; }
@end
@interface WheelPage:NSView
@end
@implementation WheelPage
- (BOOL)isOpaque { return YES; }
- (BOOL)isFlipped { return YES; }
- (void)drawRect:(NSRect)rect {
    for (int y=0;y<300;y+=4) for (int x=0;x<420;x+=4) {
        uint32_t n=(x+(sideways?origin:0))+719*(y+(sideways?0:origin));
        n=(n^(n>>16))*0x7feb352dU;
        n=(n^(n>>15))*0x846ca68bU;
        [[NSColor colorWithSRGBRed:(n&255)/255. green:((n>>8)&255)/255. blue:((n>>16)&255)/255. alpha:1] setFill];
        NSRectFill(NSMakeRect(x,y,4,4));
    }
}
- (void)scrollWheel:(NSEvent *)event {
    CGEventRef e=event.CGEvent;
    if (!e || event.window!=self.window || event.type!=NSEventTypeScrollWheel || ++events>12) exit(5);
    int dy=(int)CGEventGetIntegerValueField(e,kCGScrollWheelEventDeltaAxis1);
    int dx=(int)CGEventGetIntegerValueField(e,kCGScrollWheelEventDeltaAxis2);
    CGPoint p=CGEventGetLocation(e);
    origin=MAX(0,MIN(120,origin-20*(sideways?dx:dy)));
    self.needsDisplay=YES;
    [self.window display];
    save([NSString stringWithFormat:@"wheel-%d",events],
        [NSString stringWithFormat:@"%ld %d %d %.0f %.0f %d %d",(long)event.window.windowNumber,
        dx,dy,p.x,p.y,origin,NSApp.isActive?1:0]);
}
@end
int main(int argc,const char **argv) {
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        if (argc!=1 || geteuid()==0 || ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] || ![env[@"FLYPIN_CHECK_INCREMENT"] isEqual:@"scroll-auto-mac"] ||
            ![@[@"osx-x64",@"osx-arm64"] containsObject:env[@"RID"]] ||
            ![@[@"up",@"down",@"left",@"covered",@"limited",@"revoked"] containsObject:env[@"FLYPIN_SCROLL_AUTO_MAC"]]) return 2;
        sideways=[env[@"FLYPIN_SCROLL_AUTO_MAC"] isEqual:@"left"];
        root=[NSString stringWithFormat:@"%@/artifacts/parity/%@/scroll-auto-%@",env[@"GITHUB_WORKSPACE"],
            env[@"RID"],env[@"FLYPIN_SCROLL_AUTO_MAC"]];
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        [NSApp finishLaunching];
        NSRect bounds=NSScreen.mainScreen.frame;
        if (NSScreen.screens.count!=1 || NSScreen.mainScreen.backingScaleFactor!=1) return 4;
        NSRect box=NSMakeRect(floor(NSMidX(bounds))-210,floor(NSMidY(bounds))-150,420,300);
        ScrollPeerWindow *page=[[ScrollPeerWindow alloc] initWithContentRect:box styleMask:NSWindowStyleMaskBorderless
            backing:NSBackingStoreBuffered defer:NO];
        page.level=NSNormalWindowLevel;
        page.hasShadow=NO;
        page.contentView=[[WheelPage alloc] initWithFrame:NSMakeRect(0,0,420,300)];
        [page makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
        save(@"ready",[NSString stringWithFormat:@"%ld",(long)page.windowNumber]);
        int deliveries=0;
        pid_t parent=getppid();
        NSDate *deadline=[NSDate dateWithTimeIntervalSinceNow:32];
        while (getppid()==parent && deadline.timeIntervalSinceNow>0) @autoreleasepool {
            if ([NSFileManager.defaultManager fileExistsAtPath:[root stringByAppendingPathComponent:@"stop"]]) return 0;
            NSEvent *event=[NSApp nextEventMatchingMask:NSEventMaskAny untilDate:[NSDate dateWithTimeIntervalSinceNow:.025]
                inMode:NSDefaultRunLoopMode dequeue:YES];
            // Observe NSApplication delivery before the unmodified AppKit dispatch.
            // A wheel with windowNumber 0 can reach the process but never hit the view.
            if (event && event.type==NSEventTypeScrollWheel && deliveries<16) {
                CGEventRef cg=event.CGEvent;
                CGPoint point=cg?CGEventGetLocation(cg):CGPointMake(-1,-1);
                NSPoint local=event.locationInWindow;
                long long dx=cg?CGEventGetIntegerValueField(cg,kCGScrollWheelEventDeltaAxis2):0;
                long long dy=cg?CGEventGetIntegerValueField(cg,kCGScrollWheelEventDeltaAxis1):0;
                deliveries++;
                save([NSString stringWithFormat:@"app-event-%02d",deliveries],
                    [NSString stringWithFormat:@"#%d window=%ld/%ld want=%ld global=%.1f,%.1f local=%.1f,%.1f dxdy=%lld,%lld NSEvent=%.2f,%.2f active=%d",
                        deliveries,(long)event.windowNumber,(long)event.window.windowNumber,(long)page.windowNumber,
                        point.x,point.y,local.x,local.y,dx,dy,event.scrollingDeltaX,event.scrollingDeltaY,NSApp.isActive?1:0]);
            }
            if (event) [NSApp sendEvent:event];
        }
        return 6;
    }
}
