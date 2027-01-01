// Only the test window uses this player. FlyPin.Capture is a separate process
// and receives the actual system output via ScreenCaptureKit, never this PCM.
#import <AVFoundation/AVFoundation.h>
static AVAudioPlayer *player;

int ClockStart(const char *file) {
    NSURL *url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:file]];
    player = [[AVAudioPlayer alloc] initWithContentsOfURL:url error:nil];
    return [player prepareToPlay] && [player play];
}

double ClockTime(void) {
    return player.isPlaying ? player.currentTime : -1;
}

void ClockStop(void) {
    [player stop];
    player = nil;
}
