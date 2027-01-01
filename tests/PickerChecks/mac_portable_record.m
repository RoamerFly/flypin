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

static void mouse(CGEventType kind, CGPoint point) {
    CGEventRef e=CGEventCreateMouseEvent(NULL,kind,point,kCGMouseButtonLeft);
    CGEventSetFlags(e,0);
    CGEventSetIntegerValueField(e,kCGMouseEventClickState,1);
    CGEventPost(kCGHIDEventTap,e);
    CFRelease(e);
    usleep(105000);
}

static void chord(int code,CGEventFlags flags) {
    for (int down=1;down>=0;down--) {
        CGEventRef e=CGEventCreateKeyboardEvent(NULL,(CGKeyCode)code,down);
        CGEventSetFlags(e,flags);
        CGEventPost(kCGHIDEventTap,e);
        CFRelease(e);
        usleep(68000);
    }
}

static void key(int code) { chord(code,0); }

#ifndef FLYPIN_MISSING_ENCODER
static NSString *panel(pid_t pid,NSString *action) {
    AXUIElementRef app=AXUIElementCreateApplication(pid);
    AXUIElementSetMessagingTimeout(app,.45);
    id focus=attr(app,kAXFocusedUIElementAttribute);
    id window=attr(app,kAXFocusedWindowAttribute);
    CFRelease(app);
    AXUIElementRef field=(__bridge AXUIElementRef)focus;
    NSString *role=attr(field,kAXRoleAttribute) ?: @"none";
    id raw=attr(field,kAXValueAttribute);
    NSString *value=[raw isKindOfClass:NSString.class]?raw:@"";
    NSString *directory=[NSFileManager.defaultManager.currentDirectoryPath stringByAppendingPathComponent:@"home/Movies"];
    BOOL filename=[value hasPrefix:@"录屏-"] && ![value containsString:@"/"];
    BOOL correct=[value.stringByStandardizingPath isEqual:directory.stringByStandardizingPath] ||
                 [value.stringByStandardizingPath isEqual:[directory substringFromIndex:8]];
    if ([action isEqual:@"state"]) {
        NSMutableDictionary *state=[@{@"focus":role,@"filename":filename?value:@"",
            @"pathMatches":@(correct),@"front":@(NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier==pid),
            @"windowRole":attr((__bridge AXUIElementRef)window,kAXRoleAttribute)?:@"none"} mutableCopy];
        // Only inspect FlyPin's editor feedback, never enumerate the file browser.
        if ([attr((__bridge AXUIElementRef)window,kAXTitleAttribute) isEqual:@"剪辑录屏"]) {
            NSMutableArray *todo=[NSMutableArray arrayWithObject:window],*messages=[NSMutableArray new];
            for (int n=0;n<160 && todo.count;n++) {
                id item=todo.lastObject;
                [todo removeLastObject];
                AXUIElementRef e=(__bridge AXUIElementRef)item;
                NSString *kind=attr(e,kAXRoleAttribute);
                if ([@[@"AXSheet",@"AXBrowser",@"AXTable",@"AXOutline",@"AXWindow"] containsObject:kind] && item!=window) continue;
                if ([kind isEqual:@"AXStaticText"]) {
                    id text=attr(e,kAXValueAttribute) ?: attr(e,kAXTitleAttribute);
                    if ([text isKindOfClass:NSString.class] && [text length]>5 && [text length]<600)
                        [messages addObject:text];
                } else {
                    NSArray *kids=attr(e,kAXChildrenAttribute);
                    if ([kids isKindOfClass:NSArray.class]) [todo addObjectsFromArray:kids];
                }
            }
            state[@"editorMessages"]=messages;
        }
        return [[NSString alloc] initWithData:[NSJSONSerialization dataWithJSONObject:state options:0 error:nil]
                                    encoding:NSUTF8StringEncoding];
    }
    if ([action isEqual:@"folder"]) {
        if (!filename) return @"awaiting-save-field";
        chord(5,kCGEventFlagMaskCommand|kCGEventFlagMaskShift);
        return @"ok";
    }
    if ([action isEqual:@"path"]) {
        if (filename || (![role isEqual:@"AXTextField"] && ![role isEqual:@"AXComboBox"])) return role;
        AXError result=AXUIElementSetAttributeValue(field,kAXValueAttribute,(__bridge CFStringRef)directory);
        if (result!=kAXErrorSuccess) return [NSString stringWithFormat:@"AXSetValue=%d",result];
        chord(124,kCGEventFlagMaskCommand);
        key(44); // A real trailing slash triggers NSSavePanel's path completion.
        return @"ok";
    }
    if ([action isEqual:@"confirm"]) {
        if (!correct) return @"awaiting-Movies";
        key(36);
        return @"ok";
    }
    if (!filename) return @"awaiting-save-field";
    key(36);
    return @"ok";
}
#endif

static NSString *input(NSArray<NSString *> *a) {
    pid_t pid=a[1].intValue;
    NSRunningApplication *target=[NSRunningApplication runningApplicationWithProcessIdentifier:pid];
    if (!target || ![target.executableURL.lastPathComponent isEqual:@"FlyPin.Save"]) return @"no-process";
#ifndef FLYPIN_MISSING_ENCODER
    if ([a[0] isEqual:@"state"]) return panel(pid,a[0]);
#endif
    if (NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier!=pid) {
        if ([a[0] isEqual:@"find"]) [target activateWithOptions:0];
        return @"background";
    }
#ifndef FLYPIN_MISSING_ENCODER
    if ([@[@"folder",@"path",@"confirm",@"save"] containsObject:a[0]]) return panel(pid,a[0]);
#endif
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
