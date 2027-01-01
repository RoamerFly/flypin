// Independent system-audio source and native input for the unmodified ZIP.
#import <Cocoa/Cocoa.h>
#import <ApplicationServices/ApplicationServices.h>
#include <unistd.h>
extern int ClockStart(const char *);
extern double ClockTime(void);
extern void ClockStop(void);

static id attr(AXUIElementRef e, CFStringRef name) {
    CFTypeRef value=NULL;
    if (!e || AXUIElementCopyAttributeValue(e,name,&value)!=kAXErrorSuccess) return nil;
    return CFBridgingRelease(value);
}

static BOOL savePanel(pid_t pid) {
    AXUIElementRef app=AXUIElementCreateApplication(pid);
    id focus=attr(app,kAXFocusedUIElementAttribute);
    CFRelease(app);
    id value=attr((__bridge AXUIElementRef)focus,kAXValueAttribute);
    return [value isKindOfClass:NSString.class] && [value hasPrefix:@"录屏-"];
}

static void mouse(CGEventType kind, CGPoint point) {
    CGEventRef e=CGEventCreateMouseEvent(NULL,kind,point,kCGMouseButtonLeft);
    CGEventSetFlags(e,0);
    CGEventSetIntegerValueField(e,kCGMouseEventClickState,1);
    CGEventPost(kCGHIDEventTap,e);
    CFRelease(e);
    usleep(105000);
}

static void key(int code) {
    for (int down=1;down>=0;down--) {
        CGEventRef e=CGEventCreateKeyboardEvent(NULL,(CGKeyCode)code,down);
        CGEventSetFlags(e,0);
        CGEventPost(kCGHIDEventTap,e);
        CFRelease(e);
        usleep(68000);
    }
}

static NSString *input(NSArray<NSString *> *a) {
    pid_t pid=a[1].intValue;
    NSRunningApplication *target=[NSRunningApplication runningApplicationWithProcessIdentifier:pid];
    if (!target || ![target.executableURL.lastPathComponent isEqual:@"FlyPin.Save"]) return @"no-process";
    if (NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier!=pid) {
        if ([a[0] isEqual:@"find"]) [target activateWithOptions:0];
        return @"background";
    }
    if ([a[0] isEqual:@"save"]) {
        if (!savePanel(pid)) return @"awaiting-save-field";
        key(36);
        return @"ok";
    }
    NSArray *list=CFBridgingRelease(CGWindowListCopyWindowInfo(
        kCGWindowListOptionOnScreenOnly | kCGWindowListExcludeDesktopElements,kCGNullWindowID));
    NSString *title=@{@"picker":@"选择截图区域",@"options":@"录制选项",
                      @"bar":@"FlyPin · 录屏",@"editor":@"剪辑录屏"}[a[2]];
    NSMutableString *seen=[NSMutableString stringWithString:@"windows"];
    CGRect r=CGRectZero;
    NSInteger number=0;
    for (NSDictionary *w in list) {
        if ([w[(__bridge NSString *)kCGWindowOwnerPID] intValue]!=pid) continue;
        CGRect rect;
        if (!CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)w[(__bridge NSString *)kCGWindowBounds],&rect)) continue;
        NSString *name=w[(__bridge NSString *)kCGWindowName];
        [seen appendFormat:@" %.0fx%.0f:%d",rect.size.width,rect.size.height,[name hasPrefix:title]];
        CGFloat extra=rect.size.height-a[4].intValue;
        BOOL framed=[a[2] isEqual:@"editor"] || [a[2] isEqual:@"options"];
        if (rect.size.width!=a[3].intValue || extra<0 || extra>(framed?45:0) ||
            (name.length && ![name hasPrefix:title])) continue;
        if (number) return @"ambiguous";
        r=rect;
        r.origin.y+=extra;
        number=[w[(__bridge NSString *)kCGWindowNumber] integerValue];
    }
    if (!number) return seen;
    if ([a[0] isEqual:@"find"]) return @"ok";
    if ([a[0] isEqual:@"keys"]) {
        for (NSUInteger i=5;i<a.count;i++) {
            if (NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier!=pid) return @"focus-lost";
            key(a[i].intValue);
        }
        return @"ok";
    }
    CGPoint p=CGPointMake(r.origin.x+a[5].intValue,r.origin.y+a[6].intValue);
    CGFloat h=NSScreen.screens.firstObject.frame.size.height;
    if ([NSWindow windowNumberAtPoint:NSMakePoint(p.x,h-p.y) belowWindowWithWindowNumber:0]!=number)
        return @"occluded";
    mouse(kCGEventMouseMoved,p);
    mouse(kCGEventLeftMouseDown,p);
    if ([a[0] isEqual:@"drag"]) {
        mouse(kCGEventLeftMouseDragged,CGPointMake(p.x+160,p.y+80));
        p=CGPointMake(p.x+320,p.y+160);
        mouse(kCGEventLeftMouseDragged,p);
    }
    mouse(kCGEventLeftMouseUp,p);
    return @"ok";
}

#ifndef FLYPIN_MISSING_ENCODER
int main(int argc,char **argv) {
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        if (argc!=1 || geteuid()==0 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"]) return 2;
        NSApplication *app=NSApplication.sharedApplication;
        [app setActivationPolicy:NSApplicationActivationPolicyAccessory];
        NSScreen *display=NSScreen.screens.firstObject;
        NSRect bounds=display.frame;
        if (NSScreen.screens.count!=1 || !NSEqualPoints(bounds.origin,NSZeroPoint) ||
            bounds.size.width<800 || bounds.size.height<600 || display.backingScaleFactor!=1) return 3;
        if (!CGPreflightPostEventAccess() || !AXIsProcessTrusted()) return 4;
        NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(100,bounds.size.height-420,500,300)
            styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        window.opaque=YES;
        window.hasShadow=NO;
        window.backgroundColor=NSColor.blueColor;
        [window orderFrontRegardless];
        [window display];
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
            printf("%.0f %.0f\n",bounds.size.width,bounds.size.height);
            fflush(stdout);
            char line[256];
            while (fgets(line,sizeof(line),stdin)) @autoreleasepool {
                NSArray<NSString *> *a=[[[NSString stringWithUTF8String:line] stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet]
                                        componentsSeparatedByString:@" "];
                dispatch_sync(dispatch_get_main_queue(),^{
                    if ([a[0] isEqual:@"play"]) {
                        ClockStop();
                        window.backgroundColor=@{@"600":NSColor.blueColor,@"2400":NSColor.magentaColor,
                                                  @"1200":NSColor.greenColor}[a[1]];
                        [window display];
                        puts(ClockStart([[a[1] stringByAppendingString:@".wav"] fileSystemRepresentation])?"ok":"audio-failed");
                    } else if ([a[0] isEqual:@"clock"]) printf("%.4f\n",ClockTime());
                    else if ([a[0] isEqual:@"stop"]) { ClockStop(); puts("ok"); }
                    else puts(input(a).UTF8String);
                    fflush(stdout);
                });
            }
            dispatch_async(dispatch_get_main_queue(),^{ ClockStop(); [app terminate:nil]; });
        });
        [app run];
    }
    return 0;
}
#endif
