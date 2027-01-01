// Interfaces used by mac_capture.m on macOS 13. No framework implementations
// are part of this build. The application calls the macOS frameworks directly.
#pragma once

enum { NSApplicationActivationPolicyProhibited = 2 };
@interface NSApplication : NSObject
+ (NSApplication *)sharedApplication;
- (BOOL)setActivationPolicy:(NSInteger)policy;
- (void)finishLaunching;
@end
extern NSApplication *NSApp;

typedef NSInteger SCStreamOutputType;
enum { SCStreamOutputTypeScreen = 0, SCStreamOutputTypeAudio = 1 };
enum { SCFrameStatusComplete = 0, SCFrameStatusIdle = 1,
       SCFrameStatusSuspended = 3, SCFrameStatusStopped = 5 };
extern NSString *const SCStreamFrameInfoStatus;

@interface SCDisplay : NSObject
@property(readonly) CGDirectDisplayID displayID;
@end
@interface SCShareableContent : NSObject
@property(readonly, copy) NSArray<SCDisplay *> *displays;
+ (void)getShareableContentExcludingDesktopWindows:(BOOL)exclude
                              onScreenWindowsOnly:(BOOL)onScreen
                                completionHandler:(void (^)(SCShareableContent *, NSError *))reply;
@end
@interface SCContentFilter : NSObject
- (instancetype)initWithDisplay:(SCDisplay *)display excludingWindows:(NSArray *)windows;
@end
@interface SCStreamConfiguration : NSObject
@property NSUInteger width, height;
@property CGRect sourceRect;
@property CMTime minimumFrameInterval;
@property OSType pixelFormat;
@property BOOL showsCursor, capturesAudio;
@property NSInteger queueDepth, sampleRate, channelCount;
@end
@class SCStream;
@protocol SCStreamDelegate
- (void)stream:(SCStream *)stream didStopWithError:(NSError *)error;
@end
@protocol SCStreamOutput
- (void)stream:(SCStream *)stream didOutputSampleBuffer:(CMSampleBufferRef)buffer
        ofType:(SCStreamOutputType)type;
@end
@interface SCStream : NSObject
- (instancetype)initWithFilter:(SCContentFilter *)filter configuration:(SCStreamConfiguration *)configuration
                      delegate:(id<SCStreamDelegate>)delegate;
- (BOOL)addStreamOutput:(id<SCStreamOutput>)handler type:(SCStreamOutputType)type
     sampleHandlerQueue:(dispatch_queue_t)queue error:(NSError **)error;
- (void)startCaptureWithCompletionHandler:(void (^)(NSError *))done;
- (void)stopCaptureWithCompletionHandler:(void (^)(NSError *))done;
@end
