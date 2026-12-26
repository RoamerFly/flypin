#import <AVFoundation/AVFoundation.h>
#include <unistd.h>
#include <time.h>

// stdout is signed 16-bit mono PCM. The control pipe is owned by the recorder.
static void emit(CMBlockBufferRef data, size_t bytes) {
    int16_t block[24000];
    if (!data || !bytes || bytes > sizeof(block) || CMBlockBufferGetDataLength(data) != bytes ||
        CMBlockBufferCopyDataBytes(data, 0, bytes, block) != noErr) _exit(4);
    for (size_t sent = 0; sent < bytes;) {
        ssize_t n = write(STDOUT_FILENO, (uint8_t *)block + sent, bytes - sent);
        if (n <= 0) _exit(5);
        sent += n;
    }
}

@interface Input : NSObject <AVCaptureAudioDataOutputSampleBufferDelegate>
@property(nonatomic,strong) AVCaptureSession *session;
@end

@implementation Input
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)sample
        fromConnection:(AVCaptureConnection *)connection {
    if (!CMSampleBufferDataIsReady(sample)) return;
    const AudioStreamBasicDescription *f = CMAudioFormatDescriptionGetStreamBasicDescription(
        CMSampleBufferGetFormatDescription(sample));
    if (!f || f->mFormatID != kAudioFormatLinearPCM || f->mSampleRate != 48000 ||
        f->mChannelsPerFrame != 1 || f->mBitsPerChannel != 16 ||
        !(f->mFormatFlags & kAudioFormatFlagIsSignedInteger) ||
        (f->mFormatFlags & kAudioFormatFlagIsBigEndian)) _exit(3);
    emit(CMSampleBufferGetDataBuffer(sample), CMSampleBufferGetNumSamples(sample)*2);
}
- (void)start {
    AVCaptureDevice *device = [AVCaptureDevice defaultDeviceWithMediaType:AVMediaTypeAudio];
    if (!device) _exit(2);
    AVCaptureDeviceInput *input = [AVCaptureDeviceInput deviceInputWithDevice:device error:NULL];
    self.session = [AVCaptureSession new];
    if (!input || ![self.session canAddInput:input]) _exit(2);
    [self.session addInput:input];
    AVCaptureAudioDataOutput *output = [AVCaptureAudioDataOutput new];
    if (![self.session canAddOutput:output]) _exit(2);
    [self.session addOutput:output];
    output.audioSettings = @{AVFormatIDKey:@(kAudioFormatLinearPCM), AVSampleRateKey:@48000,
        AVNumberOfChannelsKey:@1, AVLinearPCMBitDepthKey:@16, AVLinearPCMIsFloatKey:@NO,
        AVLinearPCMIsBigEndianKey:@NO, AVLinearPCMIsNonInterleaved:@NO};
    [output setSampleBufferDelegate:self queue:dispatch_queue_create("flypin.mic", DISPATCH_QUEUE_SERIAL)];
    [self.session startRunning];
    if (!self.session.running) _exit(2);
}
@end

int main(void) {
    @autoreleasepool {
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY,0), ^{
            char c;
            read(STDIN_FILENO,&c,1);
            _exit(0);
        });
#ifdef FLYPIN_MIC_FIXTURE
        // Test binaries never access a runner microphone or request TCC permission.
        if (![NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_MIC"] isEqualToString:@"tone"]) return 2;
        int16_t samples[960];
        for (int i=0; i<960; ++i) samples[i]=lrint(11000*sin(2*M_PI*i/40));
        CMBlockBufferRef data = NULL;
        if (CMBlockBufferCreateWithMemoryBlock(NULL,samples,sizeof(samples),kCFAllocatorNull,NULL,
            0,sizeof(samples),0,&data) != noErr) return 4;
        dispatch_source_t timer = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,dispatch_get_main_queue());
        dispatch_source_set_timer(timer, DISPATCH_TIME_NOW, 20*NSEC_PER_MSEC, NSEC_PER_MSEC);
        // A delayed dispatch callback can represent several 20 ms hardware periods.
        uint64_t start = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
        __block uint64_t sent = 0;
        dispatch_source_set_event_handler(timer, ^{
            uint64_t due = 1 + (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - start)/(20*NSEC_PER_MSEC);
            while (sent < due) { emit(data, 1920); sent++; }
        });
        dispatch_resume(timer);
        dispatch_main();
#else
        __attribute__((objc_precise_lifetime)) Input *mic = [Input new];
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) {
            if (!granted) _exit(2);
            [mic start];
        }];
        dispatch_main();
#endif
    }
}
