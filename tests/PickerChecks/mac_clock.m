// Only the test window uses this player. FlyPin.Capture is a separate process
// and receives the actual system output via ScreenCaptureKit, never this PCM.
#import <AVFoundation/AVFoundation.h>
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
