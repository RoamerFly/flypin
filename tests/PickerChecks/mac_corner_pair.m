// Compare a full display stream and a private window stream without changing
// any system layer. No pixels, titles or unrelated application names leave memory.
#import <AppKit/AppKit.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <mach/mach_time.h>
#include <unistd.h>
#include <math.h>

#if defined(__x86_64__)
enum { W=1920,H=1080,expectedMajor=15 };
static NSString *const architecture=@"osx-x64";
#else
enum { W=1024,H=768,expectedMajor=26 };
static NSString *const architecture=@"osx-arm64";
#endif
enum { CW=64,CH=48,phases=5 };
static const int rgb[phases][3]={{0,0,0},{255,255,255},{128,128,128},{0,0,255},{0,255,0}};
static const char *names[phases]={"black","white","gray","blue","green"};
static NSWindow *source;
static double milliseconds;
static int current;
static void requirePair(BOOL ok,const char *message) {
    if (!ok) { fprintf(stderr,"::error title=Mac F09-09 pair::seq=%d %s\n",current,message); exit(2); }
}
static void spin(double seconds) {
    NSDate *until=[NSDate dateWithTimeIntervalSinceNow:seconds];
    while (until.timeIntervalSinceNow>0) {
        NSEvent *event=[NSApp nextEventMatchingMask:NSEventMaskAny untilDate:[NSDate dateWithTimeIntervalSinceNow:.008]
            inMode:NSDefaultRunLoopMode dequeue:YES];
        if (event) [NSApp sendEvent:event];
    }
}
static void waitFor(BOOL (^ready)(void)) {
    NSDate *limit=[NSDate dateWithTimeIntervalSinceNow:8];
    while (!ready() && limit.timeIntervalSinceNow>0) spin(.02);
    requirePair(ready(),"ScreenCaptureKit operation timed out");
}
@interface PairWindow:NSWindow
@end
@implementation PairWindow
- (BOOL)canBecomeKeyWindow { return YES; }
- (NSRect)constrainFrameRect:(NSRect)frame toScreen:(NSScreen *)screen { return frame; }
@end
@interface PairView:NSView
@end
@implementation PairView
- (BOOL)isOpaque { return YES; }
- (void)drawRect:(NSRect)dirty {
    const int *color=rgb[current?(current-1)%phases:0];
    [[NSColor colorWithSRGBRed:color[0]/255. green:color[1]/255. blue:color[2]/255. alpha:1] setFill];
    NSRectFill(self.bounds);
    for (int i=0;i<8;i++) {
        CGFloat v=((0x80|current)>>i)&1;
        [[NSColor colorWithSRGBRed:v green:v blue:v alpha:1] setFill];
        NSRectFill(NSMakeRect(W/2-64+16*i,H/2-8,16,16));
    }
}
@end

// Sample visible rectangles immediately around delivery. Only the WindowServer
// category above our opaque source is allowed. Rectangle overlap is not proof
// of a particular system surface's identity.
static NSArray *coverage(void) {
    requirePair(source.isKeyWindow && NSApp.isActive && NSScreen.screens.count==1 &&
        NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier==getpid() &&
        NSEqualRects(source.frame,NSMakeRect(0,0,W,H)),"lost isolated foreground");
    NSArray *windows=CFBridgingRelease(CGWindowListCopyWindowInfo(
        kCGWindowListOptionOnScreenOnly|kCGWindowListExcludeDesktopElements,kCGNullWindowID));
    NSMutableArray *above=[NSMutableArray array];
    for (NSDictionary *entry in windows) {
        NSNumber *number=entry[(__bridge id)kCGWindowNumber];
        if (number.integerValue==source.windowNumber) {
            requirePair([entry[(__bridge id)kCGWindowOwnerPID] intValue]==getpid(),"wrong owner");
            return above;
        }
        CGRect r;
        requirePair(CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)entry[(__bridge id)kCGWindowBounds],&r),
            "missing bounds");
        if (!CGRectIntersectsRect(r,CGRectMake(0,0,W,H))) continue;
        NSString *owner=entry[(__bridge id)kCGWindowOwnerName];
        BOOL system=[owner isEqual:@"WindowServer"] || [owner isEqual:@"Window Server"];
        if (!system && [entry[(__bridge id)kCGWindowAlpha] doubleValue]==0) continue;
        requirePair(system,"unexpected foreground layer");
        [above addObject:@[number,entry[(__bridge id)kCGWindowLayer],@(r.origin.x),@(r.origin.y),
            @(r.size.width),@(r.size.height),entry[(__bridge id)kCGWindowAlpha]?:@(-1)]];
    }
    requirePair(NO,"test window disappeared");
    return nil;
}
static BOOL covered(NSArray *layers,int x,int y) {
    for (NSArray *r in layers) {
        if (CGRectContainsPoint(CGRectMake([r[2] doubleValue],[r[3] doubleValue],[r[4] doubleValue],
            [r[5] doubleValue]),CGPointMake(x+.5,y+.5))) return YES;
    }
    return NO;
}
@interface PairFrame:NSObject
@property uint64_t tick;
@property(nonatomic,strong) NSData *bytes;
@property(nonatomic,strong) NSArray *layers;
@end
@implementation PairFrame
@end
@interface PairOutput:NSObject <SCStreamOutput,SCStreamDelegate>
@property(nonatomic,strong) NSMutableArray<PairFrame *> *frames;
@property BOOL display;
@end
@implementation PairOutput
- (void)stream:(SCStream *)stream didStopWithError:(NSError *)error {
    requirePair(NO,"unexpected stream termination");
}
- (void)stream:(SCStream *)stream didOutputSampleBuffer:(CMSampleBufferRef)sample ofType:(SCStreamOutputType)type {
    if (!current || type!=SCStreamOutputTypeScreen || !CMSampleBufferIsValid(sample)) return;
    NSArray *meta=(__bridge NSArray *)CMSampleBufferGetSampleAttachmentsArray(sample,false);
    NSDictionary *m=meta.firstObject;
    if (!m[SCStreamFrameInfoStatus] || [m[SCStreamFrameInfoStatus] integerValue]!=SCFrameStatusComplete) return;
    CVPixelBufferRef image=CMSampleBufferGetImageBuffer(sample);
    requirePair(image && CVPixelBufferGetPixelFormatType(image)==kCVPixelFormatType_32BGRA &&
        CVPixelBufferGetWidth(image)==W && CVPixelBufferGetHeight(image)==H,"stream format or bounds");
    requirePair(CVPixelBufferLockBaseAddress(image,kCVPixelBufferLock_ReadOnly)==0,"pixel lock");
    const uint8_t *base=CVPixelBufferGetBaseAddress(image);
    size_t stride=CVPixelBufferGetBytesPerRow(image);
    int tag=0;
    for (int i=0;i<8;i++) {
        const uint8_t *bit=base+(H/2)*stride+(W/2-56+16*i)*4;
        if (bit[0]>127) tag|=1<<i;
    }
    if (tag==(0x80|current) && self.frames.count<8) {
        PairFrame *frame=[PairFrame new];
        frame.tick=[m[SCStreamFrameInfoDisplayTime] unsignedLongLongValue];
        requirePair(frame.tick>0,"missing display timestamp");
        NSMutableData *data=[NSMutableData dataWithLength:W*H*4];
        for (int y=0;y<H;y++) memcpy((uint8_t *)data.mutableBytes+y*W*4,base+y*stride,W*4);
        frame.bytes=data;
        frame.layers=self.display?coverage():@[];
        [self.frames addObject:frame];
    }
    CVPixelBufferUnlockBaseAddress(image,kCVPixelBufferLock_ReadOnly);
}
@end

static SCStream *start(SCContentFilter *filter, PairOutput *output,BOOL display) {
    output.display=display;
    output.frames=[NSMutableArray array];
    SCStreamConfiguration *config=[SCStreamConfiguration new];
    config.width=W; config.height=H;
    if (display) config.sourceRect=CGRectMake(0,0,W,H);
    else config.ignoreShadowsSingleWindow=YES;
    config.minimumFrameInterval=CMTimeMake(1,12);
    config.pixelFormat=kCVPixelFormatType_32BGRA;
    config.colorSpaceName=kCGColorSpaceSRGB;
    config.showsCursor=NO;
    config.queueDepth=4;
    SCStream *stream=[[SCStream alloc] initWithFilter:filter configuration:config delegate:output];
    requirePair([stream addStreamOutput:output type:SCStreamOutputTypeScreen
        sampleHandlerQueue:dispatch_get_main_queue() error:NULL],"could not attach output");
    __block BOOL ready=NO;
    [stream startCaptureWithCompletionHandler:^(NSError *error) {
        requirePair(!error,"could not start stream");
        dispatch_async(dispatch_get_main_queue(),^{ready=YES;});
    }];
    waitFor(^BOOL{ return ready; });
    return stream;
}
static void stop(SCStream *stream) {
    __block BOOL done=NO;
    [stream stopCaptureWithCompletionHandler:^(NSError *error) {
        requirePair(!error,"could not stop stream");
        dispatch_async(dispatch_get_main_queue(),^{done=YES;});
    }];
    waitFor(^BOOL{ return done; });
}
static int samples[phases][CW*CH][3];
static int allBad,allOutside,allMiss,allSource,allRaw,allPeak,matched;
static double maxGap;
static void measure(PairOutput *window,PairOutput *display) {
    PairFrame *a=nil,*b=nil;
    double gap=1e9;
    for (PairFrame *w in window.frames) for (PairFrame *d in display.frames) {
        double dt=fabs((double)w.tick-(double)d.tick)*milliseconds;
        if (dt<gap) { gap=dt; a=w; b=d; }
    }
    printf("sequence=%d windowSamples=%lu displaySamples=%lu gapMs=%.3f\n",current,
        (unsigned long)window.frames.count,(unsigned long)display.frames.count,gap);
    requirePair(a && b && gap<=100,"missing same-sequence frame pair within 100 ms");
    int phase=(current-1)%phases;
    int left=W,top=H,right=-1,bottom=-1,bad=0,outside=0,uncovered=0,sourceBad=0,raw=0,peak=0,outPeak=0;
    const uint8_t *u=a.bytes.bytes,*v=b.bytes.bytes;
    for (int y=0;y<H;y++) for (int x=0;x<W;x++,u+=4,v+=4) {
        BOOL marker=y>=H/2-8 && y<H/2+8 && x>=W/2-64 && x<W/2+64;
        BOOL corner=x>=W-CW && y<CH;
        int delta=0,src=0,dst=0;
        for (int c=0;c<3;c++) {
            int want=marker ? 255*(((0x80|current)>>((x-W/2+64)/16))&1) : rgb[phase][c];
            int from=u[2-c],to=v[2-c];
            if (corner) samples[phase][y*CW+x-(W-CW)][c]=to;
            delta=MAX(delta,abs(from-to));
            src=MAX(src,abs(from-want)); dst=MAX(dst,abs(to-want));
        }
        sourceBad+=src>12; raw+=dst>12;
        peak=MAX(peak,delta);
        if (!corner) outPeak=MAX(outPeak,delta);
        if (delta<=12) continue;
        bad++;
        if (!corner) outside++;
        if (!covered(b.layers,x,y)) uncovered++;
        left=MIN(left,x);right=MAX(right,x);top=MIN(top,y);bottom=MAX(bottom,y);
    }
    NSData *layers=[NSJSONSerialization dataWithJSONObject:b.layers options:0 error:NULL];
    printf("%s ticks=%llu/%llu sourceBad=%d displayBad=%d pairBad=%d peak=%d box=%d,%d..%d,%d outside=%d outPeak=%d uncovered=%d layers=%.*s\n",
        names[phase],(unsigned long long)a.tick,(unsigned long long)b.tick,sourceBad,raw,bad,peak,
        left,top,right,bottom,outside,outPeak,uncovered,(int)layers.length,(const char *)layers.bytes);
    allBad+=bad; allOutside+=outside; allMiss+=uncovered; allSource+=sourceBad;
    allRaw+=raw; allPeak=MAX(allPeak,outPeak); maxGap=MAX(maxGap,gap); matched++;
}
// Compare two possible blending spaces. These estimates describe consistency
// with a stationary translucent overlay; they do not identify a system window.
static double linear(double s) { return s<=.04045?s/12.92:pow((s+.055)/1.055,2.4); }
static double encoded(double l) { return l<=.0031308?l*12.92:1.055*pow(l,1/2.4)-.055; }
static void predict(void) {
    for (int model=0;model<2;model++) {
        int affected=0,invalid=0,failed[3]={0},peak[3]={0};
        for (int p=0;p<CW*CH;p++) {
            BOOL changed=NO;
            for (int i=0;i<phases;i++) for (int c=0;c<3;c++)
                if (abs(samples[i][p][c]-rgb[i][c])>12) changed=YES;
            if (!changed) continue;
            affected++;
            double black[3],transmission=0;
            for (int c=0;c<3;c++) {
                double lo=samples[0][p][c]/255.,hi=samples[1][p][c]/255.;
                black[c]=model?linear(lo):lo;
                transmission+=((model?linear(hi):hi)-black[c])/3.;
            }
            if (transmission<0 || transmission>1.000001) invalid++;
            for (int i=2;i<phases;i++) {
                int err=0;
                for (int c=0;c<3;c++) {
                    double s=rgb[i][c]/255.;
                    double a=black[c]+transmission*(model?linear(s):s);
                    int estimate=(int)lround(255*(model?encoded(a):a));
                    err=MAX(err,abs(samples[i][p][c]-estimate));
                }
                failed[i-2]+=err>12; peak[i-2]=MAX(peak[i-2],err);
            }
        }
        printf("::notice title=Mac F09-09 overlay::round=%d model=%s affected=%d invalid=%d gray/blue/green residualOver12=%d/%d/%d peaks=%d/%d/%d\n",
            current/phases,model?"linear":"sRGB",affected,invalid,failed[0],failed[1],failed[2],peak[0],peak[1],peak[2]);
    }
}

int main(void) {
    @autoreleasepool {
        setbuf(stdout,NULL);
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        requirePair([env[@"GITHUB_ACTIONS"] isEqual:@"true"] && [env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] &&
            [env[@"RUNNER_OS"] isEqual:@"macOS"] && [env[@"RID"] isEqual:architecture] &&
            NSProcessInfo.processInfo.operatingSystemVersion.majorVersion==expectedMajor && geteuid()!=0,"unexpected hosted desktop");
        mach_timebase_info_data_t timebase;
        mach_timebase_info(&timebase);
        milliseconds=timebase.numer/(double)timebase.denom/1e6;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        [NSApp finishLaunching];
        NSScreen *screen=NSScreen.mainScreen;
        requirePair(NSScreen.screens.count==1 && screen.backingScaleFactor==1 &&
            NSEqualRects(screen.frame,NSMakeRect(0,0,W,H)),"expected X410 display geometry");
        requirePair(CGPreflightScreenCaptureAccess(),"no existing screen access");
        source=[[PairWindow alloc] initWithContentRect:screen.frame styleMask:NSWindowStyleMaskBorderless
            backing:NSBackingStoreBuffered defer:NO];
        source.hasShadow=NO;
        source.animationBehavior=NSWindowAnimationBehaviorNone;
        source.level=CGWindowLevelForKey(8)+2;
        source.colorSpace=NSColorSpace.sRGBColorSpace;
        PairView *page=[[PairView alloc] initWithFrame:screen.frame];
        source.contentView=page;
        [source setFrame:screen.frame display:YES];
        [source makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
        spin(.8);
        coverage();
        __block SCShareableContent *list=nil;
        [SCShareableContent getShareableContentExcludingDesktopWindows:NO onScreenWindowsOnly:YES
            completionHandler:^(SCShareableContent *items,NSError *error){
                requirePair(items!=nil,"missing shareable content");
                dispatch_async(dispatch_get_main_queue(),^{list=items;});
            }];
        waitFor(^BOOL{ return list!=nil; });
        SCWindow *own=nil;
        for (SCWindow *item in list.windows)
            if (item.windowID==source.windowNumber && item.owningApplication.processID==getpid()) own=item;
        requirePair(own && CGRectEqualToRect(own.frame,CGRectMake(0,0,W,H)) && list.displays.count==1 &&
            list.displays.firstObject.displayID==CGMainDisplayID(),"incorrect window or display identity");
        PairOutput *window=[PairOutput new],*display=[PairOutput new];
        SCStream *d=start([[SCContentFilter alloc] initWithDisplay:list.displays.firstObject excludingWindows:@[]],display,YES);
        SCStream *w=start([[SCContentFilter alloc] initWithDesktopIndependentWindow:own],window,NO);
        spin(.6);
        for (int n=1;n<=3*phases;n++) @autoreleasepool {
            [window.frames removeAllObjects]; [display.frames removeAllObjects];
            coverage();
            current=n;
            [page setNeedsDisplay:YES];
            [source display];
            spin(.50);
            measure(window,display);
            if (n%phases==0) predict();
        }
        current=0;
        stop(w); stop(d);
        [source orderOut:nil];
        printf("::notice title=Mac F09-09 pair::pairs=%d maxGapMs=%.3f windowBad=%d displayBad=%d deltaBad=%d outside=%d outsidePeak=%d uncovered=%d\n",
            matched,maxGap,allSource,allRaw,allBad,allOutside,allPeak,allMiss);
        requirePair(allSource==0 && allRaw>0 && allBad>0 && allOutside==0 && allMiss==0,
            "did not isolate the display-only corner residual");
        puts("Isolated the pairwise display difference only. Absolute full-screen color check remains failed.");
    }
    return 0;
}
