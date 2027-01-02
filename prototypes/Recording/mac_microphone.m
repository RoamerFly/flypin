#import <AVFoundation/AVFoundation.h>
#include <Availability.h>
#include <unistd.h>
#include <time.h>
#include <string.h>
#include <math.h>

static NSString *deviceKey(NSString *identifier) {
    return [@"av:" stringByAppendingString:[[identifier dataUsingEncoding:NSUTF8StringEncoding]
        base64EncodedStringWithOptions:0]];
}

// Match the camera helper. Only an explicit TCC decision is a permission
// error. A missing device, a busy input or a session failure stays generic.
static int permissionCode(AVAuthorizationStatus status) {
    if (status == AVAuthorizationStatusDenied) return 7;
    if (status == AVAuthorizationStatusRestricted) return 8;
    return 0;
}

#ifndef FLYPIN_MIC_FIXTURE
static NSArray<AVCaptureDevice *> *microphones(void) {
    AVCaptureDeviceType microphone = AVCaptureDeviceTypeBuiltInMicrophone;
    AVCaptureDeviceType external = AVCaptureDeviceTypeExternalUnknown;
#if __MAC_OS_X_VERSION_MAX_ALLOWED >= 140000
    if (@available(macOS 14, *)) {
        microphone = AVCaptureDeviceTypeMicrophone;
        external = AVCaptureDeviceTypeExternal;
    }
#endif
    return [AVCaptureDeviceDiscoverySession discoverySessionWithDeviceTypes:@[microphone, external]
        mediaType:AVMediaTypeAudio position:AVCaptureDevicePositionUnspecified].devices;
}
#endif

// stdout is signed 16-bit interleaved PCM. Preserve the legacy mono
// command and expand a native mono source only in the new stereo protocol.
static void emit(CMBlockBufferRef data, size_t frames, UInt32 channels, BOOL stereo) {
    int16_t block[24000*2];
    if (!data || !frames || frames > 24000 || (channels != 1 && channels != 2)) _exit(4);
    size_t bytes = frames * channels * sizeof(int16_t);
    if (CMBlockBufferGetDataLength(data) != bytes ||
        CMBlockBufferCopyDataBytes(data, 0, bytes, block) != noErr) _exit(4);
    if (stereo && channels == 1) {
        for (size_t i=frames; i>0; --i)
            block[2*i-1] = block[2*i-2] = block[i-1];
        bytes *= 2;
    }
    for (size_t sent = 0; sent < bytes;) {
        ssize_t n = write(STDOUT_FILENO, (uint8_t *)block + sent, bytes - sent);
        if (n <= 0) _exit(5);
        sent += n;
    }
}

// One helper owns one microphone for one segment. A reported loss must
// reach the recorder even if AVFoundation still has buffered PCM to deliver.
static void watchInput(id device, id session) {
    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    void (^lost)(NSNotification *) = ^(NSNotification *note) {
#ifdef FLYPIN_MIC_FIXTURE
        NSString *path = NSProcessInfo.processInfo.environment[@"FLYPIN_MIC_NOTIFICATION_LOG"];
        if (path.length) {
            FILE *file = fopen(path.fileSystemRepresentation, "a");
            if (file) {
                fprintf(file, "%s\n", note.name.UTF8String);
                fclose(file);
            }
        }
#endif
        _exit(4);
    };
    [center addObserverForName:AVCaptureDeviceWasDisconnectedNotification object:device queue:nil usingBlock:lost];
    [center addObserverForName:AVCaptureSessionRuntimeErrorNotification object:session queue:nil usingBlock:lost];
    [center addObserverForName:AVCaptureSessionWasInterruptedNotification object:session queue:nil usingBlock:lost];
}

@interface Input : NSObject <AVCaptureAudioDataOutputSampleBufferDelegate>
@property(nonatomic,strong) AVCaptureSession *session;
@property(nonatomic) BOOL stereo;
@property(nonatomic) UInt32 channels;
@end

@implementation Input
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)sample
        fromConnection:(AVCaptureConnection *)connection {
    if (!CMSampleBufferDataIsReady(sample)) return;
    const AudioStreamBasicDescription *f = CMAudioFormatDescriptionGetStreamBasicDescription(
        CMSampleBufferGetFormatDescription(sample));
    if (!f || f->mFormatID != kAudioFormatLinearPCM || f->mSampleRate != 48000 ||
        f->mChannelsPerFrame != self.channels || f->mBitsPerChannel != 16 ||
        f->mBytesPerFrame != self.channels * sizeof(int16_t) ||
        (self.channels == 2 && (f->mFormatFlags & kAudioFormatFlagIsNonInterleaved)) ||
        !(f->mFormatFlags & kAudioFormatFlagIsSignedInteger) ||
        (f->mFormatFlags & kAudioFormatFlagIsBigEndian)) _exit(3);
    emit(CMSampleBufferGetDataBuffer(sample), CMSampleBufferGetNumSamples(sample), self.channels, self.stereo);
}
- (void)start:(AVCaptureDevice *)device {
    if (!device || !device.isConnected) _exit(2);
    AVCaptureDeviceInput *input = [AVCaptureDeviceInput deviceInputWithDevice:device error:NULL];
    self.session = [AVCaptureSession new];
    if (!input || ![self.session canAddInput:input]) _exit(2);
    watchInput(device, self.session);
    [self.session addInput:input];
    AVCaptureAudioDataOutput *output = [AVCaptureAudioDataOutput new];
    if (![self.session canAddOutput:output]) _exit(2);
    [self.session addOutput:output];
    // A mono device must remain centered at its original level. For a
    // multichannel input ask AVFoundation for its stereo presentation.
    CMFormatDescriptionRef format = device.activeFormat.formatDescription;
    const AudioStreamBasicDescription *native = format && CMFormatDescriptionGetMediaType(format)==kCMMediaType_Audio
        ? CMAudioFormatDescriptionGetStreamBasicDescription(format) : NULL;
    self.channels = self.stereo && (!native || native->mChannelsPerFrame != 1) ? 2 : 1;
    output.audioSettings = @{AVFormatIDKey:@(kAudioFormatLinearPCM), AVSampleRateKey:@48000,
        AVNumberOfChannelsKey:@(self.channels), AVLinearPCMBitDepthKey:@16, AVLinearPCMIsFloatKey:@NO,
        AVLinearPCMIsBigEndianKey:@NO, AVLinearPCMIsNonInterleaved:@NO};
    [output setSampleBufferDelegate:self queue:dispatch_queue_create("flypin.mic", DISPATCH_QUEUE_SERIAL)];
    [self.session startRunning];
    if (!self.session.running) _exit(2);
}
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        BOOL stereo = argc >= 2 && !strcmp(argv[1], "--stereo");
        int index = stereo ? 2 : 1;
        if (argc > index+1) return 2;
        NSString *selection = argc > index ? [NSString stringWithUTF8String:argv[index]] : nil;
        if ((argc > index && !selection.length) || (stereo && [selection isEqualToString:@"--list"])) return 2;
        NSMutableDictionary *names = [NSMutableDictionary dictionary];
#ifdef FLYPIN_MIC_FIXTURE
        names[deviceKey(@"fixture-one")] = @"测试麦克风";
        names[deviceKey(@"fixture-two")] = @"测试麦克风";
#else
        // Permission can change between discovery and opening the input.
        // Keep --list passive and let the user select a device before a prompt.
        if (![selection isEqualToString:@"--list"]) {
            int code = permissionCode([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio]);
            if (code) return code;
        }
        AVCaptureDevice *selected = nil;
        if (selection) {
            for (AVCaptureDevice *device in microphones()) {
                NSString *identifier = deviceKey(device.uniqueID);
                names[identifier] = device.localizedName;
                if ([selection isEqualToString:identifier]) selected = device;
            }
        }
#endif
        // Discovery never creates a capture session or asks for TCC access.
        if ([selection isEqualToString:@"--list"]) {
            NSData *json = [NSJSONSerialization dataWithJSONObject:names options:0 error:NULL];
            return json && fwrite(json.bytes, 1, json.length, stdout) == json.length ? 0 : 3;
        }
        if (selection && !names[selection]) return 2;
#ifdef FLYPIN_MIC_FIXTURE
        // A test input never requests access to a real microphone. Simulate
        // the decision only on open, after a successful device enumeration.
        if (![NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_MIC"] isEqualToString:@"tone"]) return 2;
        NSString *mode = NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_MIC_OPEN"];
        if ([mode isEqualToString:@"denied"]) return permissionCode(AVAuthorizationStatusDenied);
        if ([mode isEqualToString:@"restricted"]) return permissionCode(AVAuthorizationStatusRestricted);
        if ([mode isEqualToString:@"failure"]) return 2;
#endif
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY,0), ^{
            char c;
            read(STDIN_FILENO,&c,1);
            _exit(0);
        });
#ifdef FLYPIN_MIC_FIXTURE
        BOOL simulateLoss=[NSProcessInfo.processInfo.environment[@"FLYPIN_MAC_MULTI_ROUTE"] isEqualToString:@"micloss"];
        // The hosted interruption test selects the first of two same-name
        // virtual inputs. A silent fallback to default must fail immediately.
        if (simulateLoss && ![selection isEqualToString:[names.allKeys sortedArrayUsingSelector:@selector(compare:)].firstObject]) return 3;
        NSString *logPath = NSProcessInfo.processInfo.environment[@"FLYPIN_MIC_NOTIFICATION_LOG"];
        BOOL notify = simulateLoss && logPath.length > 0;
        NSObject *device = [NSObject new], *session = [NSObject new];
        NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
        if (notify) {
            watchInput(device, session);
            [center postNotificationName:AVCaptureDeviceWasDisconnectedNotification object:[NSObject new]];
            [center postNotificationName:AVCaptureSessionRuntimeErrorNotification object:[NSObject new]];
            [center postNotificationName:AVCaptureSessionWasInterruptedNotification object:[NSObject new]];
        }
        BOOL independent=[NSProcessInfo.processInfo.environment[@"FLYPIN_MIC_STEREO_TEST"] isEqualToString:@"1"];
        if (independent && !stereo) return 2;
        UInt32 channels = independent ? 2 : 1;
        int16_t samples[960*2];
        for (int i=0; i<960; ++i) {
            if (independent) {
                double tick=2*M_PI*i/48000;
                int anti=lrint(6000*sin(1000*tick));
                samples[2*i]=lrint(11000*sin(1200*tick))+anti;
                samples[2*i+1]=lrint(11000*sin(1600*tick))-anti;
            } else samples[i]=lrint(11000*sin(2*M_PI*i/40));
        }
        CMBlockBufferRef data = NULL;
        size_t size = 960 * channels * sizeof(int16_t);
        if (CMBlockBufferCreateWithMemoryBlock(NULL,samples,size,kCFAllocatorNull,NULL,
            0,size,0,&data) != noErr) return 4;
        dispatch_source_t timer = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,dispatch_get_main_queue());
        dispatch_source_set_timer(timer, DISPATCH_TIME_NOW, 20*NSEC_PER_MSEC, NSEC_PER_MSEC);
        // A delayed dispatch callback can represent several 20 ms hardware periods.
        uint64_t start = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
        __block uint64_t sent = 0;
        dispatch_source_set_event_handler(timer, ^{
            uint64_t due = 1 + (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - start)/(20*NSEC_PER_MSEC);
            // Exercise a late callback with the same buffered samples and no device loss.
            static BOOL delayed=NO;
            if (!delayed && sent>=65 && [NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_MIC_JITTER"] isEqual:@"1"]) {
                delayed=YES;
                uint64_t before = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
                usleep(230000);
                uint64_t elapsed = clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - before;
                NSString *log = NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_MIC_JITTER_LOG"];
                if (log.length)
                    [[NSString stringWithFormat:@"%llu", (unsigned long long)(elapsed/1000000)] writeToFile:log
                        atomically:YES encoding:NSUTF8StringEncoding error:NULL];
            }
            while (sent < due) {
                emit(data, 960, channels, stereo);
                if (++sent==145 && simulateLoss) {
                    if (!notify) _exit(4);
                    // Without a matching observer the tone continues and the
                    // controller never receives the expected interruption.
                    if ([NSFileManager.defaultManager fileExistsAtPath:logPath])
                        [center postNotificationName:AVCaptureSessionWasInterruptedNotification object:session];
                    else
                        [center postNotificationName:AVCaptureDeviceWasDisconnectedNotification object:device];
                }
            }
        });
        dispatch_resume(timer);
        dispatch_main();
#else
        __attribute__((objc_precise_lifetime)) Input *mic = [Input new];
        mic.stereo = stereo;
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) {
            if (!granted) {
                int code = permissionCode([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio]);
                _exit(code ? code : 2);
            }
            [mic start:selection ? selected : [AVCaptureDevice defaultDeviceWithMediaType:AVMediaTypeAudio]];
        }];
        dispatch_main();
#endif
    }
}
