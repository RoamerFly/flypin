// Offline F06-11 checks. Use the same reader as portal_video.c and actual
// SPA layouts. No video server, display or portal session is opened.
#define _GNU_SOURCE
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include "../../prototypes/Save/portal_cursor.h"

#define REQUIRE(expr) do { if (!(expr)) { \
    fprintf(stderr,"FAIL cursor at line %d: %s\n",__LINE__,#expr); exit(1); \
} } while (0)

struct packet {
    struct spa_meta_cursor pos;
    struct spa_meta_bitmap icon;
    uint8_t rows[2][12];
};

// Two RGBA rows of two pixels each, with four nonzero padding bytes.
static const struct packet rgba={
    .pos={.id=17,.position={31,47},.hotspot={1,1},.bitmap_offset=offsetof(struct packet,icon)},
    .icon={.format=SPA_VIDEO_FORMAT_RGBA,.size={2,2},.stride=12,
           .offset=offsetof(struct packet,rows)-offsetof(struct packet,icon)},
    .rows={{10,20,30,255, 99,55,22,0, 66,67,68,69},
           {30,20,10,128, 255,30,99,64, 70,71,72,73}}
};
static const uint8_t expected[]={30,20,10,255, 0,0,0,0, 10,20,30,128, 64,30,64,64};

static void deliver(struct cursor_cache *cache,const void *data,uint32_t bytes)
{
    struct spa_meta meta={.type=SPA_META_Cursor,.data=(void *)data,.size=bytes};
    struct spa_buffer buffer={.n_metas=1,.metas=&meta};
    cursor_update(cache,&buffer);
}

static void move(struct cursor_cache *cache,uint32_t id,int x,int y)
{
    struct spa_meta_cursor pos={.id=id,.position={x,y}};
    deliver(cache,&pos,sizeof(pos));
}

static void absent(struct cursor_cache *cache)
{
    struct cursor_image image={.width=123,.height=123};
    REQUIRE(!cache->positioned);
    cursor_snapshot(cache,&image);
    REQUIRE(!cache->changed && !image.pixels && !image.width && !image.height);
}

static struct cursor_image visible(struct cursor_cache *cache,int x,int y)
{
    struct cursor_image image;
    REQUIRE(cache->changed && cache->positioned);
    cursor_snapshot(cache,&image);
    REQUIRE(!cache->changed && image.pixels && image.pixels!=cache->image.pixels);
    REQUIRE(image.width==2 && image.height==2 && image.x==x && image.y==y);
    REQUIRE(image.hot_x==1 && image.hot_y==1 && !memcmp(image.pixels,expected,sizeof(expected)));
    return image;
}

static void positions(void)
{
    struct cursor_cache cache={0};
    struct packet frame=rgba;
    move(&cache,17,2,3); // no shape is known
    absent(&cache);
    deliver(&cache,&frame,sizeof frame);
    memset(&frame,0,sizeof frame); // the producer can immediately reuse this memory
    struct cursor_image first=visible(&cache,31,47);
    move(&cache,17,61,93);
    free(visible(&cache,61,93).pixels);
    move(&cache,0,0,0); // a frame without a position cannot reuse an old location
    REQUIRE(cache.changed);
    absent(&cache);
    REQUIRE(cache.id==17 && cache.image.pixels);
    move(&cache,0,0,0);
    REQUIRE(!cache.changed);
    absent(&cache);
    move(&cache,17,25,75);
    free(visible(&cache,25,75).pixels);
    struct spa_buffer empty={0};
    cursor_update(&cache,&empty);
    REQUIRE(cache.changed);
    absent(&cache);
    move(&cache,17,81,82);
    free(visible(&cache,81,82).pixels);
    deliver(&cache,NULL,sizeof(frame));
    absent(&cache);
    move(&cache,17,55,66);
    free(visible(&cache,55,66).pixels);
    deliver(&cache,&rgba,sizeof(rgba.pos)-1);
    absent(&cache);
    move(&cache,17,99,11);
    free(visible(&cache,99,11).pixels);
    // A valid position with no *new* bitmap must keep the old hotspot.
    frame=rgba;
    frame.icon.format=0;
    frame.pos.hotspot=SPA_POINT(0,0);
    frame.pos.position=SPA_POINT(19,28);
    deliver(&cache,&frame,sizeof frame);
    free(visible(&cache,19,28).pixels);
    move(&cache,42,7,8);
    absent(&cache);
    frame=rgba;
    frame.pos.id=42;
    frame.pos.hotspot=SPA_POINT(0,0);
    frame.icon.size=SPA_RECTANGLE(1,1);
    frame.icon.format=SPA_VIDEO_FORMAT_BGRA;
    deliver(&cache,&frame,sizeof frame);
    struct cursor_image second;
    cursor_snapshot(&cache,&second);
    REQUIRE(cache.id==42 && second.pixels && second.width==1 && second.height==1);
    REQUIRE(!second.hot_x && !second.hot_y && !memcmp(second.pixels,rgba.rows[0],4));
    move(&cache,17,6,7); // the replaced shape may not reappear
    absent(&cache);
    cursor_clear(&cache);
    REQUIRE(!memcmp(first.pixels,expected,sizeof(expected)) && !memcmp(second.pixels,rgba.rows[0],4));
    free(first.pixels);
    free(second.pixels);
    puts("PASS cursor BGRA, padded RGBA, independent snapshots, positions, zero ID, absent metadata and shape replacement");
}

static void reject(struct packet frame,uint32_t bytes)
{
    struct cursor_cache cache={0};
    deliver(&cache,&rgba,sizeof rgba);
    free(visible(&cache,31,47).pixels);
    deliver(&cache,&frame,bytes);
    REQUIRE(cache.changed);
    absent(&cache);
    move(&cache,17,2,3);
    absent(&cache);
    cursor_clear(&cache);
}

int main(void)
{
    positions();
    struct packet p;
    p=rgba; p.icon.offset=0; reject(p,sizeof p); // explicit hide
    p=rgba; memset(p.rows,0,sizeof p.rows); reject(p,sizeof p);
    p=rgba; p.pos.bitmap_offset=1; reject(p,sizeof p);
    p=rgba; p.pos.bitmap_offset=UINT32_MAX; reject(p,sizeof p);
    reject(rgba,offsetof(struct packet,rows)-1);
    reject(rgba,offsetof(struct packet,rows)+12+8-1); // final pixel truncated
    p=rgba; p.icon.offset=1; reject(p,sizeof p);
    p=rgba; p.icon.offset=UINT32_MAX; reject(p,sizeof p);
    p=rgba; p.icon.stride=-8; reject(p,sizeof p);
    p=rgba; p.icon.stride=7; reject(p,sizeof p);
    p=rgba; p.icon.stride=INT32_MAX; reject(p,sizeof p);
    p=rgba; p.icon.size.width=0; reject(p,sizeof p);
    p=rgba; p.icon.size.height=CURSOR_SIDE+1; reject(p,sizeof p);
    p=rgba; p.icon.format=SPA_VIDEO_FORMAT_BGRx; reject(p,sizeof p);
    p=rgba; p.pos.hotspot.x=-1; reject(p,sizeof p);
    p=rgba; p.pos.hotspot.y=2; reject(p,sizeof p);
    puts("PASS cursor hidden and malformed updates dropped; no stale shape after position-only update");
    return 0;
}
