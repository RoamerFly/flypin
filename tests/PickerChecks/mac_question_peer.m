// A local WKWebView with real scrolling and independent window/key accounting.
// No page loads outside this HTML string and no global input monitors.
#import <AppKit/AppKit.h>
#import <WebKit/WebKit.h>
#include <unistd.h>

@interface QuestionSource : NSWindow
@property BOOL ready;
@property int losses, keys, clicks, wheels;
@end
@implementation QuestionSource
- (BOOL)canBecomeKeyWindow { return YES; }
- (BOOL)canBecomeMainWindow { return YES; }
- (NSRect)constrainFrameRect:(NSRect)rect toScreen:(NSScreen *)screen { return rect; }
- (void)resignKeyWindow {
    if (self.ready) self.losses++;
    [super resignKeyWindow];
}
- (void)sendEvent:(NSEvent *)event {
    if (event.window == self) {
        if (event.type == NSEventTypeKeyDown) self.keys++;
        if (event.type == NSEventTypeLeftMouseDown) self.clicks++;
        if (event.type == NSEventTypeScrollWheel && event.scrollingDeltaY != 0) self.wheels++;
    }
    [super sendEvent:event];
}
@end

int main(int argc,char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        if (argc != 2 || geteuid() == 0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"]) return 2;
        NSString *name = [NSString stringWithUTF8String:argv[1]];
        BOOL full = [name isEqual:@"status-question-full"];
        if (![name isEqual:env[@"FLYPIN_CI_STATUS_CASE"]] ||
            (!full && ![name isEqual:@"status-question-web"] && ![name isEqual:@"status-question-chat"])) return 2;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        NSScreen *screen = NSScreen.mainScreen;
        NSRect display = screen.frame, work = screen.visibleFrame;
        if (NSScreen.screens.count != 1 || !NSEqualPoints(display.origin, NSZeroPoint) ||
            !NSContainsRect(display,work) || NSEqualRects(display,work) || work.size.width < 900 ||
            work.size.height < 560) return 3;
        __block NSRect expected = full ? display : work;
        QuestionSource *window = [[QuestionSource alloc] initWithContentRect:NSMakeRect(95,85,590,360)
            styleMask:full ? NSWindowStyleMaskBorderless : (NSWindowStyleMaskTitled|NSWindowStyleMaskResizable)
            backing:NSBackingStoreBuffered defer:NO];
        window.title = @"FlyPin local WebKit fixture";
        window.hasShadow = NO;
        WKWebViewConfiguration *config = [WKWebViewConfiguration new];
        config.websiteDataStore = WKWebsiteDataStore.nonPersistentDataStore;
        WKWebView *web = [[WKWebView alloc] initWithFrame:window.contentView.bounds configuration:config];
        window.contentView = web;
        [web loadHTMLString:@"<!doctype html><meta charset='utf-8'>"
             "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'\">"
             "<style>body{margin:0;background:rgb(46,184,145);color:#142239;font:24px sans-serif}"
             "main{margin-left:420px;height:12000px;background:repeating-linear-gradient(white,#ceefdf 110px)}</style>"
             "<main>FlyPin local scrolling document</main><script>"
             "let keys=0;function log(){document.title='FlyPin|'+Math.round(scrollY)+'|'+keys}"
             "addEventListener('scroll',log);addEventListener('keydown',()=>{keys++;log()}); log()</script>"
             baseURL:nil];
        dispatch_async(dispatch_get_main_queue(), ^{
            [window setFrame:expected display:YES];
            [window makeFirstResponder:web];
            [window makeKeyAndOrderFront:nil];
            [NSApp activateIgnoringOtherApps:YES];
        });
        NSDate *end = [NSDate dateWithTimeIntervalSinceNow:113];
        __block BOOL staged = NO;
        [NSTimer scheduledTimerWithTimeInterval:0.04 repeats:YES block:^(NSTimer *timer) {
            NSFileManager *files = NSFileManager.defaultManager;
            if ([files fileExistsAtPath:@"return"]) exit(0);
            if (end.timeIntervalSinceNow <= 0) exit(8);
            BOOL front = NSApp.isActive && window.isKeyWindow && NSApp.keyWindow == window &&
                NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier == getpid();
            NSArray *parts = [web.title componentsSeparatedByString:@"|"];
            if (!window.ready && (!front || web.loading || parts.count!=3)) return;
            if (parts.count!=3 || ![parts[0] isEqual:@"FlyPin"] || !window.isVisible ||
                !NSEqualRects(display,screen.frame) || !NSEqualRects(work,screen.visibleFrame) ||
                !NSEqualRects(expected,window.frame)) exit(4);
            window.ready = YES;
            // Only establish the requested starting focus before any F1.
            // Never reactivate the source to make a cancellation succeed.
            if (!staged && [name isEqual:@"status-question-web"] && [files fileExistsAtPath:@"stage-web"]) {
                staged = YES;
                [window makeKeyAndOrderFront:nil];
                [NSApp activateIgnoringOtherApps:YES];
                return;
            }
            if (full && NSEqualRects(expected,display) && [files fileExistsAtPath:@"leave-web"]) {
                if (!front || window.losses != 0) exit(7);
                expected = work;
                [window setFrame:expected display:YES];
                return;
            }
            NSRect safe = NSInsetRect(NSIntersectionRect(work,[window contentRectForFrameRect:window.frame]),24,24);
            NSString *state = [NSString stringWithFormat:@"%ld %d %d %d %d %d %d %d %d %.0f %.0f %.0f %.0f",
                (long)window.windowNumber,front,window.losses,window.keys,window.clicks,window.wheels,
                [parts[1] intValue],[parts[2] intValue],NSEqualRects(expected,display),
                ceil(NSMinX(safe)),ceil(NSMaxY(display)-NSMaxY(safe)),floor(NSMaxX(safe)),floor(NSMaxY(display)-NSMinY(safe))];
            if (![state writeToFile:@"state" atomically:YES encoding:NSUTF8StringEncoding error:NULL]) exit(5);
        }];
        [NSApp run];
    }
    return 9;
}
