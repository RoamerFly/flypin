#import <AVFoundation/AVFoundation.h>
#import <CoreImage/CoreImage.h>
#include <Availability.h>
#include <unistd.h>

static NSString *key(NSString *device) {
    return [@"av:" stringByAppendingString:[[device dataUsingEncoding:NSUTF8StringEncoding]
        base64EncodedStringWithOptions:0]];
}

#ifndef FLYPIN_CAMERA_FIXTURE
static NSArray<AVCaptureDevice *> *cameras(void) {
    AVCaptureDeviceType external = AVCaptureDeviceTypeExternalUnknown;
#if __MAC_OS_X_VERSION_MAX_ALLOWED >= 140000
    if (@available(macOS 14, *)) external = AVCaptureDeviceTypeExternal;
#endif
    return [AVCaptureDeviceDiscoverySession discoverySessionWithDeviceTypes:
        @[AVCaptureDeviceTypeBuiltInWideAngleCamera, external]
        mediaType:AVMediaTypeVideo position:AVCaptureDevicePositionUnspecified].devices;
}
#endif

@interface Camera : NSObject <AVCaptureVideoDataOutputSampleBufferDelegate>
@property(nonatomic,strong) AVCaptureSession *session;
@property(nonatomic,strong) CIContext *context;
@property(nonatomic,strong) NSMutableData *frame;
@end

@implementation Camera
- (void)send:(CIImage *)image {
    if (!self.context) {
        self.context = [CIContext contextWithOptions:@{kCIContextCacheIntermediates:@NO}];
        self.frame = [NSMutableData dataWithLength:320*240*4];
    }
    CGRect bounds = image.extent;
    if (!self.context || CGRectIsEmpty(bounds)) _exit(4);
    CGFloat scale = MIN(320/bounds.size.width,240/bounds.size.height);
    CGAffineTransform fit = CGAffineTransformMake(scale,0,0,scale,
        160-scale*CGRectGetMidX(bounds),120-scale*CGRectGetMidY(bounds));
    CIImage *scaled = [image imageByApplyingTransform:fit];
    CGColorSpaceRef color = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    [self.context render:scaled toBitmap:self.frame.mutableBytes rowBytes:320*4
        bounds:CGRectMake(0,0,320,240) format:kCIFormatRGBA8 colorSpace:color];
    CGColorSpaceRelease(color);
    for (size_t pos=0; pos<self.frame.length;) {
        ssize_t n=write(STDOUT_FILENO,(const uint8_t *)self.frame.bytes+pos,self.frame.length-pos);
        if (n<=0) _exit(5);
        pos+=n;
    }
}
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)sample
        fromConnection:(AVCaptureConnection *)connection {
    @autoreleasepool {
        CVImageBufferRef image=CMSampleBufferGetImageBuffer(sample);
        if (image) [self send:[CIImage imageWithCVPixelBuffer:image]];
    }
}
- (void)open:(AVCaptureDevice *)device {
    AVCaptureDeviceInput *input=[AVCaptureDeviceInput deviceInputWithDevice:device error:NULL];
    self.session=[AVCaptureSession new];
    if (!input || ![self.session canAddInput:input]) _exit(2);
    [self.session addInput:input];
    if ([self.session canSetSessionPreset:AVCaptureSessionPreset640x480])
        self.session.sessionPreset=AVCaptureSessionPreset640x480;
    AVCaptureVideoDataOutput *output=[AVCaptureVideoDataOutput new];
    output.alwaysDiscardsLateVideoFrames=YES;
    output.videoSettings=@{(NSString *)kCVPixelBufferPixelFormatTypeKey:@(kCVPixelFormatType_32BGRA)};
    [output setSampleBufferDelegate:self queue:dispatch_queue_create("flypin.camera",DISPATCH_QUEUE_SERIAL)];
    if (![self.session canAddOutput:output]) _exit(2);
    [self.session addOutput:output];
    [self.session startRunning];
    if (!self.session.running) _exit(2);
}
@end

int main(int argc,char **argv) {
    @autoreleasepool {
        if (argc!=2) return 2;
        NSString *selection=[NSString stringWithUTF8String:argv[1]];
        // Querying the list must not cause a TCC prompt. A denied camera
        // cannot be treated as a successful scan with zero attached devices.
        if ([selection isEqualToString:@"--list"]) {
#ifdef FLYPIN_CAMERA_FIXTURE
            NSString *mode=NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_CAMERA_LIST"];
            AVAuthorizationStatus status=AVAuthorizationStatusNotDetermined;
            if ([mode isEqualToString:@"denied"]) status=AVAuthorizationStatusDenied;
            if ([mode isEqualToString:@"restricted"]) status=AVAuthorizationStatusRestricted;
            if ([mode isEqualToString:@"failure"]) return 3;
            if ([mode isEqualToString:@"empty"]) { puts("{}"); return 0; }
            if ([mode isEqualToString:@"malformed"]) { puts("{"); return 0; }
#else
            AVAuthorizationStatus status=[AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo];
#endif
            if (status==AVAuthorizationStatusDenied) return 7;
            if (status==AVAuthorizationStatusRestricted) return 8;
        }
        NSMutableDictionary *names=[NSMutableDictionary dictionary];
#ifdef FLYPIN_CAMERA_FIXTURE
        names[key(@"one")]=@"测试相机";
        if (![NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_CAMERA_LIST"] isEqualToString:@"unplug"])
            names[key(@"two")]=@"测试相机";
#else
        AVCaptureDevice *selected=nil;
        for (AVCaptureDevice *device in cameras()) {
            NSString *identifier=key(device.uniqueID);
            names[identifier]=device.localizedName;
            if ([identifier isEqualToString:selection]) selected=device;
        }
#endif
        if ([selection isEqualToString:@"--list"]) {
            NSData *json=[NSJSONSerialization dataWithJSONObject:names options:0 error:NULL];
            return json && fwrite(json.bytes,1,json.length,stdout)==json.length ? 0 : 3;
        }
        if (!names[selection]) return 2;
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY,0), ^{
            char c;
            read(STDIN_FILENO,&c,1);
            _exit(0);
        });
        __attribute__((objc_precise_lifetime)) Camera *camera=[Camera new];
#ifdef FLYPIN_CAMERA_FIXTURE
        NSString *drop=NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_DROP"];
        BOOL second=[selection isEqualToString:key(@"two")];
        dispatch_source_t timer=dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,dispatch_get_main_queue());
        dispatch_source_set_timer(timer,DISPATCH_TIME_NOW,NSEC_PER_SEC/12,NSEC_PER_MSEC);
        __block unsigned i=0;
        dispatch_source_set_event_handler(timer,^{
            @autoreleasepool {
                if (drop && [NSFileManager.defaultManager fileExistsAtPath:drop]) _exit(6);
                CIColor *color=[CIColor colorWithRed:1 green:second ? 1 : 0 blue:(i++/4)%2 alpha:1];
                [camera send:[[CIImage imageWithColor:color] imageByCroppingToRect:CGRectMake(0,0,640,480)]];
            }
        });
        dispatch_resume(timer);
#else
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeVideo completionHandler:^(BOOL granted) {
            if (!granted) _exit(2);
            [camera open:selected];
        }];
#endif
        dispatch_main();
    }
}
