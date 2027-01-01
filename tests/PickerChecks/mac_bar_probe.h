// Hosted full-screen test only. Store aggregate errors, never pixel buffers.
#include <mach/mach_time.h>
#include <stdio.h>
#include <stdlib.h>
static uint64_t barDisplay;
static void barSample(const uint8_t *p, int w, int h, int scale) {
    static int number;
    mach_timebase_info_data_t t;
    mach_timebase_info(&t);
    const int green=p[1]>p[0];
    int outside=0,corner=0,l=w,r=-1,top=h,b=-1,peak=0;
    unsigned rgb=0;
    for (int y=0;y<h;y++) for (int x=0;x<w;x++,p+=4) {
        int e=abs(p[0]-(green?0:255)), g=abs(p[1]-(green?255:0));
        if (e<g) e=g;
        if (e<p[2]) e=p[2];
        if (e<=12) continue;
        if (x>=w-64*scale && y<48*scale) { corner++; continue; }
        outside++;
        if (x<l) l=x;
        if (x>r) r=x;
        if (y<top) top=y;
        if (y>b) b=y;
        if (e>peak) { peak=e; rgb=(p[2]<<16)|(p[1]<<8)|p[0]; }
    }
    FILE *file=fopen(BAR_LOG,"a");
    if (!file) return;
    fprintf(file,"%d %d %llu %d %d %d %d,%d..%d,%d %06x\n",green,++number,
        (unsigned long long)(barDisplay*(double)t.numer/t.denom/1e6),corner,outside,peak,l,top,r,b,rgb);
    fclose(file);
}
