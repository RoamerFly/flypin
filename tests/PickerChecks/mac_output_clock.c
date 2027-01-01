// CI only. Render a synthetic stereo tone. Store timing in memory, never
// allocate or write files in the real-time output callback.
#include <AudioUnit/AudioUnit.h>
#include <mach/mach_time.h>
#include <math.h>
#include <stdio.h>
#include <unistd.h>

static struct event { uint64_t host, now; double sample; unsigned frames, flags; } events[65536];
static unsigned used;
static float tone[96000];

static OSStatus render(void *ctx, AudioUnitRenderActionFlags *flags,
                       const AudioTimeStamp *stamp, UInt32 bus, UInt32 frames, AudioBufferList *data) {
    if (!data || data->mNumberBuffers!=1 || !data->mBuffers[0].mData ||
        data->mBuffers[0].mDataByteSize<8*frames || used>=65536) return kAudio_ParamError;
    float *samples=data->mBuffers[0].mData;
    static double origin;
    if (!used) origin=stamp->mSampleTime;
    for (unsigned i=0;i<frames;i++) {
        long long n=llround(stamp->mSampleTime-origin)+i;
        int pos=(int)((n%48000+48000)%48000);
        int mute=(n>=144000 && n<153600) || (n>=768000 && n<782400);
        samples[2*i]=mute?0:tone[2*pos];
        samples[2*i+1]=mute?0:tone[2*pos+1];
    }
    events[used++]=(struct event){stamp->mHostTime,mach_absolute_time(),stamp->mSampleTime-origin,frames,stamp->mFlags};
    return noErr;
}

int main(void) {
    for (int i=0;i<48000;i++) {
        double a=2*M_PI*i/48000, anti=6000*sin(1000*a);
        tone[2*i]=(10000*sin(800*a)+anti)/32768;
        tone[2*i+1]=(10000*sin(1600*a)-anti)/32768;
    }
    AudioComponentDescription desc={kAudioUnitType_Output,kAudioUnitSubType_DefaultOutput,kAudioUnitManufacturer_Apple,0,0};
    AudioComponent comp=AudioComponentFindNext(NULL,&desc);
    AudioUnit unit=NULL;
    AudioStreamBasicDescription fmt={48000,kAudioFormatLinearPCM,kAudioFormatFlagsNativeFloatPacked,8,1,8,2,32,0};
    AURenderCallbackStruct cb={render,NULL};
    if (!comp || AudioComponentInstanceNew(comp,&unit) ||
        AudioUnitSetProperty(unit,kAudioUnitProperty_StreamFormat,kAudioUnitScope_Input,0,&fmt,sizeof(fmt)) ||
        AudioUnitSetProperty(unit,kAudioUnitProperty_SetRenderCallback,kAudioUnitScope_Input,0,&cb,sizeof(cb)) ||
        AudioUnitInitialize(unit) || AudioOutputUnitStart(unit)) return 2;
    sleep(20);
    if (AudioOutputUnitStop(unit) || AudioUnitUninitialize(unit)) return 3;
    AudioComponentInstanceDispose(unit);
    mach_timebase_info_data_t tb;
    mach_timebase_info(&tb);
    double seconds=1e-9*tb.numer/tb.denom;
    for (unsigned i=0;i<used;i++) {
        struct event e=events[i];
        if ((e.flags & 3)!=3) return 4;
        printf("%.9f %.9f %.0f %u\n",seconds*e.host,seconds*e.now,e.sample,e.frames);
    }
    return used ? 0 : 5;
}
