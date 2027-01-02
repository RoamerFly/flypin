// Test helper only. The ephemeral display is held for one hosted test.
// No change to permanent display configuration or to an existing monitor.
#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#import <unistd.h>

@interface FPDescriptor : NSObject
@property(nonatomic, strong) dispatch_queue_t queue;
@property(nonatomic, copy) NSString *name;
@property(nonatomic) unsigned int vendorID, productID, serialNum;
@property(nonatomic) unsigned int maxPixelsWide, maxPixelsHigh;
@property(nonatomic) CGSize sizeInMillimeters;
@end
@interface FPMode : NSObject
- (instancetype)initWithWidth:(unsigned int)width height:(unsigned int)height refreshRate:(double)rate;
@end
@interface FPSettings : NSObject
@property(nonatomic, copy) NSArray *modes;
@property(nonatomic) unsigned int hiDPI;
@end
@interface FPDisplay : NSObject
- (instancetype)initWithDescriptor:(FPDescriptor *)descriptor;
- (BOOL)applySettings:(FPSettings *)settings;
@property(nonatomic, readonly) CGDirectDisplayID displayID;
@end

static int fail(NSString *reason) {
    fprintf(stderr,"::error title=Mac native narrow::%s\n",reason.UTF8String);
    return 1;
}

// WindowServer can initially choose the native 1x mode. Inspect
// the advertised logical and backing dimensions, and request the exact
// HiDPI mode only for the temporary output, for this process's lifetime.
static BOOL useRetinaMode(CGDirectDisplayID sid, CGDirectDisplayID main, unsigned width, unsigned height) {
    if (sid==main || CGMainDisplayID()!=main || !CGDisplayIsActive(sid) ||
        CGDisplayIsInMirrorSet(sid)) return NO;
    NSDictionary *options=@{(__bridge NSString *)kCGDisplayShowDuplicateLowResolutionModes:@YES};
    NSArray * __attribute__((objc_precise_lifetime)) modes=CFBridgingRelease(
        CGDisplayCopyAllDisplayModes(sid,(__bridge CFDictionaryRef)options));
    CGDisplayModeRef selected=NULL;
    NSMutableArray *dimensions=[NSMutableArray array];
    for (id value in modes) {
        CGDisplayModeRef mode=(__bridge CGDisplayModeRef)value;
        size_t w=CGDisplayModeGetWidth(mode), h=CGDisplayModeGetHeight(mode);
        size_t px=CGDisplayModeGetPixelWidth(mode), py=CGDisplayModeGetPixelHeight(mode);
        [dimensions addObject:[NSString stringWithFormat:@"%zux%zu/%zux%zu",w,h,px,py]];
        if (w==width && h==height && px==2*width && py==2*height) selected=mode;
    }
    printf("::notice title=Portrait modes::initial=%s available=%s\n",
           NSStringFromRect(CGDisplayBounds(sid)).UTF8String,[dimensions componentsJoinedByString:@","].UTF8String);
    fflush(stdout);
    if (!selected) return NO;
    CGRect initial=CGDisplayBounds(sid);
    if (initial.size.width!=width || initial.size.height!=height) {
#if defined(__arm64__)
        CGError switched=CGDisplaySetDisplayMode(sid,selected,NULL);
        printf("::notice title=Retina mode::desktop=%d temporary switch=%d\n",
               CGDisplayModeIsUsableForDesktopGUI(selected),switched);
        fflush(stdout);
        if (switched!=kCGErrorSuccess) return NO;
#else
        CGDisplayConfigRef config=NULL;
        CGError begin=CGBeginDisplayConfiguration(&config);
        CGError mode=begin==kCGErrorSuccess ? CGConfigureDisplayWithDisplayMode(config,sid,selected,NULL) : begin;
        CGError origin=mode;
        CGError commit=origin;
        if (origin==kCGErrorSuccess)
            commit=CGCompleteDisplayConfiguration(config,kCGConfigureForAppOnly);
        else if (begin==kCGErrorSuccess) CGCancelDisplayConfiguration(config);
        printf("::notice title=Portrait configure::begin=%d mode=%d origin=%d commit=%d\n",
               begin,mode,origin,commit);
        fflush(stdout);
        if (commit!=kCGErrorSuccess) return NO;
#endif
    }
    for (int i=0;i<40;i++) {
        [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.1]];
        for (NSScreen *screen in NSScreen.screens) {
            if ([screen.deviceDescription[@"NSScreenNumber"] unsignedIntValue]!=sid) continue;
            if (i==39 || (screen.backingScaleFactor==2 && i>=8)) {
                printf("::notice title=Portrait AppKit::scale=%g frame=%s Quartz=%s\n",screen.backingScaleFactor,
                       NSStringFromRect(screen.frame).UTF8String,NSStringFromRect(CGDisplayBounds(sid)).UTF8String);
                fflush(stdout);
                return screen.backingScaleFactor==2 && NSEqualSizes(screen.frame.size,NSMakeSize(width,height));
            }
        }
    }
    return NO;
}

int main(void) {
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        BOOL multi=[env[@"MAC_CASES"] isEqual:@"native-multi"];
        if (multi && [env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"seam"])
            printf("::notice title=Desktop configuration::separate Spaces=%d\n", (int)NSScreen.screensHaveSeparateSpaces);
        BOOL retina=multi && [@[@"nudge2x",@"retakecombined",@"retakechange",@"retakereturn"] containsObject:env[@"FLYPIN_MAC_MULTI_ROUTE"] ?: @""];
        if (multi && [env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"seam"] &&
            [env[@"FLYPIN_SEAM_MIXED"] isEqual:@"1"]) retina=YES;
        if (!multi && [env[@"FLYPIN_RETINA_BAR"] isEqual:@"1"]) retina=YES;
        unsigned width=390, height=840;
#if defined(__arm64__)
        if (retina) { width=800; height=600; }
#endif
        if (![env[@"GITHUB_ACTIONS"] isEqual:@"true"] ||
            ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            (!multi && ![env[@"MAC_CASES"] isEqual:@"capture-mac-bar-narrow"]) ||
            ![env[@"GITHUB_WORKSPACE"] isEqual:NSFileManager.defaultManager.currentDirectoryPath] ||
            getuid()==0) return 2;
        [NSApplication sharedApplication];
        BOOL reconnect=[env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"reconnect"];
        BOOL supervise=reconnect;
#if defined(__arm64__)
        supervise |= [@[@"pinreturn",@"retakereturn",@"recordchange"] containsObject:env[@"FLYPIN_MAC_MULTI_ROUTE"] ?: @""];
#endif
        if (supervise && !env[@"FLYPIN_OWNED_SCREEN"]) {
            NSString *request=[env[@"RUNNER_TEMP"] stringByAppendingPathComponent:
                [@"flypin-display-" stringByAppendingString:NSUUID.UUID.UUIDString]];
            NSString *stop=request;
            NSString *ready=[request stringByAppendingString:@".ready"];
            NSFileManager *files=NSFileManager.defaultManager;
            NSTask *owner=[NSTask new];
            owner.executableURL=[NSURL fileURLWithPath:NSProcessInfo.processInfo.arguments.firstObject];
            NSMutableDictionary *ownerEnv=env.mutableCopy;
            ownerEnv[@"FLYPIN_OWNED_SCREEN"]=request;
            owner.environment=ownerEnv;
            NSError *error=nil;
            if (![owner launchAndReturnError:&error]) return fail(error.localizedDescription);
            @try {
                for (int i=0;i<400 && owner.running && ![files fileExistsAtPath:ready];i++)
                    [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
                if (![files fileExistsAtPath:ready]) return fail(@"Display owner not ready");
                CGDirectDisplayID sid=(CGDirectDisplayID)[NSString stringWithContentsOfFile:ready
                    encoding:NSUTF8StringEncoding error:&error].longLongValue;
                if (!sid || !CGDisplayIsActive(sid) || sid==CGMainDisplayID()) return fail(@"Unexpected display ID");
            NSTask *child=[NSTask new];
            child.executableURL=[NSURL fileURLWithPath:@"/usr/bin/env"];
            child.arguments=multi ? @[@"python3",@"-B",@"-u",@"tests/PickerChecks/mac_multi.py",env[@"RID"],
                env[@"FLYPIN_MAC_MULTI_ROUTE"] ?: @"pin"] :
                @[@"python3",@"tests/PickerChecks/classic_native.py",env[@"RID"],env[@"MAC_CASES"]];
            NSMutableDictionary *childEnv=env.mutableCopy;
            childEnv[@"FLYPIN_NATIVE_PORTRAIT"]=@"1";
            childEnv[@"FLYPIN_TEST_REMOVE_DISPLAY"]=request;
                child.environment=childEnv;
                if (![child launchAndReturnError:&error]) return fail(error.localizedDescription);
                BOOL confirmed=NO;
                int tries=0;
                while (child.running) {
                    @autoreleasepool {
                        [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
                        if (confirmed && reconnect && !owner.running &&
                            [files fileExistsAtPath:[request stringByAppendingString:@".return"]]) {
                            reconnect=NO;
                            stop=[request stringByAppendingString:@".second"];
                            ownerEnv[@"FLYPIN_OWNED_SCREEN"]=stop;
                            NSTask *second=[NSTask new];
                            second.executableURL=owner.executableURL;
                            second.environment=ownerEnv;
                            if ([second launchAndReturnError:&error]) owner=second;
                            else fprintf(stderr,"::error::Second owner failed to start\n");
                        }
                        if (confirmed || owner.running || ![files fileExistsAtPath:request]) continue;
                        CGDirectDisplayID ids[8]={0};
                        uint32_t count=0;
                        if (CGGetActiveDisplayList(8,ids,&count)!=kCGErrorSuccess) continue;
                        if (tries++%40==0) {
                            printf("::notice title=Retirement::sid=%u active=%d remaining=%u first=%u main=%u screens=%lu\n",
                                sid,CGDisplayIsActive(sid),count,ids[0],CGMainDisplayID(),(unsigned long)NSScreen.screens.count);
                            fflush(stdout);
                        }
                        if (count==1 && ids[0]!=sid && ids[0]==CGMainDisplayID() && NSScreen.screens.count==1)
                            confirmed=[files createFileAtPath:[request stringByAppendingString:@".removed"] contents:nil attributes:nil];
                    }
                }
                return child.terminationStatus;
            } @finally {
                if (owner.running) [files createFileAtPath:stop contents:nil attributes:nil];
                [owner waitUntilExit];
            }
        }
        uint32_t initial=0;
        CGDirectDisplayID main=CGMainDisplayID();
        CGRect old=CGDisplayBounds(main);
        if (CGGetActiveDisplayList(0,NULL,&initial)!=kCGErrorSuccess || initial!=1 ||
            !CGPreflightScreenCaptureAccess() || !CGPreflightPostEventAccess())
            return fail(@"Expected an isolated single desktop with existing capture and input access");
        @try {
            Class descriptor=NSClassFromString(@"CGVirtualDisplayDescriptor");
            Class mode=NSClassFromString(@"CGVirtualDisplayMode");
            Class settings=NSClassFromString(@"CGVirtualDisplaySettings");
            Class display=NSClassFromString(@"CGVirtualDisplay");
            if (!descriptor || !mode || !settings || !display) return fail(@"Virtual display API unavailable");
            FPDescriptor *d=[descriptor new];
            d.queue=dispatch_get_main_queue();
            d.name=@"FlyPin CI Portrait";
            d.vendorID=0x4650;
            d.productID=340;
            d.serialNum=340;
            d.maxPixelsWide=retina ? 2*width : width;
            d.maxPixelsHigh=retina ? 2*height : height;
            d.sizeInMillimeters=CGSizeMake(102,220);
#if defined(__arm64__)
            if (retina) d.sizeInMillimeters=CGSizeMake(25.4*2*width/220,25.4*2*height/220);
#endif
            FPDisplay * __attribute__((objc_precise_lifetime)) screen=[(FPDisplay *)[display alloc] initWithDescriptor:d];
            FPSettings *s=[settings new];
            s.hiDPI=retina ? 1 : 0;
            s.modes=@[[(FPMode *)[mode alloc] initWithWidth:width height:height refreshRate:60.0]];
            if (!screen || ![screen applySettings:s]) return fail(@"WindowServer rejected portrait display");
            CGDirectDisplayID sid=screen.displayID;
            for(int i=0;i<50;i++) {
                [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.1]];
                if (CGDisplayIsActive(sid) && NSScreen.screens.count==2 && i>12) break;
            }
            uint32_t count=0;
            if (CGGetActiveDisplayList(0,NULL,&count)!=kCGErrorSuccess) return fail(@"Cannot enumerate active monitors");
            BOOL negativeSeam=!retina && [env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"seam"] &&
                [env[@"FLYPIN_SEAM_REVERSE"] isEqual:@"1"];
            BOOL resumePin=[env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"pinreturn"] &&
                [env[@"FLYPIN_PIN_RESUME"] isEqual:@"1"];
            BOOL offsetReview=[env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"retake"] &&
                [env[@"FLYPIN_MAC_RETAKE_OFFSET"] isEqual:@"1"];
            if (multi && ([env[@"FLYPIN_MAC_MULTI_ROUTE"] isEqual:@"edgekey"] || negativeSeam || resumePin || offsetReview)) {
                if (sid==main || count!=2 || CGMainDisplayID()!=main || CGDisplayIsInMirrorSet(sid))
                    return fail(@"No isolated side screen");
                if (offsetReview || CGDisplayBounds(sid).origin.x>=0) {
                    CGDisplayConfigRef config=NULL;
                    if (CGBeginDisplayConfiguration(&config)!=kCGErrorSuccess) return fail(@"Display transaction unavailable");
                    if (CGConfigureDisplayOrigin(config,sid,-390,offsetReview ? -96 : 0)!=kCGErrorSuccess) {
                        CGCancelDisplayConfiguration(config);
                        return fail(@"Negative origin unavailable");
                    }
                    if (CGCompleteDisplayConfiguration(config,kCGConfigureForAppOnly)!=kCGErrorSuccess)
                        return fail(@"Negative origin rejected");
                    [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:1.0]];
                }
                if (CGDisplayBounds(sid).origin.x!=-390) return fail(@"Secondary screen did not move to -390");
                if (offsetReview && CGDisplayBounds(sid).origin.y!=-96) return fail(@"Missing vertical offset");
            }
            if (retina && (count!=2 || !useRetinaMode(sid,main,width,height))) return fail(@"No native 2x mode");
            printf("::notice title=Display ids::before=%u after=%u now=%s added=%u CG=%u AppKit=%lu\n",
                   main,CGMainDisplayID(),NSStringFromRect(CGDisplayBounds(main)).UTF8String,
                   sid,count,(unsigned long)NSScreen.screens.count);
            CGRect rect=CGDisplayBounds(sid);
            printf("::notice title=WindowServer::main=%s, test=%s, active=%d, mirror=%d\n",
                   NSStringFromRect(old).UTF8String,NSStringFromRect(rect).UTF8String,
                   CGDisplayIsActive(sid),CGDisplayIsInMirrorSet(sid));
            fflush(stdout);
            // The hosted Apple Silicon desktop can negotiate a new primary
            // resolution when it acquires the second output. Do not set a
            // primary mode. Require a stable, nonmirrored layout before starting.
            CGRect primary=CGDisplayBounds(main);
            [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:1.0]];
            if(main!=CGMainDisplayID() || !CGRectEqualToRect(primary,CGDisplayBounds(main)) ||
               !CGRectEqualToRect(rect,CGDisplayBounds(sid)) || primary.size.width<640 ||
               !CGPointEqualToPoint(primary.origin,CGPointZero) ||
               !CGDisplayIsActive(sid) || CGDisplayIsInMirrorSet(sid) || CGRectIntersectsRect(primary,rect) ||
               rect.size.width!=width || rect.size.height!=height || count!=2)
                return fail(@"No separate requested display");
            if (retina) {
                CGDisplayModeRef secondary=CGDisplayCopyDisplayMode(sid);
                CGDisplayModeRef first=CGDisplayCopyDisplayMode(main);
                if (!first || !secondary) return fail(@"Display mode unavailable");
                size_t w=CGDisplayModeGetPixelWidth(secondary), h=CGDisplayModeGetPixelHeight(secondary);
                size_t pw=CGDisplayModeGetPixelWidth(first), ph=CGDisplayModeGetPixelHeight(first);
                CGDisplayModeRelease(secondary);
                CGDisplayModeRelease(first);
                printf("::notice title=Mac backing pixels::primary=%zux%zu portrait=%zux%zu\n",pw,ph,w,h);
                fflush(stdout);
                if (w!=2*width || h!=2*height || pw!=primary.size.width || ph!=primary.size.height)
                    return fail(@"Expected 1x primary and 2x portrait backing pixels");
            }
            if (env[@"FLYPIN_OWNED_SCREEN"]) {
                NSString *signal=env[@"FLYPIN_OWNED_SCREEN"];
                if (![[signal stringByDeletingLastPathComponent] isEqual:[env[@"RUNNER_TEMP"] stringByStandardizingPath]] ||
                    ![signal.lastPathComponent hasPrefix:@"flypin-display-"]) return fail(@"Invalid host directory");
                if (![[NSString stringWithFormat:@"%u",sid] writeToFile:[signal stringByAppendingString:@".ready"]
                    atomically:YES encoding:NSUTF8StringEncoding error:NULL]) return fail(@"No display handshake");
                while (getppid()!=1 && ![NSFileManager.defaultManager fileExistsAtPath:signal])
                    [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
                return 0;
            }
            NSTask *child=[NSTask new];
            child.executableURL=[NSURL fileURLWithPath:@"/usr/bin/env"];
            child.arguments=multi ? @[@"python3",@"-B",@"-u",@"tests/PickerChecks/mac_multi.py",env[@"RID"],
                env[@"FLYPIN_MAC_MULTI_ROUTE"] ?: @"pin"] :
                @[@"python3",@"tests/PickerChecks/classic_native.py",env[@"RID"],env[@"MAC_CASES"]];
            NSMutableDictionary *childEnv=env.mutableCopy;
            childEnv[@"FLYPIN_NATIVE_PORTRAIT"]=@"1";
            NSString *request=[env[@"RUNNER_TEMP"] stringByAppendingPathComponent:
                [@"flypin-display-" stringByAppendingString:NSUUID.UUID.UUIDString]];
            childEnv[@"FLYPIN_TEST_REMOVE_DISPLAY"]=request;
            child.environment=childEnv;
            NSError *error=nil;
            if(![child launchAndReturnError:&error]) return fail(error.localizedDescription);
            BOOL removing=NO, retired=NO;
            while(child.running) {
                @autoreleasepool {
                    [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
                    if (!removing && [NSFileManager.defaultManager fileExistsAtPath:request]) {
                        // Only drop the output owned by this test. Do not reconfigure a physical screen.
                        removing=YES;
                        screen=nil;
                    }
                    if (removing && !retired && !CGDisplayIsActive(sid) && CGMainDisplayID()==main &&
                        CGGetActiveDisplayList(0,NULL,&count)==kCGErrorSuccess && count==1 && NSScreen.screens.count==1) {
                        retired=[NSFileManager.defaultManager createFileAtPath:[request stringByAppendingString:@".removed"]
                            contents:nil attributes:nil];
                        printf("::notice title=Retired test screen::removed=%u remaining=%u main=%s\n",
                               sid,count,NSStringFromRect(CGDisplayBounds(main)).UTF8String);
                        fflush(stdout);
                    }
                }
            }
            return child.terminationStatus;
        } @catch(NSException *exception) { return fail(exception.reason); }
    }
}
