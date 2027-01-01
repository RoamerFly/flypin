#import <AVFoundation/AVFoundation.h>
#import <CoreImage/CoreImage.h>
#include <Availability.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

static NSString *key(NSString *device) {
    return [@"av:" stringByAppendingString:[[device dataUsingEncoding:NSUTF8StringEncoding]
        base64EncodedStringWithOptions:0]];
}

static int permissionCode(AVAuthorizationStatus status) {
    if (status==AVAuthorizationStatusDenied) return 7;
    if (status==AVAuthorizationStatusRestricted) return 8;
    return 0;
}

static int openFailure(void) {
    int code=permissionCode([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo]);
    return code ? code : 2;
}

// Each helper serves one camera for one segment. End its pipe on a real
// device/session loss so CameraInput can remove the inset without waiting
// for a frame timeout or accepting frames from an automatic replacement.
static void watchCamera(id device, id session) {
    NSNotificationCenter *center=NSNotificationCenter.defaultCenter;
    void (^lost)(NSNotification *) = ^(NSNotification *note) {
#ifdef FLYPIN_CAMERA_FIXTURE
        _exit(6);
#else
        _exit(openFailure());
#endif
    };
    [center addObserverForName:AVCaptureDeviceWasDisconnectedNotification object:device queue:nil usingBlock:lost];
    [center addObserverForName:AVCaptureSessionRuntimeErrorNotification object:session queue:nil usingBlock:lost];
    [center addObserverForName:AVCaptureSessionWasInterruptedNotification object:session queue:nil usingBlock:lost];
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
@property(nonatomic) size_t width;
@property(nonatomic) size_t height;
@property(nonatomic) int corner;
@end

@implementation Camera
- (void)send:(CIImage *)image {
    const size_t width=self.width, height=self.height;
    if (!self.context) {
        self.context = [CIContext contextWithOptions:@{kCIContextCacheIntermediates:@NO}];
        self.frame = [NSMutableData dataWithLength:width*height*4];
    }
    CGRect bounds = image.extent;
    if (!self.context || !self.frame || CGRectIsEmpty(bounds) || CGRectIsInfinite(bounds)) _exit(4);
    CGFloat scale = MIN(width/bounds.size.width,height/bounds.size.height);
    size_t w=MIN(width,(size_t)MAX(1L,lround(bounds.size.width*scale)));
    size_t h=MIN(height,(size_t)MAX(1L,lround(bounds.size.height*scale)));
    CGFloat sx=w/bounds.size.width, sy=h/bounds.size.height;
    CGAffineTransform fit = CGAffineTransformMake(sx,0,0,sy,-sx*CGRectGetMinX(bounds),-sy*CGRectGetMinY(bounds));
    CIImage *scaled = [image imageByApplyingTransform:fit];
    // Place the image in raw RGBA row order, independent of Core Image's
    // coordinate origin. Row zero is the top of FFmpeg's frame. Legacy
    // single-argument clients still expect a centered 320x240 image.
    int corner=self.corner;
    size_t x=corner<0 ? (width-w)/2 : (corner&1) ? 0 : width-w;
    size_t y=corner<0 ? (height-h)/2 : corner<2 ? height-h : 0;
    uint8_t *pixels=self.frame.mutableBytes;
    CGColorSpaceRef color = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    [self.context render:scaled toBitmap:pixels rowBytes:w*4
        bounds:CGRectMake(0,0,w,h) format:kCIFormatRGBA8 colorSpace:color];
    CGColorSpaceRelease(color);
    // Expand in place from the last row, keeping the renderer's write
    // extent inside the buffer even when the inset is flush right.
    if (w!=width || h!=height) {
        for (size_t i=h; i>0; --i) {
            uint8_t *row=pixels+4*(y+i-1)*width;
            memmove(row+x*4,pixels+4*(i-1)*w,w*4);
            memset(row,0,x*4);
            memset(row+4*(x+w),0,(width-x-w)*4);
        }
        memset(pixels,0,4*y*width);
        memset(pixels+4*(y+h)*width,0,4*(height-y-h)*width);
    }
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
    if (!input || ![self.session canAddInput:input]) _exit(openFailure());
    watchCamera(device,self.session);
    [self.session addInput:input];
    if (self.corner<0 && [self.session canSetSessionPreset:AVCaptureSessionPreset640x480])
        self.session.sessionPreset=AVCaptureSessionPreset640x480;
    AVCaptureVideoDataOutput *output=[AVCaptureVideoDataOutput new];
    output.alwaysDiscardsLateVideoFrames=YES;
    output.videoSettings=@{(NSString *)kCVPixelBufferPixelFormatTypeKey:@(kCVPixelFormatType_32BGRA)};
    [output setSampleBufferDelegate:self queue:dispatch_queue_create("flypin.camera",DISPATCH_QUEUE_SERIAL)];
    if (![self.session canAddOutput:output]) _exit(openFailure());
    [self.session addOutput:output];
    [self.session startRunning];
    if (!self.session.running) _exit(openFailure());
}
@end

static int argument(const char *s,int maximum) {
    char *end;
    long n=strtol(s,&end,10);
    return end==s || *end || n<0 || n>maximum ? -1 : (int)n;
}

int main(int argc,char **argv) {
    @autoreleasepool {
        if (argc!=2 && argc!=5) return 2;
        NSString *selection=[NSString stringWithUTF8String:argv[1]];
        int width=320, height=240, corner=-1;
        if (argc==5) {
            width=argument(argv[2],8192);
            height=argument(argv[3],8192);
            corner=argument(argv[4],3);
            if (width<2 || height<2 || (width&1) || (height&1) || width*height>2000000 ||
                corner<0 || [selection isEqualToString:@"--list"]) return 2;
        }
        // Querying the list must not cause a TCC prompt. A denied camera
        // cannot be treated as a successful scan with zero attached devices.
#ifdef FLYPIN_CAMERA_FIXTURE
        if ([selection isEqualToString:@"--list"]) {
            NSString *mode=NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_CAMERA_LIST"];
            AVAuthorizationStatus status=AVAuthorizationStatusNotDetermined;
            if ([mode isEqualToString:@"denied"]) status=AVAuthorizationStatusDenied;
            if ([mode isEqualToString:@"restricted"]) status=AVAuthorizationStatusRestricted;
            if ([mode isEqualToString:@"failure"]) return 3;
            if ([mode isEqualToString:@"empty"]) { puts("{}"); return 0; }
            if ([mode isEqualToString:@"malformed"]) { puts("{"); return 0; }
            int code=permissionCode(status);
            if (code) return code;
        }
#else
        // Permission may have changed since the picker listed the device.
        // Check before discovery, which can also return an empty list.
        int code=permissionCode([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo]);
        if (code) return code;
#endif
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
        camera.width=width;
        camera.height=height;
        camera.corner=corner;
#ifdef FLYPIN_CAMERA_FIXTURE
        // The diagnostic opener never requests camera permission. A delayed
        // result exercises warm-up independently of the successful list scan.
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        if ([env[@"FLYPIN_TEST_CAMERA_DELAY"] isEqualToString:@"1"]) sleep(3);
        NSString *mode=env[@"FLYPIN_TEST_CAMERA_OPEN"];
        if ([mode isEqualToString:@"denied"]) return permissionCode(AVAuthorizationStatusDenied);
        if ([mode isEqualToString:@"restricted"]) return permissionCode(AVAuthorizationStatusRestricted);
        NSString *drop=NSProcessInfo.processInfo.environment[@"FLYPIN_TEST_DROP"];
        BOOL notify=[env[@"FLYPIN_CAMERA_NOTIFICATION"] isEqualToString:@"1"];
        NSObject *device=[NSObject new], *session=[NSObject new];
        NSNotificationCenter *center=NSNotificationCenter.defaultCenter;
        if (notify) {
            watchCamera(device,session);
            [center postNotificationName:AVCaptureDeviceWasDisconnectedNotification object:[NSObject new]];
            [center postNotificationName:AVCaptureSessionWasInterruptedNotification object:[NSObject new]];
        }
        NSString *shape=env[@"FLYPIN_TEST_CAMERA_SHAPE"];
        BOOL wide=[shape isEqualToString:@"wide"], tall=[shape isEqualToString:@"tall"];
        CGRect size=wide ? CGRectMake(0,0,640,360) : tall ? CGRectMake(0,0,360,640) : CGRectMake(0,0,640,480);
        BOOL second=[selection isEqualToString:key(@"two")];
        dispatch_source_t timer=dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,dispatch_get_main_queue());
        dispatch_source_set_timer(timer,DISPATCH_TIME_NOW,NSEC_PER_SEC/12,NSEC_PER_MSEC);
        __block unsigned i=0;
        dispatch_source_set_event_handler(timer,^{
            @autoreleasepool {
                if (drop && [NSFileManager.defaultManager fileExistsAtPath:drop]) {
                    if (!notify) _exit(6);
                    [center postNotificationName:AVCaptureDeviceWasDisconnectedNotification object:device];
                }
                CIColor *color=(wide || tall) ? [CIColor colorWithRed:1 green:0 blue:0 alpha:1] :
                    [CIColor colorWithRed:1 green:second ? 1 : 0 blue:(i++/4)%2 alpha:1];
                [camera send:[[CIImage imageWithColor:color] imageByCroppingToRect:size]];
            }
        });
        dispatch_resume(timer);
#else
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeVideo completionHandler:^(BOOL granted) {
            if (!granted) {
                AVAuthorizationStatus status=[AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeVideo];
                _exit(status==AVAuthorizationStatusRestricted ? 8 : 7);
            }
            [camera open:selected];
        }];
#endif
        dispatch_main();
    }
}
