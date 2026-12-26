// macOS 15: record only our generated test window and verify capture completion.
#import <Cocoa/Cocoa.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <AVFoundation/AVFoundation.h>
#import <QuartzCore/QuartzCore.h>

static void check(BOOL success, NSString *reason) {
    if (!success) {
        NSLog(@"P05 FAIL %@", reason);
        exit(1);
    }
}

static void pump(double seconds) {
    [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:seconds]];
}

static void waitFor(BOOL (^condition)(void)) {
    NSDate *limit = [NSDate dateWithTimeIntervalSinceNow:15];
    while (!condition() && limit.timeIntervalSinceNow > 0) pump(0.02);
    check(condition(), @"ScreenCaptureKit callback timeout");
}

@interface Recorder : NSObject <SCRecordingOutputDelegate, SCStreamDelegate, SCStreamOutput>
@property(atomic) BOOL sawTail;
@property(atomic) NSUInteger samples;
@property(nonatomic) BOOL measuring;
@property(nonatomic) BOOL bright;
@property(nonatomic) double firstTime;
@property(atomic) BOOL started;
@property(atomic) BOOL finished;
@end

@implementation Recorder
// Observe the synthetic window only. No frame or audio is persisted by this
// callback. The MP4 decoder independently verifies what reached the encoder.
- (void)stream:(SCStream *)stream didOutputSampleBuffer:(CMSampleBufferRef)sample
        ofType:(SCStreamOutputType)type {
    if (type != SCStreamOutputTypeScreen || !CMSampleBufferIsValid(sample)) return;
    CVPixelBufferRef buffer = CMSampleBufferGetImageBuffer(sample);
    if (!buffer || CVPixelBufferGetPixelFormatType(buffer) != kCVPixelFormatType_32BGRA) return;
    if (CVPixelBufferLockBaseAddress(buffer, kCVPixelBufferLock_ReadOnly) != kCVReturnSuccess) return;
    const uint8_t *data = CVPixelBufferGetBaseAddress(buffer);
    if (data && CVPixelBufferGetHeight(buffer) && CVPixelBufferGetWidth(buffer)) {
        const uint8_t *pixel = data + (CVPixelBufferGetHeight(buffer) / 2) *
            CVPixelBufferGetBytesPerRow(buffer) + 4 * (CVPixelBufferGetWidth(buffer) / 2);
        double pts = CMTimeGetSeconds(CMSampleBufferGetPresentationTimeStamp(sample));
        if (self.started && !self.measuring) { self.measuring = YES; self.firstTime = pts; }
        self.samples++;
        BOOL bright = pixel[1] > 128;
        if (bright != self.bright) {
            self.bright = bright;
            NSLog(@"P05 capture edge %d at %.3f", bright, pts - self.firstTime);
        }
        if (pixel[0] >= 60 && pixel[0] < 122 && pixel[1] >= 60 && pixel[1] < 122 &&
            pixel[2] >= 60 && pixel[2] < 122) self.sawTail = YES;
    }
    CVPixelBufferUnlockBaseAddress(buffer, kCVPixelBufferLock_ReadOnly);
}
- (void)recordingOutputDidStartRecording:(SCRecordingOutput *)output {
    self.started = YES;
}
- (void)recordingOutputDidFinishRecording:(SCRecordingOutput *)output {
    self.finished = YES;
}
- (void)recordingOutput:(SCRecordingOutput *)output didFailWithError:(NSError *)error {
    check(NO, error.localizedDescription);
}
- (void)stream:(SCStream *)stream didStopWithError:(NSError *)error {
    check(NO, error.localizedDescription);
}
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        if (argc != 2 || !getenv("GITHUB_ACTIONS")) return 2;
        [NSApplication sharedApplication];
        [NSApp finishLaunching];
        check(CGPreflightScreenCaptureAccess(), @"Missing screen permission");
        NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(80,60,320,160)
            styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        window.hasShadow = NO;
        window.backgroundColor = NSColor.blackColor;
        // Keep the marker surface allocated. Changing the NSWindow background
        // on every tick can block in software drawing on a virtual desktop.
        window.contentView.wantsLayer = YES;
        CALayer *marker = [CALayer layer];
        marker.frame = window.contentView.bounds;
        [window.contentView.layer addSublayer:marker];
        marker.backgroundColor = NSColor.blackColor.CGColor;
        [window orderFrontRegardless];
        [window display];
        pump(0.4);
        NSInteger number = window.windowNumber;
        __block SCWindow *target = nil;
        [SCShareableContent getShareableContentExcludingDesktopWindows:YES onScreenWindowsOnly:YES
            completionHandler:^(SCShareableContent *list, NSError *error) {
                dispatch_async(dispatch_get_main_queue(), ^{
                    check(list != nil, error.localizedDescription);
                    for (SCWindow *item in list.windows)
                        if (item.windowID == number) target = item;
                    check(target != nil, @"Test window missing");
                });
            }];
        waitFor(^BOOL{ return target != nil; });
        SCContentFilter *filter = [[SCContentFilter alloc] initWithDesktopIndependentWindow:target];
        SCStreamConfiguration *config = [SCStreamConfiguration new];
        config.queueDepth = 6;
        config.pixelFormat = kCVPixelFormatType_32BGRA;
        config.width = 320;
        config.height = 160;
        config.minimumFrameInterval = CMTimeMake(1, 20);
        config.showsCursor = NO;
        config.ignoreShadowsSingleWindow = YES;
        config.capturesAudio = NO;
        Recorder *delegate = [Recorder new];
        SCStream *stream = [[SCStream alloc] initWithFilter:filter configuration:config delegate:delegate];
        SCRecordingOutputConfiguration *file = [SCRecordingOutputConfiguration new];
        file.outputURL = [NSURL fileURLWithPath:@(argv[1])];
        file.outputFileType = AVFileTypeMPEG4;
        file.videoCodecType = AVVideoCodecTypeH264;
        SCRecordingOutput *output = [[SCRecordingOutput alloc] initWithConfiguration:file delegate:delegate];
        NSError *error = nil;
        dispatch_queue_t queue = dispatch_queue_create("org.flypin.fixture.samples", DISPATCH_QUEUE_SERIAL);
        BOOL observing = [stream addStreamOutput:delegate type:SCStreamOutputTypeScreen
            sampleHandlerQueue:queue error:&error];
        check(observing, error.localizedDescription);
        // Prepare the synthetic window before attaching the file sink. This
        // also makes capture startup observable separately from file duration.
        CABasicAnimation *warm = [CABasicAnimation animationWithKeyPath:@"backgroundColor"];
        warm.fromValue = (__bridge id)NSColor.blackColor.CGColor;
        warm.toValue = (__bridge id)[NSColor colorWithSRGBRed:.12 green:.12 blue:.12 alpha:1].CGColor;
        warm.duration = .25;
        warm.autoreverses = YES;
        warm.repeatCount = 100;
        [marker addAnimation:warm forKey:@"warmup"];
        [CATransaction flush];
        double prepare = NSProcessInfo.processInfo.systemUptime;
        [stream startCaptureWithCompletionHandler:^(NSError *failure) {
            check(failure == nil, failure.localizedDescription);
        }];
        waitFor(^BOOL{ return delegate.samples >= 20; });
        NSLog(@"P05 prepared in %.3f s", NSProcessInfo.processInfo.systemUptime - prepare);
        BOOL added = [stream addRecordingOutput:output error:&error];
        check(added, error.localizedDescription);
        waitFor(^BOOL{ return delegate.started; });
        NSUInteger previousSamples = delegate.samples;
        // Submit the complete synthetic schedule once. A busy UI thread
        // must not be responsible for hitting each display deadline.
        NSMutableArray *levels = [NSMutableArray array];
        NSMutableArray *times = [NSMutableArray array];
        for (int i = 0; i <= 60; i++) {
            BOOL bright = (i >= 12 && i < 22) || (i >= 36 && i < 46);
            CGFloat intensity = (i >= 57 ? .33 : (bright ? .90 : .04)) + .04 * (i % 2);
            NSColor *color = [NSColor colorWithSRGBRed:intensity green:intensity blue:intensity alpha:1];
            [levels addObject:(__bridge id)color.CGColor];
            [times addObject:@(i / 60.0)];
        }
        CAKeyframeAnimation *pulse = [CAKeyframeAnimation animationWithKeyPath:@"backgroundColor"];
        pulse.values = levels;
        pulse.keyTimes = times;
        pulse.calculationMode = kCAAnimationDiscrete;
        pulse.duration = 3.0;
        double start = NSProcessInfo.processInfo.systemUptime;
        [CATransaction begin];
        [CATransaction setDisableActions:YES];
        [marker removeAnimationForKey:@"warmup"];
        marker.backgroundColor = (__bridge CGColorRef)levels.lastObject;
        [marker addAnimation:pulse forKey:@"recording-fixture"];
        [CATransaction commit];
        [CATransaction flush];
        while (YES) {
            double elapsed = NSProcessInfo.processInfo.systemUptime - start;
            if (elapsed >= 3.0 && delegate.sawTail) break;
            check(elapsed < 4.0, @"Capture never delivered the end marker");
            pump(0.01);
        }
        NSLog(@"P05 source elapsed %.3f samples %lu tail %d",
              NSProcessInfo.processInfo.systemUptime - start, (unsigned long)(delegate.samples - previousSamples), delegate.sawTail);
        [stream stopCaptureWithCompletionHandler:^(NSError *failure) {
            check(failure == nil, failure.localizedDescription);
        }];
        waitFor(^BOOL{ return delegate.finished; });
        puts("P05 ScreenCaptureKit finished writing single-window MP4");
    }
    return 0;
}
