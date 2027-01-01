// One ScreenCaptureKit segment. BGRA goes only to the parent recorder.
// Closing the control pipe (including parent death) releases screen capture.
#import <Cocoa/Cocoa.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <CoreMedia/CoreMedia.h>
#import <CoreVideo/CoreVideo.h>
#include <unistd.h>
#include <math.h>
#include <stdlib.h>
#import <AudioToolbox/AudioToolbox.h>

static void fail(NSString *message) {
    fprintf(stderr, "FlyPin capture: %s\n", message.UTF8String);
    exit(1);
}

static void sendBytes(const uint8_t *bytes, size_t remaining) {
    while (remaining) {
        ssize_t n = write(STDOUT_FILENO, bytes, remaining);
        if (n<=0) _exit(4);
        remaining-=n;
        bytes+=n;
    }
}

// Both callbacks and the timer share the capture queue. A separate serial
// queue writes complete pairs so backpressure cannot stall input callbacks.
enum { StereoBytes = 2 * sizeof(int16_t), SamplesPerFrame = 4000, MaxPeriods = 12, MaxSamples = (MaxPeriods + 2) * SamplesPerFrame };
// Keep the time and length of a PCM buffer in the same units. SCK timestamps
// are on the host clock; callback arrival can lag it by several pictures.
static int64_t sampleTick(CMTime time) {
    double seconds = CMTimeGetSeconds(time);
    return isfinite(seconds) && seconds > 0 ? llround(seconds * 48000) : 0;
}
@interface FrameSource : NSObject <SCStreamDelegate, SCStreamOutput>
@property(nonatomic, strong) NSData *latest;
@property(nonatomic) int64_t latestTick;
@property(nonatomic, strong) NSMutableData *pcm;
@property(nonatomic) BOOL receivedAudio;
@property(nonatomic) NSUInteger silentSamples;
@property(nonatomic) BOOL probe;
@property(nonatomic, strong) NSMutableArray<NSData *> *pending;
@property(nonatomic, strong) NSMutableArray<NSNumber *> *centers;
@property(nonatomic, strong) dispatch_queue_t writer;
@property(nonatomic, strong) dispatch_semaphore_t slots;
@property(nonatomic) int64_t audioEnd;
@property(nonatomic) BOOL aligned;
@property(nonatomic) int64_t nextCenter;
@property(nonatomic, strong) NSData *previous;
@property(nonatomic) BOOL armed;
@property(nonatomic) BOOL stopping;
@property(nonatomic) BOOL failed;
- (BOOL)reservePair;
- (void)abortOutput:(const char *)reason;
- (void)drain:(BOOL)finishing;
@property(nonatomic) size_t width;
@property(nonatomic) size_t height;
@end

@implementation FrameSource
// Called only by the serial capture queue. Never exit halfway through a
// pipe write merely because another frame arrived. Let the writer finish
// the pairs it already owns, but bound shutdown if its reader is stuck.
- (void)abortOutput:(const char *)reason {
    if (self.failed) return;
    self.failed = YES;
    self.stopping = YES;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 2*NSEC_PER_SEC),
                   dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0), ^{ _exit(6); });
    fprintf(stderr,"FlyPin capture: %s; draining paired output\n",reason);
    dispatch_async(self.writer, ^{ exit(6); });
}

- (BOOL)reservePair {
    if (self.failed) return NO;
    if (dispatch_semaphore_wait(self.slots,DISPATCH_TIME_NOW)==0) return YES;
    [self abortOutput:"recording output exceeded the paired frame buffer"];
    return NO;
}

- (void)receiveAudio:(CMSampleBufferRef)sample {
    CMAudioFormatDescriptionRef desc = CMSampleBufferGetFormatDescription(sample);
    const AudioStreamBasicDescription *format = desc ? CMAudioFormatDescriptionGetStreamBasicDescription(desc) : NULL;
    if (!format || format->mFormatID != kAudioFormatLinearPCM ||
        !(format->mFormatFlags & kAudioFormatFlagIsFloat) || format->mBitsPerChannel != 32 ||
        format->mSampleRate != 48000 || format->mChannelsPerFrame != 2)
        fail(@"unexpected system audio format");
    CMItemCount count = CMSampleBufferGetNumSamples(sample);
    if (count <= 0) return;
    if (count > MaxSamples) fail(@"oversized system audio block");
    // CoreMedia can expose two planes or one interleaved stereo buffer.
    // Count frames on the host clock and convert to interleaved s16le once.
    struct { UInt32 mNumberBuffers; AudioBuffer mBuffers[2]; } storage = {0};
    AudioBufferList *list = (AudioBufferList *)&storage;
    CMBlockBufferRef backing = NULL;
    if (CMSampleBufferGetAudioBufferListWithRetainedBlockBuffer(sample, NULL, list,
        sizeof(storage), NULL, NULL, kCMSampleBufferFlag_AudioBufferList_Assure16ByteAlignment,
        &backing) != noErr || (storage.mNumberBuffers != 1 && storage.mNumberBuffers != 2))
        fail(@"invalid system audio block");
    UInt32 stride = storage.mNumberBuffers == 2 ? 1 : 2;
    for (UInt32 j = 0; j < storage.mNumberBuffers; ++j) {
        AudioBuffer buffer = storage.mBuffers[j];
        if (!buffer.mData || buffer.mNumberChannels != stride ||
            buffer.mDataByteSize < count * stride * sizeof(float))
            fail(@"invalid system audio plane");
    }
    const float *left = storage.mBuffers[0].mData;
    const float *right = stride == 1 ? (const float *)storage.mBuffers[1].mData : left + 1;
    size_t pos = self.pcm.length;
    [self.pcm increaseLengthBy:count * StereoBytes];
    int16_t *dest = (int16_t *)((uint8_t *)self.pcm.mutableBytes + pos);
    for (CMItemCount i = 0; i < count; ++i) {
        dest[2*i] = (int16_t)lrintf(fminf(1, fmaxf(-1, left[i*stride])) * 32767);
        dest[2*i+1] = (int16_t)lrintf(fminf(1, fmaxf(-1, right[i*stride])) * 32767);
    }
    if (self.probe) {
        for (CMItemCount i = 0; i < count; i++) {
            self.silentSamples = abs(dest[2*i]) < 100 && abs(dest[2*i+1]) < 100 ? self.silentSamples + 1 : 0;
            if (self.silentSamples == 960)
                fprintf(stderr, "ScreenCaptureKit input quiet for 20ms at %.3f\n",
                        CMTimeGetSeconds(CMSampleBufferGetPresentationTimeStamp(sample)));
        }
    }
    if (backing) CFRelease(backing);
    int64_t start = sampleTick(CMSampleBufferGetPresentationTimeStamp(sample));
    self.audioEnd = start > 0 ? start + count : 0;
    if (self.pcm.length > MaxSamples * StereoBytes) {
        if (self.aligned) {
            [self abortOutput:"system audio exceeded the recording buffer"];
            return;
        }
        [self.pcm replaceBytesInRange:NSMakeRange(0, self.pcm.length - MaxSamples * StereoBytes) withBytes:NULL length:0];
    }
    if (!self.receivedAudio) {
        self.receivedAudio = YES;
        fprintf(stderr, "ScreenCaptureKit system audio 48000 Hz stereo\n");
    }
    if (self.armed) [self drain:NO];
}

- (void)enqueuePair:(NSData *)image {
    // Each BGRA object is filled once by the screen callback. Snapshot the
    // matching sound before the capture queue advances its mutable FIFO.
    NSUInteger bytes = SamplesPerFrame * StereoBytes;
    NSMutableData *pcm = [NSMutableData dataWithLength:bytes];
    memcpy(pcm.mutableBytes, self.pcm.bytes, bytes);
    [self.pcm replaceBytesInRange:NSMakeRange(0, bytes) withBytes:NULL length:0];
    dispatch_semaphore_t slots = self.slots;
    int64_t queued = self.probe ? sampleTick(CMClockGetTime(CMClockGetHostTimeClock())) : 0;
    dispatch_async(self.writer, ^{
        if (queued) {
            int64_t delay = sampleTick(CMClockGetTime(CMClockGetHostTimeClock())) - queued;
            if (delay >= SamplesPerFrame)
                fprintf(stderr,"SCK paired waitSamples=%lld\n",(long long)delay);
        }
        sendBytes(image.bytes, image.length);
        sendBytes(pcm.bytes, pcm.length);
        dispatch_semaphore_signal(slots);
    });
}

// A delayed timer can enqueue several pictures before the next audio
// callback. Their count alone does not imply that audio was lost.
- (void)drain:(BOOL)finishing {
    if (self.failed) return;
    while (self.pending.count) {
        // Use the time the picture was sampled, not the time we finally
        // write it to the encoder. This also handles a delayed first batch.
        int64_t center = self.centers.firstObject.longLongValue;
        int64_t available = (int64_t)self.pcm.length / StereoBytes;
        int64_t lag = center - self.audioEnd;
        BOOL timed = self.audioEnd > 0 && center > 0 && llabs(lag) < 48000;
        int64_t trim = available - SamplesPerFrame/2 + (timed ? lag : 0);
        // Align the first sample once. Subsequent centers are exactly one
        // period apart even during catch-up; re-trimming would skip sound.
        if (self.aligned) trim = 0;
        if (timed && trim > 0 && available - trim < SamplesPerFrame) {
            break;
        }
        if (trim > 0)
            [self.pcm replaceBytesInRange:NSMakeRange(0, (NSUInteger)trim * StereoBytes) withBytes:NULL length:0];
        if (!timed && !self.aligned) {
            if (self.probe) fprintf(stderr,"SCK clock fallback, incompatible timestamps\n");
            self.aligned = YES;
        }
        // A partial block would insert silence. The timer bounds the queue
        // and stopping seals only the last complete picture and PCM period.
        if (self.pcm.length < SamplesPerFrame * StereoBytes) break;
        if (self.probe && (!self.aligned || trim > 0))
            fprintf(stderr,"SCK clock timed=%d lag=%lld available=%lld trim=%lld held=%lu\n",
                    timed, (long long)lag, (long long)available, (long long)trim, (unsigned long)self.pending.count);
        self.aligned = YES;
        NSData *image = self.pending.firstObject;
        // A screen callback can arrive after the timer but before the
        // matching PCM block. Use that update only when it belongs to this
        // period or earlier, never a future picture from the queued backlog.
        if (timed && self.latestTick > 0 && self.latestTick <= center + SamplesPerFrame / 2)
            image = self.latest;
        [self enqueuePair:image];
        [self.pending removeObjectAtIndex:0];
        [self.centers removeObjectAtIndex:0];
    }
    if (finishing && self.probe)
        fprintf(stderr,"SCK drain remaining=%lu samples=%lu\n",
                (unsigned long)self.pending.count,(unsigned long)self.pcm.length/StereoBytes);
}

- (void)stream:(SCStream *)stream didStopWithError:(NSError *)error {
    if (!self.failed) fail(error.localizedDescription);
}
- (void)stream:(SCStream *)stream didOutputSampleBuffer:(CMSampleBufferRef)sample
        ofType:(SCStreamOutputType)type {
    if (self.failed || !CMSampleBufferIsValid(sample)) return;
    if (type == SCStreamOutputTypeAudio && self.pcm) { [self receiveAudio:sample]; return; }
    if (type != SCStreamOutputTypeScreen) return;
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
    self.latestTick = sampleTick(CMSampleBufferGetPresentationTimeStamp(sample));
    self.latest = frame;
}
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        BOOL audio = argc == 13 && strcmp(argv[12],"--monitor-stereo") == 0;
        if (argc != 12 && !audio) return 2;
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
        // The audio clock and the display refresh independently. At equal
        // rates a late refresh can miss a whole output interval. Allow an
        // intermediate update for sound capture. The writer stays at 12 fps.
        config.minimumFrameInterval=CMTimeMake(1, audio ? fps * 2 : fps);
        config.pixelFormat=kCVPixelFormatType_32BGRA;
        // The raw bgr0 pipe cannot carry the display ICC profile. Request
        // the same SDR color space for every display before encoding.
        config.colorSpaceName=kCGColorSpaceSRGB;
        config.showsCursor=NO;
        config.queueDepth=4;
        FrameSource *frames = [FrameSource new];
        if (audio) {
            config.capturesAudio = YES;
            config.sampleRate = 48000;
            config.channelCount = 2;
            frames.probe = [NSProcessInfo.processInfo.environment[@"GITHUB_ACTIONS"] isEqualToString:@"true"];
            frames.pcm = [NSMutableData data];
            frames.pending = [NSMutableArray array];
            frames.centers = [NSMutableArray array];
            frames.writer = dispatch_queue_create("flypin.capture.output", DISPATCH_QUEUE_SERIAL);
            // Pending and in-flight pictures share this budget. Cap large
            // displays by bytes while allowing at least one pair in each stage.
            int limit = MIN(MaxPeriods, (192 * 1024 * 1024) / (width * height * 4));
            frames.slots = dispatch_semaphore_create(limit < 2 ? 2 : limit);
        }
        frames.width=width;
        frames.height=height;
        SCStream *stream = [[SCStream alloc] initWithFilter:filter configuration:config delegate:frames];
        dispatch_queue_t queue = dispatch_queue_create("flypin.capture", DISPATCH_QUEUE_SERIAL);
        NSError *error = nil;
        if (![stream addStreamOutput:frames type:SCStreamOutputTypeScreen sampleHandlerQueue:queue error:&error])
            fail(error.localizedDescription);
        if (audio && ![stream addStreamOutput:frames type:SCStreamOutputTypeAudio sampleHandlerQueue:queue error:&error])
            fail(error.localizedDescription);
        [stream startCaptureWithCompletionHandler:^(NSError *failure) {
            if (failure) fail(failure.localizedDescription);
        }];
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
            char byte;
            if (read(STDIN_FILENO, &byte, 1) != 1 || byte != 'q') _exit(3);
            dispatch_async(queue, ^{
                if (frames.failed) return;
                frames.stopping = YES;
                [stream stopCaptureWithCompletionHandler:^(NSError *failure) {
                    if (failure) fail(failure.localizedDescription);
                    dispatch_async(queue, ^{
                        if (frames.failed) return;
                        if (!audio) exit(0);
                        [frames drain:YES];
                        // FIFO barrier after all complete pairs, including
                        // any queued before the pause command reached us.
                        dispatch_async(frames.writer, ^{ exit(0); });
                    });
                }];
            });
        });
        dispatch_source_t clock = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,queue);
        dispatch_source_set_timer(clock,DISPATCH_TIME_NOW,NSEC_PER_SEC/fps,NSEC_PER_MSEC);
        dispatch_source_set_event_handler(clock, ^{
            @autoreleasepool {
                if (!CGRectEqualToRect(CGDisplayBounds(target.displayID), bounds)) fail(@"display moved");
                NSData *image = frames.latest;
                if (!image || frames.stopping) return;
                if (!audio) {
                    sendBytes(image.bytes, image.length);
                    return;
                }
                int64_t center = sampleTick(CMClockGetTime(CMClockGetHostTimeClock()));
                if (!frames.armed) {
                    // Wait for actual audio callbacks before acknowledging start.
                    if (frames.pcm.length < SamplesPerFrame * 2 * StereoBytes) return;
                    if (frames.probe)
                        fprintf(stderr,"SCK clock arm available=%lu audioAgeMs=%.2f\n",
                                (unsigned long)frames.pcm.length/StereoBytes, (center-frames.audioEnd)/48.0);
                    frames.armed = YES;
                    frames.nextCenter = center;
                }
                // Timer deliveries may coalesce. Preserve each elapsed period
                // rather than resetting the timeline to the callback time.
                int64_t delta = center - frames.nextCenter;
                if (delta < -SamplesPerFrame/2) return;
                int64_t missed = (delta + SamplesPerFrame/2) / SamplesPerFrame;
                if (frames.probe && missed)
                    fprintf(stderr,"SCK catchup periods=%lld\n",(long long)missed);
                for (int64_t n = 0; n <= missed; n++) {
                    if (![frames reservePair]) return;
                    [frames.centers addObject:@((long long)frames.nextCenter)];
                    [frames.pending addObject:(n < missed && frames.previous) ? frames.previous : image];
                    frames.nextCenter += SamplesPerFrame;
                    [frames drain:NO];
                }
                frames.previous = image;
            }
        });
        if (audio) dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 8*NSEC_PER_SEC), queue, ^{
            if (!frames.armed && !frames.stopping) {
                fprintf(stderr, "ScreenCaptureKit audio or display unavailable\n");
                exit(6);
            }
        });
        dispatch_resume(clock);
        [NSRunLoop.currentRunLoop run];
        dispatch_source_cancel(clock);
    }
    return 1;
}
