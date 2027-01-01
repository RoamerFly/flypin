// Only compiled into the temporary native test child. Report positions and
// lengths in samples, never the audio itself. One child per recording clip.
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
// Compare the float callbacks with each emitted pair before mixing.
// Keep the short-lived CI child's samples in memory only.
#include <math.h>
static int16_t expected[48000*2*45];
static size_t received, emitted;
static FILE *callbackLog;
static double lastEnd;
static void probeSource(const float *l, const float *r, unsigned stride, size_t frames, double pts) {
    const char *path=getenv("FLYPIN_SCK_SOURCE_TRACE");
    if (!path) return;
    if (!callbackLog) {
        callbackLog=fopen(path,"a");
        if (!callbackLog) exit(7);
        fprintf(callbackLog,"start\n");
    }
    if (received+frames > sizeof(expected)/sizeof(expected[0])/2) exit(8);
    if (lastEnd && fabs(pts-lastEnd)>1.5/48000)
        fprintf(callbackLog,"pts-jump %zu %.6f\n",received,pts-lastEnd);
    lastEnd=pts+frames/48000.;
    static int quiet;
    for (size_t i=0;i<frames;i++,received++) {
        for (unsigned c=0;c<2;c++)
            expected[2*received+c]=(int16_t)lrintf(32767*fmaxf(-1,fminf(1,(c?r:l)[i*stride])));
        if (abs(expected[2*received])<400 && abs(expected[2*received+1])<400) quiet++;
        else {
            if (quiet>=480) fprintf(callbackLog,"raw-quiet %zu %d\n",received-quiet,quiet);
            quiet=0;
        }
    }
}
static void probeQueue(const int16_t *pcm, size_t used, size_t available) {
    if (!callbackLog) return;
    if (available>received || used>available) exit(9);
    size_t start=received-available;
    if (emitted && emitted!=start) exit(10);
    for (size_t i=0;i<2*used;i++) if (pcm[i]!=expected[2*start+i]) exit(11);
    fprintf(callbackLog,"paired %zu %zu\n",start,used);
    fflush(callbackLog);
    emitted=start+used;
}
static void probeCut(const int16_t *pcm, size_t used, int stopping) {
    static FILE *trace;
    static int offset, quiet;
    if (!trace) {
        const char *name=getenv("FLYPIN_CUT_TRACE");
        if (!name) return;
        trace=fopen(name,"a");
        if (!trace) exit(7);
        fprintf(trace," / input");
    }
    if (used<4000) fprintf(trace," %s@%d+%zu",stopping?"tail":"underrun",offset+(int)used,4000-used);
    for (int i=0;i<4000;i++,offset++) {
        if (abs((int)pcm[2*i])<400 && abs((int)pcm[2*i+1])<400) {
            quiet++;
            if (quiet==480) fprintf(trace," quiet@%d",offset+1-quiet);
        } else {
            if (quiet>=480) fprintf(trace,"+%d",quiet);
            quiet=0;
        }
    }
    fflush(trace);
}
