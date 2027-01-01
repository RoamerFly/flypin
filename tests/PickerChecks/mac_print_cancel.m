// Only a printer selector, our second queue item and the literal Cancel button
// may receive AXPress. No default-button action, synthetic keys or pointer events.
#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#include <unistd.h>

static pid_t target;
static int visited;
static NSMutableArray *trace;
static id readAX(id node, NSString *key) {
    if (!node) return nil;
    CFTypeRef value=NULL;
    AXError rc=AXUIElementCopyAttributeValue((__bridge AXUIElementRef)node,(__bridge CFStringRef)key,&value);
    return rc==kAXErrorSuccess ? CFBridgingRelease(value) : nil;
}
static BOOL own(id node) {
    pid_t pid=0;
    return node && AXUIElementGetPid((__bridge AXUIElementRef)node,&pid)==kAXErrorSuccess && pid==target;
}
static NSString *text(id node, NSString *key) {
    id value=readAX(node,key);
    return [value isKindOfClass:NSString.class]?value:@"";
}
static BOOL label(id node, NSString *name) {
    return [text(node,@"AXTitle") isEqual:name] || [text(node,@"AXValue") isEqual:name];
}
static void collect(id node,NSMutableArray *items,int level) {
    if (level>22 || ++visited>800 || !own(node)) return;
    NSString *role=text(node,@"AXRole");
    if ([@[@"AXButton",@"AXMenuItem",@"AXPopUpButton",@"AXMenuButton",@"AXComboBox",@"AXWindow",@"AXSheet"] containsObject:role]) {
        [items addObject:node];
        if (trace.count<90) [trace addObject:[NSString stringWithFormat:@"%@ %@ / %@ / %@",role,
            text(node,@"AXTitle"),text(node,@"AXValue"),text(node,@"AXDescription")]];
    }
    for (id child in readAX(node,@"AXChildren")) collect(child,items,level+1);
}
static id find(NSArray *items,NSString *role,NSString *name) {
    id hit=nil;
    for (id node in items) {
        if (![text(node,@"AXRole") isEqual:role] || !label(node,name)) continue;
        if (hit && ![hit isEqual:node]) return nil;
        hit=node;
    }
    return hit;
}
static BOOL press(id node,NSString *role,NSString *name) {
    BOOL allowed=([role isEqual:@"AXPopUpButton"] && [name isEqual:@"FlyPinLetter"]) ||
                 ([role isEqual:@"AXMenuItem"] && [name isEqual:@"FlyPinA4"]) ||
                 ([role isEqual:@"AXButton"] && [name isEqual:@"Cancel"]);
    if (!allowed || !own(node) || ![text(node,@"AXRole") isEqual:role] || !label(node,name) ||
        ![readAX(node,@"AXEnabled") boolValue]) return NO;
    AXError rc=AXUIElementPerformAction((__bridge AXUIElementRef)node,kAXPressAction);
    fprintf(stderr,"AXPress %s %s result=%d\n",role.UTF8String,name.UTF8String,rc);
    return rc==kAXErrorSuccess;
}
int main(int argc,const char **argv) {
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        if (argc!=2 || ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] || ![env[@"FLYPIN_MAC_PRINT_CANCEL"] isEqual:@"1"] ||
            ![env[@"FLYPIN_PRINT_ENTRY"] isEqual:@"selection"] || !AXIsProcessTrusted()) {
            fprintf(stderr,"Hosted selection probe requires existing AX access\n"); return 2;
        }
        target=atoi(argv[1]);
        if (target<2) return 2;
        id app=CFBridgingRelease(AXUIElementCreateApplication(target));
        AXUIElementSetMessagingTimeout((__bridge AXUIElementRef)app,1.5);
        NSDate *limit=[NSDate dateWithTimeIntervalSinceNow:31];
        int stage=0;
        id selector=nil;
        while (limit.timeIntervalSinceNow>0) @autoreleasepool {
            usleep(220000);
            trace=[NSMutableArray array];
            visited=0;
            NSMutableArray *items=[NSMutableArray array];
            id window=readAX(app,@"AXFocusedWindow");
            if (!window) window=[readAX(app,@"AXWindows") firstObject];
            collect(window,items,0);
            if (stage==1) {
                id choice=find(items,@"AXMenuItem",@"FlyPinA4");
                if (!choice) {
                    NSMutableArray *menu=[NSMutableArray array];
                    visited=0;
                    collect(selector,menu,0);
                    choice=find(menu,@"AXMenuItem",@"FlyPinA4");
                }
                if (!choice) continue;
                if (!press(choice,@"AXMenuItem",@"FlyPinA4")) break;
                stage=2;
                usleep(750000);
                continue;
            }
            id cancel=find(items,@"AXButton",@"Cancel");
            if (!cancel || !find(items,@"AXButton",@"Print")) continue;
            if (stage==0) {
                selector=find(items,@"AXPopUpButton",@"FlyPinLetter");
                if (!selector) continue;
                if (!press(selector,@"AXPopUpButton",@"FlyPinLetter")) break;
                stage=1;
                continue;
            }
            if (!find(items,@"AXPopUpButton",@"FlyPinA4") || find(items,@"AXPopUpButton",@"FlyPinLetter")) continue;
            if (!press(cancel,@"AXButton",@"Cancel")) break;
            fprintf(stderr,"CANCELLED FlyPinA4\n");
            return 0;
        }
        fprintf(stderr,"Stopped without confirmation. stage=%d visited=%d\n%s\n",stage,visited,
            [trace componentsJoinedByString:@"\n"].UTF8String);
        return 3;
    }
}
