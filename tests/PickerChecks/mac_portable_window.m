// Inspect a single known PID. Do not request accessibility or recording access.
#import <Cocoa/Cocoa.h>
#import <ApplicationServices/ApplicationServices.h>
#include <libproc.h>

static BOOL namedWindow(pid_t pid, NSString *expected) {
    if (!AXIsProcessTrusted()) return NO;
    AXUIElementRef app=AXUIElementCreateApplication(pid);
    if (!app) return NO;
    AXUIElementSetMessagingTimeout(app,0.35);
    CFTypeRef windows=NULL;
    BOOL found=NO;
    if (AXUIElementCopyAttributeValue(app,kAXWindowsAttribute,&windows)==kAXErrorSuccess && windows) {
        for (id item in (__bridge NSArray *)windows) {
            CFTypeRef title=NULL;
            if (AXUIElementCopyAttributeValue((__bridge AXUIElementRef)item,kAXTitleAttribute,&title)==kAXErrorSuccess && title) {
                found=CFEqual(title,(__bridge CFStringRef)expected);
                CFRelease(title);
                if (found) break;
            }
        }
        CFRelease(windows);
    }
    CFRelease(app);
    return found;
}

int main(int argc,char **argv) {
    @autoreleasepool {
        if (argc!=3) return 2;
        pid_t pid=atoi(argv[1]);
        char path[PROC_PIDPATHINFO_MAXSIZE];
        if (pid<=1 || proc_pidpath(pid,path,sizeof(path))<=0 || strcmp(path,argv[2])!=0) return 3;
        NSString *title=@"FlyPin · 截图与复拍";
        NSArray *windows=CFBridgingRelease(CGWindowListCopyWindowInfo(
            kCGWindowListOptionOnScreenOnly|kCGWindowListExcludeDesktopElements,kCGNullWindowID));
        for (NSDictionary *window in windows) {
            if ([window[(__bridge NSString *)kCGWindowOwnerPID] intValue]!=pid ||
                [window[(__bridge NSString *)kCGWindowLayer] intValue]!=0 ||
                [window[(__bridge NSString *)kCGWindowAlpha] doubleValue]<=0) continue;
            CGRect frame;
            if (!CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)window[(__bridge NSString *)kCGWindowBounds],&frame)
                || frame.size.width<730 || frame.size.height<525) continue;
            BOOL quartz=[title isEqualToString:window[(__bridge NSString *)kCGWindowName]];
            if (!quartz && !namedWindow(pid,title)) return 4;
            printf("%d %d %.0f %.0f %s\n",pid,[window[(__bridge NSString *)kCGWindowNumber] intValue],
                frame.size.width,frame.size.height,quartz?"Quartz":"AX");
            return 0;
        }
        return 5;
    }
}
