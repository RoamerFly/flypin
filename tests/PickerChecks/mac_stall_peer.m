// Fixed AppKit pixels and an independent AVAudioEngine. The encoder is
// supplied by ScreenCaptureKit, never by this test player's sample buffer.
#import <Cocoa/Cocoa.h>
#include <unistd.h>

extern int ClockStart(const char *);
extern double ClockTime(void);
extern void ClockStop(void);

int main(int argc,char **argv) {
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        if (argc!=2 || geteuid()==0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"]) return 2;
        NSApplication *app=NSApplication.sharedApplication;
        [app setActivationPolicy:NSApplicationActivationPolicyAccessory];
        NSScreen *display=NSScreen.screens.firstObject;
        NSRect bounds=display.frame;
        if (NSScreen.screens.count!=1 || !NSEqualPoints(bounds.origin,NSZeroPoint) ||
            bounds.size.width<800 || bounds.size.height<600 || display.backingScaleFactor!=1) return 3;
        NSRect rect=NSMakeRect(100,bounds.size.height-420,500,300);
        NSWindow *window=[[NSWindow alloc] initWithContentRect:rect styleMask:NSWindowStyleMaskBorderless
            backing:NSBackingStoreBuffered defer:NO];
        window.level=NSFloatingWindowLevel;
        window.opaque=YES;
        window.backgroundColor=NSColor.blueColor;
        [window orderFrontRegardless];
        [window display];
        if (!ClockStart(argv[1])) return 4;
        void (^report)(const char *)=^(const char *stage){
            if (!NSEqualRects(window.frame,rect) || !window.isVisible || ClockTime()<=0) exit(5);
            printf("%s %.0f %.0f %.4f\n",stage,bounds.size.width,bounds.size.height,ClockTime());
            fflush(stdout);
        };
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW,NSEC_PER_SEC),dispatch_get_main_queue(),^{
            report("blue");
            dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
                if (getchar()=='g') {
                    dispatch_sync(dispatch_get_main_queue(),^{
                        window.backgroundColor=NSColor.greenColor;
                        [window display];
                        report("green");
                    });
                    getchar();
                }
                dispatch_async(dispatch_get_main_queue(),^{
                    ClockStop();
                    [app terminate:nil];
                });
            });
        });
        [app run];
    }
    return 0;
}
