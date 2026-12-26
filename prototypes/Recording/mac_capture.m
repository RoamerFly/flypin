// One ScreenCaptureKit segment. BGRA goes only to the parent recorder.
// Closing the control pipe (including parent death) releases screen capture.
#import <Cocoa/Cocoa.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <CoreMedia/CoreMedia.h>
#import <CoreVideo/CoreVideo.h>
#include <unistd.h>

static void fail(NSString *message) {
    fprintf(stderr, "FlyPin capture: %s\n", message.UTF8String);
    exit(1);
}

@interface FrameSource : NSObject <SCStreamDelegate, SCStreamOutput>
@property(nonatomic, strong) NSData *latest;
@property(nonatomic) size_t width;
@property(nonatomic) size_t height;
@end

@implementation FrameSource
- (void)stream:(SCStream *)stream didStopWithError:(NSError *)error {
    fail(error.localizedDescription);
}
- (void)stream:(SCStream *)stream didOutputSampleBuffer:(CMSampleBufferRef)sample
        ofType:(SCStreamOutputType)type {
    if (type != SCStreamOutputTypeScreen || !CMSampleBufferIsValid(sample)) return;
    NSArray *metadata = (__bridge NSArray *)CMSampleBufferGetSampleAttachmentsArray(sample, false);
    NSNumber *status = [metadata.firstObject objectForKey:SCStreamFrameInfoStatus];
    if (!status || status.integerValue == SCFrameStatusIdle) return;
    if (status.integerValue != SCFrameStatusComplete) {
        if (status.integerValue == SCFrameStatusStopped || status.integerValue == SCFrameStatusSuspended)
            fail(@"screen stream interrupted");
        return;
    }
    CVPixelBufferRef buffer = CMSampleBufferGetImageBuffer(sample);
    if (!buffer || CVPixelBufferGetPixelFormatType(buffer) != kCVPixelFormatType_32BGRA ||
        CVPixelBufferGetWidth(buffer) != self.width || CVPixelBufferGetHeight(buffer) != self.height)
        fail(@"display geometry changed");
    if (CVPixelBufferLockBaseAddress(buffer, kCVPixelBufferLock_ReadOnly) != kCVReturnSuccess)
        fail(@"unable to read display");
    size_t row = self.width * 4;
    NSMutableData *frame = [NSMutableData dataWithLength:row * self.height];
    const uint8_t *src = CVPixelBufferGetBaseAddress(buffer);
    size_t stride = CVPixelBufferGetBytesPerRow(buffer);
    for (size_t y = 0; y < self.height; y++)
        memcpy((uint8_t *)frame.mutableBytes + y * row, src + y * stride, row);
    CVPixelBufferUnlockBaseAddress(buffer, kCVPixelBufferLock_ReadOnly);
    self.latest = frame;
}
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        if (argc != 12) return 2;
        // Display bounds in global screen points, preview dimensions and crop in pixels.
        int x=atoi(argv[1]), y=atoi(argv[2]), w=atoi(argv[3]), h=atoi(argv[4]);
        int pw=atoi(argv[5]), ph=atoi(argv[6]), l=atoi(argv[7]), t=atoi(argv[8]);
        int width=atoi(argv[9]), height=atoi(argv[10]), fps=atoi(argv[11]);
        if (w<=0 || h<=0 || pw<=0 || ph<=0 || l<0 || t<0 || width<2 || height<2 ||
            width>pw-l || height>ph-t || (int64_t)width*height>32000000 || fps!=12) return 2;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
        [NSApp finishLaunching];
        if (!CGPreflightScreenCaptureAccess() && !CGRequestScreenCaptureAccess())
            fail(@"screen capture permission required");
        __block SCShareableContent *content = nil;
        [SCShareableContent getShareableContentExcludingDesktopWindows:NO onScreenWindowsOnly:YES
            completionHandler:^(SCShareableContent *list, NSError *error) {
                if (!list) fail(error.localizedDescription);
                dispatch_async(dispatch_get_main_queue(), ^{ content = list; });
            }];
        while (!content) [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:.02]];
        SCDisplay *target = nil;
        CGRect bounds = CGRectMake(x,y,w,h);
        for (SCDisplay *display in content.displays)
            if (CGRectEqualToRect(CGDisplayBounds(display.displayID), bounds)) {
                if (target) fail(@"ambiguous display");
                target = display;
            }
        if (!target) fail(@"display layout changed");
        SCContentFilter *filter = [[SCContentFilter alloc] initWithDisplay:target excludingWindows:@[]];
        SCStreamConfiguration *config = [SCStreamConfiguration new];
        config.width=width;
        config.height=height;
        config.sourceRect=CGRectMake((double)l*w/pw,(double)t*h/ph,(double)width*w/pw,(double)height*h/ph);
        config.minimumFrameInterval=CMTimeMake(1, fps);
        config.pixelFormat=kCVPixelFormatType_32BGRA;
        config.showsCursor=NO;
        config.queueDepth=4;
        FrameSource *frames = [FrameSource new];
        frames.width=width;
        frames.height=height;
        SCStream *stream = [[SCStream alloc] initWithFilter:filter configuration:config delegate:frames];
        dispatch_queue_t queue = dispatch_queue_create("flypin.capture", DISPATCH_QUEUE_SERIAL);
        NSError *error = nil;
        if (![stream addStreamOutput:frames type:SCStreamOutputTypeScreen sampleHandlerQueue:queue error:&error])
            fail(error.localizedDescription);
        [stream startCaptureWithCompletionHandler:^(NSError *failure) {
            if (failure) fail(failure.localizedDescription);
        }];
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
            char byte;
            if (read(STDIN_FILENO, &byte, 1) != 1 || byte != 'q') _exit(3);
            dispatch_async(queue, ^{
                [stream stopCaptureWithCompletionHandler:^(NSError *failure) {
                    if (failure) fail(failure.localizedDescription);
                    dispatch_async(queue, ^{ exit(0); });
                }];
            });
        });
        dispatch_source_t clock = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,queue);
        dispatch_source_set_timer(clock,DISPATCH_TIME_NOW,NSEC_PER_SEC/fps,NSEC_PER_MSEC);
        dispatch_source_set_event_handler(clock, ^{
            @autoreleasepool {
                if (!CGRectEqualToRect(CGDisplayBounds(target.displayID), bounds)) fail(@"display moved");
                NSData *image = frames.latest;
                if (!image) return;
                const uint8_t *bytes = image.bytes;
                size_t remaining = image.length;
                while (remaining) {
                    ssize_t n = write(STDOUT_FILENO, bytes, remaining);
                    if (n<=0) _exit(4);
                    remaining-=n;
                    bytes+=n;
                }
            }
        });
        dispatch_resume(clock);
        [NSRunLoop.currentRunLoop run];
        dispatch_source_cancel(clock);
    }
    return 1;
}
