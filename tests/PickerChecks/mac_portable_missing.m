// Reuse the same PID/window guards and native drag as the recording case.
#define FLYPIN_MISSING_ENCODER 1
#include "mac_portable_record.m"
#include <libproc.h>

@interface CopyPattern : NSView
@end
@implementation CopyPattern
- (void)drawRect:(NSRect)dirty {
    [NSColor.redColor setFill];
    NSRectFill(self.bounds);
    [NSColor.blueColor setFill];
    NSRectFill(NSMakeRect(240,0,260,300));
    [NSColor.greenColor setFill];
    NSRectFill(NSMakeRect(0,0,500,120));
}
@end

static BOOL pixels(NSData *data,NSString *path) {
    NSBitmapImageRep *bitmap=[NSBitmapImageRep imageRepWithData:data];
    if (bitmap.pixelsWide!=320 || bitmap.pixelsHigh!=160) {
        fprintf(stderr,"unexpected %ldx%ld\n",(long)bitmap.pixelsWide,(long)bitmap.pixelsHigh);
        return NO;
    }
    NSMutableData *bytes=[NSMutableData dataWithLength:320*160*4];
    CGColorSpaceRef space=CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    CGContextRef ctx=CGBitmapContextCreate(bytes.mutableBytes,320,160,8,320*4,space,
        kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big);
    CGColorSpaceRelease(space);
    if (!ctx || !bitmap.CGImage) { if (ctx) CGContextRelease(ctx); return NO; }
    CGContextDrawImage(ctx,CGRectMake(0,0,320,160),bitmap.CGImage);
    CGContextRelease(ctx);
    return [bytes writeToFile:path atomically:YES];
}

static BOOL visible(pid_t pid,NSSize size) {
    NSArray *list=CFBridgingRelease(CGWindowListCopyWindowInfo(
        kCGWindowListOptionOnScreenOnly|kCGWindowListExcludeDesktopElements,kCGNullWindowID));
    for (NSDictionary *w in list) {
        if ([w[(__bridge NSString *)kCGWindowOwnerPID] intValue]!=pid) continue;
        CGRect rect;
        if (CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)w[(__bridge NSString *)kCGWindowBounds],&rect)
            && CGSizeEqualToSize(rect.size,size)) return YES;
    }
    return NO;
}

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
        if (!CGPreflightPostEventAccess()) return 4;
        NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(100,bounds.size.height-420,500,300)
            styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        window.opaque=YES;
        window.hasShadow=NO;
        window.contentView=[[CopyPattern alloc] initWithFrame:NSMakeRect(0,0,500,300)];
        [window orderFrontRegardless];
        [window display];
        NSString *expected=[NSString stringWithUTF8String:argv[1]];
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
            puts("ready");
            fflush(stdout);
            char line[100];
            __block NSInteger generation=-1;
            while (fgets(line,sizeof(line),stdin)) @autoreleasepool {
                NSArray<NSString *> *a=[[[NSString stringWithUTF8String:line]
                    stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet]
                    componentsSeparatedByString:@" "];
                dispatch_sync(dispatch_get_main_queue(),^{
                    pid_t pid=a.lastObject.intValue;
                    char path[PROC_PIDPATHINFO_MAXSIZE];
                    NSPasteboard *board=NSPasteboard.generalPasteboard;
                    if ([a[0] isEqual:@"source"]) {
                        puts(pixels([NSData dataWithContentsOfFile:@"source.png"],@"source.rgba")?"ok":"bad-source");
                    } else if (pid<=1 || proc_pidpath(pid,path,sizeof(path))<=0) {
                        puts("wrong-process");
                    } else if ([a[0] isEqual:@"find"] && !strcmp(path,"/usr/bin/sandbox-exec")) {
                        puts("pending");
                    } else if (strcmp(path,expected.fileSystemRepresentation)) {
                        fprintf(stderr,"Unexpected executable %s instead of %s\n",path,expected.fileSystemRepresentation);
                        puts("wrong-process");
                    } else if ([a[0] isEqual:@"copy"]) {
                        NSInteger current=board.changeCount;
                        if (generation<0 || generation==current || visible(pid,bounds.size)) puts("pending");
                        else {
                            NSData *png=[board dataForType:NSPasteboardTypePNG];
                            NSData *data=png ?: [board dataForType:NSPasteboardTypeTIFF];
                            if (!data || current!=board.changeCount) puts("pending");
                            else if (!pixels(data,@"clipboard.rgba")) puts("bad-clipboard");
                            else puts(png?"png":"tiff");
                        }
                    } else {
                        if ([a[0] isEqual:@"drag"]) generation=board.changeCount;
                        puts(input(@[a[0],a[1],@"picker",@((int)bounds.size.width).stringValue,
                                     @((int)bounds.size.height).stringValue,@"180",@"180"]).UTF8String);
                    }
                    fflush(stdout);
                });
            }
            dispatch_async(dispatch_get_main_queue(),^{ [app terminate:nil]; });
        });
        [app run];
    }
    return 0;
}
