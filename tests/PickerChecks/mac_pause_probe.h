// Only compiled into the temporary native test child. Report positions and
// lengths in samples, never the audio itself. One child per recording clip.
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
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
