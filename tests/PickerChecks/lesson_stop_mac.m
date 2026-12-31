// Press only the native Stop sharing button of our foreground lesson tab.
#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#include <unistd.h>
#include <string.h>

static pid_t pid;
static NSString *tag;
static BOOL recorder;
static int visited,buttons;
static NSMutableArray *labels;

static void requireLesson(BOOL ok,NSString *message) {
    if (!ok) { fprintf(stderr,"AX: %s\n",message.UTF8String); exit(2); }
}

static id attr(AXUIElementRef element, CFStringRef key) {
    CFTypeRef value=NULL;
    AXError status=AXUIElementCopyAttributeValue(element,key,&value);
    return status==kAXErrorSuccess ? CFBridgingRelease(value) : nil;
}

static BOOL own(AXUIElementRef element) {
    pid_t owner=0;
    return element && AXUIElementGetPid(element,&owner)==kAXErrorSuccess && owner==pid;
}

static BOOL tagged(AXUIElementRef window) {
    if (!own(window) || ![attr(window,kAXRoleAttribute) isEqual:@"AXWindow"] ||
        NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier!=pid) return NO;
    NSString *title=attr(window,kAXTitleAttribute);
    return [title containsString:tag] || (recorder && [title containsString:@"录制中 · 网页录课 · FlyPin"]);
}

static BOOL stopButton(AXUIElementRef item) {
    if (!own(item) || ![attr(item,kAXRoleAttribute) isEqual:@"AXButton"] ||
        ![attr(item,kAXEnabledAttribute) boolValue] || [attr(item,CFSTR("AXHidden")) boolValue]) return NO;
    for (NSString *name in @[attr(item,kAXTitleAttribute)?:@"",attr(item,kAXDescriptionAttribute)?:@""]) {
        if ([name isKindOfClass:NSString.class] && [name.lowercaseString isEqual:@"stop sharing"]) return YES;
    }
    return NO;
}

static void collect(AXUIElementRef item,NSMutableArray *hits,int depth) {
    requireLesson(++visited<1200 && depth<40,@"incomplete browser UI walk");
    if (!own(item)) return;
    NSString *role=attr(item,kAXRoleAttribute);
    if ([role isEqual:@"AXWebArea"] || [role isEqual:@"AXDocument"]) return;
    if ([role isEqual:@"AXButton"]) {
        buttons++;
        if (recorder && labels.count<18) {
            NSString *label=attr(item,kAXTitleAttribute);
            if (!label.length) label=attr(item,kAXDescriptionAttribute);
            if (label.length && label.length<45 && ![labels containsObject:label]) [labels addObject:label];
        }
        if (stopButton(item)) [hits addObject:(__bridge id)item];
    }
    for (id child in attr(item,kAXChildrenAttribute))
        collect((__bridge AXUIElementRef)child,hits,depth+1);
}

int main(int argc,char **argv) {
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        recorder=argc==4 && !strcmp(argv[3],"--recorder") && [env[@"RID"] isEqual:@"osx-x64"];
        requireLesson((argc==3 || recorder) && geteuid()!=0 && [env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] &&
            [env[@"GITHUB_ACTIONS"] isEqual:@"true"] && [env[@"FLYPIN_BUILD_ONLY"] isEqual:@"1"] &&
            AXIsProcessTrusted(),@"isolated hosted Mac with existing accessibility access required");
        pid=atoi(argv[1]);
        tag=[NSString stringWithUTF8String:argv[2]];
        requireLesson(pid>1 && [tag rangeOfString:@"^FlyPinFixture-[0-9a-f]{32}$"
            options:NSRegularExpressionSearch].location==0,@"bad fixture identifier");
        NSRunningApplication *browser=[NSRunningApplication runningApplicationWithProcessIdentifier:pid];
        NSString *name=browser.executableURL.lastPathComponent;
        requireLesson(name && [@[@"Google Chrome",@"Chromium",@"Google Chrome for Testing"] containsObject:name],
                @"unexpected browser executable");
        AXUIElementRef app=AXUIElementCreateApplication(pid);
        requireLesson(app!=NULL,@"missing browser");
        AXUIElementSetMessagingTimeout(app,.7);
        NSDate *limit=[NSDate dateWithTimeIntervalSinceNow:6];
        for (;;) {
            id focused=attr(app,kAXFocusedWindowAttribute);
            AXUIElementRef window=(__bridge AXUIElementRef)focused;
            NSMutableArray *hits=[NSMutableArray array];
            visited=buttons=0;
            labels=[NSMutableArray array];
            BOOL active=tagged(window);
            if (active) collect(window,hits,0);
            if (hits.count || limit.timeIntervalSinceNow<=0) {
                fprintf(stderr,"AX tagged=%d nodes=%d buttons=%d matches=%ld foreground=%s\n",
                    active,visited,buttons,(long)hits.count,active ?
                    ([attr(window,kAXTitleAttribute) containsString:tag] ? "lesson":"recorder") : "other");
                if (recorder && hits.count==0)
                    fprintf(stderr,"AX buttons %s\n",[labels componentsJoinedByString:@","].UTF8String);
                requireLesson(hits.count==1,@"missing unique Stop sharing");
                AXUIElementRef item=(__bridge AXUIElementRef)hits[0];
                id again=attr(app,kAXFocusedWindowAttribute);
                requireLesson(again && CFEqual((__bridge CFTypeRef)again,window) && tagged(window) &&
                        !browser.terminated && stopButton(item),@"changed browser or control");
                AXError result=AXUIElementPerformAction(item,kAXPressAction);
                requireLesson(result==kAXErrorSuccess,[NSString stringWithFormat:@"AXPress returned %d",(int)result]);
                puts("AXPress invoked tagged browser Stop sharing");
                break;
            }
            [NSThread sleepForTimeInterval:.2];
        }
        CFRelease(app);
    }
    return 0;
}
