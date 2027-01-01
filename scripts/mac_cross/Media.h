#pragma once

// Only the public interfaces used by the recording helpers. Common.h provides
// the Foundation, dispatch and C types. Both targets use the Darwin LP64 ABI.
typedef int32_t OSStatus;
typedef uint32_t OSType;
enum { noErr = 0 };
typedef const struct __CFArray *CFArrayRef;
typedef const struct __CFAllocator *CFAllocatorRef;
typedef const struct __CFString *CFStringRef;
extern void CFRelease(const void *);

// Core Graphics. The constructors are value expressions, not imported symbols.
typedef struct CGPoint { CGFloat x, y; } CGPoint;
typedef struct CGSize { CGFloat width, height; } CGSize;
typedef struct CGRect { CGPoint origin; CGSize size; } CGRect;
typedef struct CGAffineTransform { CGFloat a, b, c, d, tx, ty; } CGAffineTransform;
#define CGRectMake(x,y,w,h) ((CGRect){{(x),(y)},{(w),(h)}})
#define CGAffineTransformMake(a,b,c,d,x,y) ((CGAffineTransform){(a),(b),(c),(d),(x),(y)})
typedef uint32_t CGDirectDisplayID;
typedef struct CGColorSpace *CGColorSpaceRef;
extern CFStringRef const kCGColorSpaceSRGB;
extern CGColorSpaceRef CGColorSpaceCreateWithName(CFStringRef);
extern void CGColorSpaceRelease(CGColorSpaceRef);
extern bool CGPreflightScreenCaptureAccess(void);
extern bool CGRequestScreenCaptureAccess(void);
extern CGRect CGDisplayBounds(CGDirectDisplayID);
extern bool CGRectEqualToRect(CGRect, CGRect);
extern bool CGRectIsEmpty(CGRect);
extern CGFloat CGRectGetMidX(CGRect);
extern CGFloat CGRectGetMidY(CGRect);

// Core Video
typedef struct __CVBuffer *CVImageBufferRef;
typedef CVImageBufferRef CVPixelBufferRef;
typedef uint64_t CVOptionFlags;
typedef int32_t CVReturn;
enum { kCVReturnSuccess = 0, kCVPixelBufferLock_ReadOnly = 1 };
#define kCVPixelFormatType_32BGRA ((OSType)0x42475241u)
extern NSString *const kCVPixelBufferPixelFormatTypeKey;
extern OSType CVPixelBufferGetPixelFormatType(CVPixelBufferRef);
extern size_t CVPixelBufferGetWidth(CVPixelBufferRef);
extern size_t CVPixelBufferGetHeight(CVPixelBufferRef);
extern size_t CVPixelBufferGetBytesPerRow(CVPixelBufferRef);
extern CVReturn CVPixelBufferLockBaseAddress(CVPixelBufferRef, CVOptionFlags);
extern CVReturn CVPixelBufferUnlockBaseAddress(CVPixelBufferRef, CVOptionFlags);
extern void *CVPixelBufferGetBaseAddress(CVPixelBufferRef);

// Core Audio. The one-element list is sufficient for the requested mono PCM.
#define kAudioFormatLinearPCM ((uint32_t)0x6c70636du)
enum {
    kAudioFormatFlagIsFloat = 1,
    kAudioFormatFlagIsBigEndian = 2,
    kAudioFormatFlagIsSignedInteger = 4
};
typedef struct AudioStreamBasicDescription {
    double mSampleRate;
    uint32_t mFormatID, mFormatFlags;
    uint32_t mBytesPerPacket, mFramesPerPacket, mBytesPerFrame;
    uint32_t mChannelsPerFrame, mBitsPerChannel, mReserved;
} AudioStreamBasicDescription;
typedef struct AudioBuffer {
    uint32_t mNumberChannels, mDataByteSize;
    void *mData;
} AudioBuffer;
typedef struct AudioBufferList {
    uint32_t mNumberBuffers;
    AudioBuffer mBuffers[1];
} AudioBufferList;

// Core Media
typedef struct CMTime {
    int64_t value;
    int32_t timescale;
    uint32_t flags;
    int64_t epoch;
} CMTime;
typedef long CMItemCount;
typedef struct opaqueCMSampleBuffer *CMSampleBufferRef;
typedef struct opaqueCMBlockBuffer *CMBlockBufferRef;
typedef const struct opaqueCMFormatDescription *CMFormatDescriptionRef;
typedef CMFormatDescriptionRef CMAudioFormatDescriptionRef;
enum { kCMSampleBufferFlag_AudioBufferList_Assure16ByteAlignment = 1 };
extern CMTime CMTimeMake(int64_t, int32_t);
extern double CMTimeGetSeconds(CMTime);
typedef struct OpaqueCMClock *CMClockRef;
extern CMClockRef CMClockGetHostTimeClock(void);
extern CMTime CMClockGetTime(CMClockRef);
extern uint8_t CMSampleBufferIsValid(CMSampleBufferRef);
extern uint8_t CMSampleBufferDataIsReady(CMSampleBufferRef);
extern CFArrayRef CMSampleBufferGetSampleAttachmentsArray(CMSampleBufferRef, uint8_t);
extern CVImageBufferRef CMSampleBufferGetImageBuffer(CMSampleBufferRef);
extern CMFormatDescriptionRef CMSampleBufferGetFormatDescription(CMSampleBufferRef);
extern const AudioStreamBasicDescription *CMAudioFormatDescriptionGetStreamBasicDescription(CMAudioFormatDescriptionRef);
extern CMItemCount CMSampleBufferGetNumSamples(CMSampleBufferRef);
extern OSStatus CMSampleBufferGetAudioBufferListWithRetainedBlockBuffer(
    CMSampleBufferRef, size_t *, AudioBufferList *, size_t, CFAllocatorRef, CFAllocatorRef,
    uint32_t, CMBlockBufferRef *);
extern CMTime CMSampleBufferGetPresentationTimeStamp(CMSampleBufferRef);
extern CMBlockBufferRef CMSampleBufferGetDataBuffer(CMSampleBufferRef);
extern size_t CMBlockBufferGetDataLength(CMBlockBufferRef);
extern OSStatus CMBlockBufferCopyDataBytes(CMBlockBufferRef, size_t, size_t, void *);

_Static_assert(sizeof(CGRect) == 32 && sizeof(CGAffineTransform) == 48, "Darwin geometry ABI");
_Static_assert(sizeof(CMTime) == 24 && sizeof(CMItemCount) == 8, "Core Media ABI");
_Static_assert(sizeof(AudioStreamBasicDescription) == 40 && sizeof(AudioBuffer) == 16 &&
               sizeof(AudioBufferList) == 24, "Core Audio ABI");

// Core Image
typedef int32_t CIFormat;
extern const CIFormat kCIFormatRGBA8;
extern NSString *const kCIContextCacheIntermediates;
@interface CIImage : NSObject
+ (instancetype)imageWithCVPixelBuffer:(CVPixelBufferRef)buffer;
@property(nonatomic, readonly) CGRect extent;
- (CIImage *)imageByApplyingTransform:(CGAffineTransform)transform;
@end
@interface CIContext : NSObject
+ (instancetype)contextWithOptions:(NSDictionary *)options;
- (void)render:(CIImage *)image toBitmap:(void *)bytes rowBytes:(size_t)stride
        bounds:(CGRect)rect format:(CIFormat)format colorSpace:(CGColorSpaceRef)space;
@end

// AVFoundation. Import NSString constants from the framework rather than
// duplicating their runtime contents.
typedef NSString *AVCaptureDeviceType;
typedef NSString *AVMediaType;
typedef NSString *AVCaptureSessionPreset;
typedef NSInteger AVCaptureDevicePosition;
enum { AVCaptureDevicePositionUnspecified = 0 };
extern AVCaptureDeviceType const AVCaptureDeviceTypeBuiltInMicrophone;
extern AVCaptureDeviceType const AVCaptureDeviceTypeBuiltInWideAngleCamera;
extern AVCaptureDeviceType const AVCaptureDeviceTypeExternalUnknown;
extern AVMediaType const AVMediaTypeVideo, AVMediaTypeAudio;
extern AVCaptureSessionPreset const AVCaptureSessionPreset640x480;
extern NSString *const AVFormatIDKey, *const AVSampleRateKey, *const AVNumberOfChannelsKey;
extern NSString *const AVLinearPCMBitDepthKey, *const AVLinearPCMIsFloatKey;
extern NSString *const AVLinearPCMIsBigEndianKey, *const AVLinearPCMIsNonInterleaved;

@interface AVCaptureDevice : NSObject
@property(nonatomic, readonly) NSString *uniqueID;
@property(nonatomic, readonly) NSString *localizedName;
@property(nonatomic, readonly, getter=isConnected) BOOL connected;
+ (AVCaptureDevice *)defaultDeviceWithMediaType:(AVMediaType)type;
+ (void)requestAccessForMediaType:(AVMediaType)type completionHandler:(void (^)(BOOL))reply;
@end
@interface AVCaptureDeviceDiscoverySession : NSObject
+ (instancetype)discoverySessionWithDeviceTypes:(NSArray<AVCaptureDeviceType> *)types
                                     mediaType:(AVMediaType)type position:(AVCaptureDevicePosition)position;
@property(nonatomic, readonly) NSArray<AVCaptureDevice *> *devices;
@end
@interface AVCaptureInput : NSObject
@end
@interface AVCaptureDeviceInput : AVCaptureInput
+ (instancetype)deviceInputWithDevice:(AVCaptureDevice *)device error:(NSError **)error;
@end
@class AVCaptureConnection;
@interface AVCaptureOutput : NSObject
@end
@protocol AVCaptureAudioDataOutputSampleBufferDelegate
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)buffer
        fromConnection:(AVCaptureConnection *)connection;
@end
@protocol AVCaptureVideoDataOutputSampleBufferDelegate
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)buffer
        fromConnection:(AVCaptureConnection *)connection;
@end
@interface AVCaptureAudioDataOutput : AVCaptureOutput
@property(nonatomic, copy) NSDictionary *audioSettings;
- (void)setSampleBufferDelegate:(id<AVCaptureAudioDataOutputSampleBufferDelegate>)delegate
                         queue:(dispatch_queue_t)queue;
@end
@interface AVCaptureVideoDataOutput : AVCaptureOutput
@property(nonatomic) BOOL alwaysDiscardsLateVideoFrames;
@property(nonatomic, copy) NSDictionary *videoSettings;
- (void)setSampleBufferDelegate:(id<AVCaptureVideoDataOutputSampleBufferDelegate>)delegate
                         queue:(dispatch_queue_t)queue;
@end
@interface AVCaptureSession : NSObject
@property(nonatomic, readonly, getter=isRunning) BOOL running;
@property(nonatomic, copy) AVCaptureSessionPreset sessionPreset;
- (BOOL)canAddInput:(AVCaptureInput *)input;
- (void)addInput:(AVCaptureInput *)input;
- (BOOL)canAddOutput:(AVCaptureOutput *)output;
- (void)addOutput:(AVCaptureOutput *)output;
- (BOOL)canSetSessionPreset:(AVCaptureSessionPreset)preset;
- (void)startRunning;
@end
