// Deliberately no SCStream or device access. Exercise the real FrameSource
// pairing, queue budget, writer and watchdog with generated screen and PCM.
#include "mac_capture.m"

static void mark(const char *name) {
    FILE *file = fopen(name, "wx");
    if (!file) _exit(40);
    fclose(file);
}

static void pair(FrameSource *frames, int index) {
    if (![frames reservePair]) _exit(41);
    NSMutableData *image = [NSMutableData dataWithLength:320*160*4];
    memset(image.mutableBytes, 20+index*14, image.length);
    frames.pcm = [NSMutableData dataWithLength:SamplesPerFrame*StereoBytes];
    int16_t *sound = frames.pcm.mutableBytes;
    for (int i=0; i<2*SamplesPerFrame; i++) sound[i] = 1000+index;
    [frames.pending addObject:image];
    [frames.centers addObject:@((long long)index*SamplesPerFrame)];
    [frames drain:NO];
}

int main(int argc, char **argv) {
    @autoreleasepool {
        if (argc!=13 || strcmp(argv[12],"--monitor-stereo") || !getenv("FLYPIN_TEST_OVERFLOW")) return 2;
        BOOL stuck = !strcmp(getenv("FLYPIN_TEST_OVERFLOW"),"watchdog");
        FrameSource *frames = [FrameSource new];
        frames.pending = [NSMutableArray array];
        frames.centers = [NSMutableArray array];
        frames.writer = dispatch_queue_create("flypin.test.writer",DISPATCH_QUEUE_SERIAL);
        frames.slots = dispatch_semaphore_create(2);
        frames.aligned = YES;
        for (int i=0; i<12; i++) {
            pair(frames,i);
            dispatch_sync(frames.writer, ^{});
            usleep(60000);
        }
        mark("prefix-ready");
        for (int i=0; access("fill-queue",F_OK)!=0; i++) {
            if (i>1000) return 42;
            usleep(10000);
        }
        dispatch_semaphore_t release = dispatch_semaphore_create(0);
        dispatch_async(frames.writer, ^{
            if (stuck) {
                // A partially written frame must not bypass the worker's
                // interrupted-take path when Pause wins the command race.
                uint8_t partial[4096] = {0};
                sendBytes(partial,sizeof(partial));
            }
            dispatch_semaphore_wait(release, DISPATCH_TIME_FOREVER);
        });
        pair(frames,12);
        pair(frames,13);
        if ([frames reservePair] || !frames.failed || !frames.stopping) return 43;
        mark("overflow");
        if (!stuck) dispatch_semaphore_signal(release);
        // Do not return success or supply a rescue timer in this fixture.
        // Both the normal failure exit and the deadline belong to FrameSource.
        dispatch_main();
    }
}
