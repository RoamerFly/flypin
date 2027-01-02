// Hosted full-screen test only. Retain statistics and optional one-bit error masks.
#include <mach/mach_time.h>
#include <stdio.h>
#include <stdlib.h>
static uint64_t barDisplay;
static void barSample(const uint8_t *p, int w, int h, int scale) {
    static int number;
    mach_timebase_info_data_t t;
    mach_timebase_info(&t);
    const char *mode=getenv("FLYPIN_MAC_BAR_SCOPE");
    int scoped=mode && mode[0]=='1' && mode[1]==0;
    const char *diagnostic=getenv("FLYPIN_MAC_BAR_STAGES");
    int stages=diagnostic && diagnostic[0]=='1' && diagnostic[1]==0;
    // X304 on the hosted primary. Preserve the suspect rows even for
    // pixels below threshold, so a later conversion can be compared.
    if (stages && w==1024 && h==768) {
        FILE *rows=fopen(BAR_LOG ".rows","ab");
        if (!rows || fwrite(p+4*w*306,4*w,12,rows)!=12 || fclose(rows)) exit(8);
    }
    size_t bytes=((size_t)w*h+7)/8;
    uint8_t *mask=stages?calloc(bytes,1):NULL;
    if (stages && !mask) exit(8);
    const uint8_t *reference=(scoped || stages)?p+4*((h/4)*w+w/2):p;
    const int green=reference[1]>reference[0];
    int roi=0,halo=0;
    int outside=0,corner=0,l=w,r=-1,top=h,b=-1,peak=0;
    unsigned rgb=0;
    for (int y=0;y<h;y++) for (int x=0;x<w;x++,p+=4) {
        int e=abs(p[0]-(green?0:255)), g=abs(p[1]-(green?255:0));
        if (e<g) e=g;
        if (e<p[2]) e=p[2];
        if (scoped) {
            int x0=x-w/2,y0=y-h/2;
            if (x0>=-223*scale && x0<223*scale && y0>=-96*scale && y0<96*scale) {
                if (e>roi) roi=e;
            } else if (x0>=-239*scale && x0<239*scale && y0>=-112*scale && y0<112*scale && e>halo) halo=e;
        }
        if (e<=12) continue;
        if (mask) mask[(y*w+x)>>3]|=1u<<((y*w+x)&7);
        if (x>=w-64*scale && y<48*scale) { corner++; continue; }
        outside++;
        if (x<l) l=x;
        if (x>r) r=x;
        if (y<top) top=y;
        if (y>b) b=y;
        if (e>peak) { peak=e; rgb=(p[2]<<16)|(p[1]<<8)|p[0]; }
    }
    FILE *file=fopen(BAR_LOG,"a");
    if (!file) { if (stages) exit(8); return; }
    fprintf(file,"%d %d %llu %d %d %d %d,%d..%d,%d %06x",green,++number,
        (unsigned long long)(barDisplay*(double)t.numer/t.denom/1e6),corner,outside,peak,l,top,r,b,rgb);
    if (scoped) fprintf(file," %d %d",roi,halo);
    fputc('\n',file);
    fclose(file);
    if (mask) {
        FILE *binary=fopen(BAR_LOG ".mask","ab");
        if (!binary || fwrite(mask,1,bytes,binary)!=bytes || fclose(binary)) exit(8);
        free(mask);
    }
}
