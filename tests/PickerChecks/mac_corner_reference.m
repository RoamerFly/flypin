// F09-09. A solid, private AppKit source without FlyPin.Save or an encoder.
// Read only the existing preflight-only FlyPin.Capture child's BGRA output.
#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#include <errno.h>
#include <math.h>
#include <stdlib.h>
#include <unistd.h>

static void checkCorner(BOOL condition,NSString *why) {
    if (!condition) {
        fprintf(stderr,"corner reference: %s\n",why.UTF8String);
        exit(1);
    }
}

static void report(NSDictionary *data) {
    NSData *row=[NSJSONSerialization dataWithJSONObject:data options:0 error:NULL];
    checkCorner(row!=nil,@"cannot serialize measurements");
    fwrite(row.bytes,1,row.length,stdout);
    putchar('\n');
    fflush(stdout);
}

@interface ReferenceWindow:NSWindow
@end
@implementation ReferenceWindow
- (BOOL)canBecomeKeyWindow { return YES; }
- (NSRect)constrainFrameRect:(NSRect)frame toScreen:(NSScreen *)screen { return frame; }
@end

@interface ReferenceSurface:NSView
@property(nonatomic) BOOL green;
@end
@implementation ReferenceSurface
- (BOOL)isOpaque { return YES; }
- (void)drawRect:(NSRect)dirty {
    [[NSColor colorWithSRGBRed:0 green:self.green?1:0 blue:self.green?0:1 alpha:1] setFill];
    NSRectFill(self.bounds);
}
@end

static NSWindow *window;
static int width,height;
static void settle(double seconds) {
    NSDate *end=[NSDate dateWithTimeIntervalSinceNow:seconds];
    while (end.timeIntervalSinceNow>0) {
        NSEvent *event=[NSApp nextEventMatchingMask:NSEventMaskAny untilDate:[NSDate dateWithTimeIntervalSinceNow:.01]
            inMode:NSDefaultRunLoopMode dequeue:YES];
        if (event) [NSApp sendEvent:event];
    }
}

// Retain all matching WindowServer rectangles, including duplicates and
// windows already present before the first segment. Do not log unrelated apps.
static NSArray *coverage(void) {
    int pid=getpid();
    checkCorner([NSApp isActive] && [window isKeyWindow] && [window isVisible] &&
        NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier==pid &&
        window.level==CGWindowLevelForKey(8)+2 && NSScreen.screens.count==1 &&
        NSEqualRects(window.frame,NSMakeRect(0,0,width,height)),@"lost private foreground or display");
    NSArray *entries=CFBridgingRelease(CGWindowListCopyWindowInfo(
        kCGWindowListOptionOnScreenOnly|kCGWindowListExcludeDesktopElements,kCGNullWindowID));
    BOOL found=NO;
    NSMutableArray *layers=[NSMutableArray array];
    for (NSDictionary *entry in entries) {
        CGRect r;
        checkCorner(CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)entry[(__bridge id)kCGWindowBounds],&r),
                @"invalid WindowServer bounds");
        if ([entry[(__bridge id)kCGWindowNumber] integerValue]==window.windowNumber) {
            found=[entry[(__bridge id)kCGWindowOwnerPID] intValue]==pid && CGRectEqualToRect(r,CGRectMake(0,0,width,height));
            break;
        }
        if (!CGRectIntersectsRect(r,CGRectMake(0,0,width,height))) continue;
        NSString *owner=entry[(__bridge id)kCGWindowOwnerName];
        BOOL expected=[owner isEqual:@"WindowServer"] || [owner isEqual:@"Window Server"];
        if (!expected && [entry[(__bridge id)kCGWindowAlpha] doubleValue]==0) continue;
        checkCorner(expected && CGRectIntersectsRect(r,CGRectMake(width-64,0,64,48)) &&
             r.size.width<=64 && r.size.height<=48,@"another visible surface above private background");
        [layers addObject:@[@(r.origin.x),@(r.origin.y),@(r.size.width),@(r.size.height),entry[(__bridge id)kCGWindowLayer]]];
    }
    checkCorner(found,@"missing full-screen AppKit source");
    return layers;
}

static int rgbError(const uint8_t *bgra,BOOL green) {
    return MAX(bgra[2],MAX(green?bgra[0]:255-bgra[0],green?255-bgra[1]:bgra[1]));
}

static void reference(ReferenceSurface *page,NSString *phase,BOOL green) {
    checkCorner(window.contentView==page && page.green==green && !page.isFlipped &&
                NSEqualRects(page.bounds,NSMakeRect(0,0,width,height)),@"wrong private source");
    // Draw the actual view's upper-right corner into a known sRGB BGRA8
    // context. Never start a second screen capture or sample the compositor.
    NSRect area=NSMakeRect(width-64,height-48,64,48);
    CGColorSpaceRef srgb=CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    CGContextRef ctx=CGBitmapContextCreate(NULL,64,48,8,64*4,srgb,
        kCGBitmapByteOrder32Little|kCGImageAlphaPremultipliedFirst);
    CGColorSpaceRelease(srgb);
    checkCorner(ctx!=NULL,@"missing sRGB reference context");
    CGContextClearRect(ctx,CGRectMake(0,0,64,48));
    CGContextTranslateCTM(ctx,-area.origin.x,-area.origin.y);
    NSGraphicsContext *target=[NSGraphicsContext graphicsContextWithCGContext:ctx flipped:NO];
    checkCorner(target!=nil,@"missing view rendering context");
    [page displayRectIgnoringOpacity:area inContext:target];
    CGContextFlush(ctx);
    const uint8_t *pixels=CGBitmapContextGetData(ctx);
    checkCorner(pixels!=NULL && CGBitmapContextGetBytesPerRow(ctx)==64*4,@"reference bitmap layout");

    // Keep X265's cache/color-conversion path as paired evidence. Neither
    // its display profile nor NSColor conversion defines our BGRA bytes.
    NSBitmapImageRep *cache=[page bitmapImageRepForCachingDisplayInRect:area];
    [page cacheDisplayInRect:area toBitmapImageRep:cache];
    checkCorner(cache.pixelsWide==64 && cache.pixelsHigh==48,@"reference layout");
    int peak=-1,oldPeak=-1,minAlpha=255;
    NSArray *actual=nil,*legacy=nil;
    for (int y=0;y<48;y++) for (int x=0;x<64;x++) {
        const uint8_t *p=pixels+4*(64*y+x);
        int error=rgbError(p,green);
        minAlpha=MIN(minAlpha,p[3]);
        if (error>peak) {
            peak=error;
            actual=@[@(p[0]),@(p[1]),@(p[2]),@(p[3]),@(x),@(y)];
        }
        NSColor *c=[[cache colorAtX:x y:y] colorUsingColorSpace:NSColorSpace.sRGBColorSpace];
        checkCorner(c && c.alphaComponent>.99,@"missing private reference pixels");
        int converted=(int)lround(255*MAX(c.redComponent,MAX(fabs(c.greenComponent-green),
                                                    fabs(c.blueComponent-!green))));
        if (converted>oldPeak) {
            oldPeak=converted;
            legacy=@[@(lround(255*c.redComponent)),@(lround(255*c.greenComponent)),
                     @(lround(255*c.blueComponent)),@(x),@(y)];
        }
    }
    CGContextRelease(ctx);
    report(@{@"phase":phase,@"layers":coverage(),@"backingPeak":@(peak),@"minAlpha":@(minAlpha),
             @"bgraXY":actual,@"cachePeak":@(oldPeak),@"cacheRGBXY":legacy,
             @"cacheProfile":cache.colorSpace.localizedName?:@"unknown"});
    checkCorner(peak<=12 && minAlpha==255,[NSString stringWithFormat:
        @"%@ private backing did not match, peak=%d alpha=%d BGRA+xy=%@ cachePeak=%d RGB+xy=%@",
        phase,peak,minAlpha,actual,oldPeak,legacy]);
}

// Independent spatial measurement. No conversion, fitted color or excluded
// pixels: the original stream is also compared against pure blue/green below.
static NSDictionary *spatial(const uint8_t *frame,NSArray *layers) {
    int cx=width/2,cy=height/2;
    const uint8_t *center=frame+4*(cy*width+cx);
    int different=0;
    for (int y=cy-8;y<cy+8;y++) for (int x=cx-8;x<cx+8;x++) {
        const uint8_t *p=frame+4*(y*width+x);
        if (p[0]!=center[0] || p[1]!=center[1] || p[2]!=center[2]) different++;
    }
    int bad=0,left=width,top=height,right=-1,bottom=-1,peak=0,hit=0,other=0;
    int corner=0,away=0,bar=0,barBad=0,uncovered=0;
    int barY=width==1920?798:517;
    int from=width==1920?0:4,to=width==1920?16:12;
    const uint8_t *p=frame;
    for (int y=0;y<height;y++) for (int x=0;x<width;x++,p+=4) {
        int error=MAX(abs(p[2]-center[2]),MAX(abs(p[1]-center[1]),abs(p[0]-center[0])));
        peak=MAX(peak,error);
        BOOL inCorner=x>=width-64 && y<48;
        BOOL inBar=x>=width-446 && y>=barY && y<barY+192;
        BOOL prior=x>=width-12 && x<width-4 && y>=from && y<to;
        if (!inCorner) away=MAX(away,error);
        if (inBar) bar=MAX(bar,error);
        if (!prior) other=MAX(other,error);
        if (error<=12) continue;
        bad++;
        if (inCorner) corner++;
        if (inBar) barBad++;
        if (prior) hit++;
        left=MIN(x,left); right=MAX(x,right); top=MIN(y,top); bottom=MAX(y,bottom);
        BOOL covered=NO;
        for (NSArray *r in layers) {
            double a=[r[0] doubleValue],b=[r[1] doubleValue];
            if (x>=a && y>=b && x<a+[r[2] doubleValue] && y<b+[r[3] doubleValue]) { covered=YES; break; }
        }
        if (!covered) uncovered++;
    }
    return @{@"centerRGB":@[@(center[2]),@(center[1]),@(center[0])],@"centerDifferent":@(different),
             @"bad":@(bad),@"peak":@(peak),@"box":bad?@[@(left),@(top),@(right),@(bottom)]:@[],
             @"cornerBad":@(corner),@"outsideCornerPeak":@(away),@"barPeak":@(bar),@"barBad":@(barBad),
             @"uncovered":@(uncovered),@"insideX247":@(hit),@"outsidePeak":@(other)};
}

static void measure(const uint8_t *bgra,NSString *phase,int n,BOOL green,NSArray *layers) {
    NSDictionary *relative=spatial(bgra,layers);
    int affected=0,left=width,top=height,right=-1,bottom=-1,peak=0,other=0,bar=0,hit=0,uncovered=0;
    int barY=width==1920?798:517;
    int from=width==1920?0:4,to=width==1920?16:12;
    for (int y=0;y<height;y++) for (int x=0;x<width;x++,bgra+=4) {
        int error=rgbError(bgra,green);
        peak=MAX(peak,error);
        if (x>=width-446 && y>=barY && y<barY+192) bar=MAX(bar,error);
        BOOL prior=x>=width-12 && x<width-4 && y>=from && y<to;
        if (!prior) other=MAX(other,error);
        if (error<=12) continue;
        affected++;
        if (prior) hit++;
        left=MIN(x,left); right=MAX(x,right); top=MIN(y,top); bottom=MAX(y,bottom);
        BOOL covered=NO;
        for (NSArray *r in layers) {
            double a=[r[0] doubleValue],b=[r[1] doubleValue];
            if (x>=a && y>=b && x<a+[r[2] doubleValue] && y<b+[r[3] doubleValue]) { covered=YES; break; }
        }
        if (!covered) uncovered++;
    }
    report(@{@"phase":phase,@"n":@(n),@"layers":layers,@"bad":@(affected),@"peak":@(peak),
             @"box":affected?@[@(left),@(top),@(right),@(bottom)]:@[],@"insideX247":@(hit),
             @"outsidePeak":@(other),@"barPeak":@(bar),@"uncovered":@(uncovered),@"spatial":relative});
}

static void sample(NSString *capture,BOOL green) {
    NSString *phase=green?@"green":@"blue";
    NSString *w=[@(width) stringValue],*h=[@(height) stringValue];
    NSTask *child=[NSTask new];
    child.executableURL=[NSURL fileURLWithPath:capture];
    child.arguments=@[@"0",@"0",w,h,w,h,@"0",@"0",w,h,@"12"];
    NSPipe *input=[NSPipe pipe],*output=[NSPipe pipe];
    child.standardInput=input;
    child.standardOutput=output;
    NSError *error=nil;
    if (![child launchAndReturnError:&error]) checkCorner(NO,error.localizedDescription?:@"capture launch failed");
    size_t size=(size_t)width*height*4;
    NSMutableData *frame=[NSMutableData dataWithLength:size];
    int count=0,target=green?17:width==1920?16:18;
    while (true) {
        @autoreleasepool {
            size_t used=0;
            while (used<size) {
                ssize_t got=read(output.fileHandleForReading.fileDescriptor,(uint8_t *)frame.mutableBytes+used,size-used);
                if (got<0 && errno==EINTR) continue;
                checkCorner(got>=0,@"read from capture");
                if (!got) break;
                used+=(size_t)got;
            }
            if (!used) break;
            checkCorner(used==size && count<target+10,@"partial or runaway BGRA stream");
            settle(.005);
            measure(frame.bytes,phase,++count,green,coverage());
            if (count==target) [input.fileHandleForWriting writeData:[NSData dataWithBytes:"q" length:1]];
        }
    }
    [child waitUntilExit];
    checkCorner(count>=target && child.terminationStatus==0,@"capture preflight, frame count or child shutdown");
}

int main(int argc,char **argv) {
    @autoreleasepool {
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        checkCorner(argc==2 && [env[@"GITHUB_ACTIONS"] isEqual:@"true"] &&
            [env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] && geteuid()!=0,@"isolated Mac only");
        NSString *capture=[NSString stringWithUTF8String:argv[1]];
        checkCorner([capture isEqual:[env[@"GITHUB_WORKSPACE"] stringByAppendingPathComponent:
            @"artifacts/checks/bin/FlyPin.Save/release/env/recorder/FlyPin.Capture"]],@"wrong helper");
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        [NSApp finishLaunching];
        NSScreen *screen=NSScreen.mainScreen;
        BOOL intel=[env[@"RID"] isEqual:@"osx-x64"];
        width=intel?1920:1024; height=intel?1080:768;
        checkCorner(NSScreen.screens.count==1 && screen.backingScaleFactor==1 &&
            NSEqualRects(screen.frame,NSMakeRect(0,0,width,height)),
            [NSString stringWithFormat:@"not X247 geometry %@ x %.1f",NSStringFromRect(screen.frame),screen.backingScaleFactor]);
        window=[[ReferenceWindow alloc] initWithContentRect:screen.frame styleMask:NSWindowStyleMaskBorderless
            backing:NSBackingStoreBuffered defer:NO];
        window.hasShadow=NO;
        window.animationBehavior=NSWindowAnimationBehaviorNone;
        window.level=CGWindowLevelForKey(8)+2;
        window.colorSpace=NSColorSpace.sRGBColorSpace;
        ReferenceSurface *page=[[ReferenceSurface alloc] initWithFrame:screen.frame];
        window.contentView=page;
        [window setFrame:screen.frame display:YES];
        [window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
        settle(.8);
        reference(page,@"before",NO);
        sample(capture,NO);
        settle(.45);
        reference(page,@"between",NO);
        page.green=YES;
        [page setNeedsDisplay:YES];
        [window display];
        settle(.45);
        reference(page,@"resume",YES);
        sample(capture,YES);
        settle(1.2);
        reference(page,@"after",YES);
        [window orderOut:nil];
    }
    return 0;
}
