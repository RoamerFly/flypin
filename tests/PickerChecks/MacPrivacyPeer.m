// Independently capture only one window of the temporary, still-running test app.
#import <AppKit/AppKit.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <libproc.h>
#import <unistd.h>

int main(int argc,const char **argv)
{
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        NSString *home=env[@"HOME"];
        if (argc!=3 || ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![home.lastPathComponent hasPrefix:@"flypin-privacy-"] ||
            ![home.stringByDeletingLastPathComponent isEqual:env[@"RUNNER_TEMP"]] ||
            ![home isEqual:NSFileManager.defaultManager.currentDirectoryPath]) return 2;
        pid_t pid=atoi(argv[1]);
        CGWindowID number=(CGWindowID)strtoul(argv[2],NULL,10);
        char path[PROC_PIDPATHINFO_MAXSIZE];
        NSString *app=[home stringByAppendingPathComponent:@"FlyPin.app/Contents/MacOS/FlyPin.Save"];
        if (pid<=1 || !number || proc_pidpath(pid,path,sizeof(path))<=0 ||
            ![app isEqual:[NSString stringWithUTF8String:path]]) return 3;
        // Initialise the WindowServer connection before requesting content.
        // A command-line reader has no NSApplicationMain to do this for it.
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
        if (!CGPreflightScreenCaptureAccess()) return 20;
        [SCShareableContent getShareableContentExcludingDesktopWindows:YES onScreenWindowsOnly:YES
            completionHandler:^(SCShareableContent *content,NSError *error) {
                SCWindow *target=nil;
                for (SCWindow *w in content.windows)
                    if (w.windowID==number && w.owningApplication.processID==pid) { target=w; break; }
                if (error || !target || target.frame.size.width<240 || target.frame.size.height<120) exit(21);
                SCContentFilter *filter=[[SCContentFilter alloc] initWithDesktopIndependentWindow:target];
                SCStreamConfiguration *config=[SCStreamConfiguration new];
                config.width=(size_t)target.frame.size.width;
                config.height=(size_t)target.frame.size.height;
                config.showsCursor=NO;
                config.ignoreShadowsSingleWindow=YES;
                [SCScreenshotManager captureImageWithFilter:filter configuration:config
                    completionHandler:^(CGImageRef image,NSError *failure) {
                        if (!image || failure || CGImageGetWidth(image)!=config.width ||
                            CGImageGetHeight(image)!=config.height) exit(22);
                        NSBitmapImageRep *rep=[[NSBitmapImageRep alloc] initWithCGImage:image];
                        int low=255,high=0,opaque=0;
                        for (NSInteger y=40;y<rep.pixelsHigh-12;y+=4)
                            for (NSInteger x=12;x<rep.pixelsWide-12;x+=4) {
                                NSColor *color=[[rep colorAtX:x y:y] colorUsingColorSpace:NSColorSpace.sRGBColorSpace];
                                if (color.alphaComponent<0.9) continue;
                                int light=(int)(85*(color.redComponent+color.greenComponent+color.blueComponent));
                                low=MIN(low,light); high=MAX(high,light); opaque++;
                            }
                        printf("window=%u %zux%zu opaque=%d range=%d..%d",number,config.width,config.height,opaque,low,high);
                        NSData *png=[rep representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
                        if (![png writeToFile:@"frame.png" atomically:YES]) exit(23);
                        exit(opaque>=1000 && high-low>50 ? 0 : 24);
                    }];
            }];
        [NSApp run];
        return 25;
    }
}
