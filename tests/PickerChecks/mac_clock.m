// Only the test window uses this player. FlyPin.Capture is a separate process
// and receives the actual system output via ScreenCaptureKit, never this PCM.
#import <AVFoundation/AVFoundation.h>
#if FLYPIN_BUFFERED_CLOCK
// Independent audio source for diagnosing system-output dropouts. The entire
// PCM buffer is submitted before playback. The visual clock follows the
// player's rendered samples, not elapsed wall time.
static AVAudioEngine *engine;
static AVAudioPlayerNode *node;
static AVAudioPCMBuffer *waveform;

int ClockStart(const char *file) {
    NSURL *url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:file]];
    AVAudioFile *input = [[AVAudioFile alloc] initForReading:url error:nil];
    if (!input || input.length<=0 || input.length>48000*60 ||
        input.processingFormat.sampleRate!=48000 || input.processingFormat.channelCount!=1) return 0;
    waveform = [[AVAudioPCMBuffer alloc] initWithPCMFormat:input.processingFormat
                                            frameCapacity:(AVAudioFrameCount)input.length];
    if (![input readIntoBuffer:waveform error:nil] || waveform.frameLength!=input.length) return 0;
    node = [AVAudioPlayerNode new];
    engine = [AVAudioEngine new];
    [engine attachNode:node];
    [engine connect:node to:engine.mainMixerNode format:input.processingFormat];
    [engine prepare];
    [node scheduleBuffer:waveform completionHandler:nil];
    if (![engine startAndReturnError:nil]) return 0;
    [node play];
    return node.isPlaying;
}

double ClockTime(void) {
    AVAudioTime *render = node.lastRenderTime;
    AVAudioTime *time = render ? [node playerTimeForNodeTime:render] : nil;
    return node.isPlaying && time.isSampleTimeValid && time.sampleRate>0 ?
        time.sampleTime / time.sampleRate : -1;
}

void ClockStop(void) {
    [node stop];
    [engine stop];
    node = nil;
    engine = nil;
    waveform = nil;
}
#else
static AVAudioPlayer *player;

int ClockStart(const char *file) {
    NSURL *url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:file]];
    // Keep disk I/O outside the recorded interval on busy hosted machines.
    NSData *wave = [NSData dataWithContentsOfURL:url];
    if (!wave.length) return 0;
    player = [[AVAudioPlayer alloc] initWithData:wave error:nil];
    return [player prepareToPlay] && [player play];
}

double ClockTime(void) {
    return player.isPlaying ? player.currentTime : -1;
}

void ClockStop(void) {
    [player stop];
    player = nil;
}
#endif
