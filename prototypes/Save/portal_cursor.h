// Owned by one authorized PipeWire stream. The cursor is separate from
// the clean pixels used for alignment. No SPA buffer survives process().
#pragma once
#include <pipewire/pipewire.h>
#include <spa/param/video/format-utils.h>
#include <string.h>

#define CURSOR_SIDE 512u
#define CURSOR_META_BYTES(n) ((int)(sizeof(struct spa_meta_cursor) + sizeof(struct spa_meta_bitmap) + 4u*(n)*(n)))

struct cursor_image {
    int32_t x, y, hot_x, hot_y, width, height;
    uint8_t *pixels;
};
struct cursor_cache {
    struct cursor_image image;
    uint32_t id;
    bool positioned, changed;
};

static void cursor_clear(struct cursor_cache *cache) {
    free(cache->image.pixels);
    *cache = (struct cursor_cache){0};
}

static void cursor_update(struct cursor_cache *cache, struct spa_buffer *buffer) {
    struct spa_meta *meta = spa_buffer_find_meta(buffer, SPA_META_Cursor);
    struct spa_meta_cursor pos = {0};
    if (meta && meta->data && meta->size >= sizeof pos) memcpy(&pos, meta->data, sizeof pos);
    if (!pos.id) {
        // Keep the shape for re-entry, but don't move a stale location
        // along with new document content when the pointer has left.
        cache->changed |= cache->positioned;
        cache->positioned = false;
        return;
    }
    cache->changed = true;
    struct cursor_image *img = &cache->image;
    img->x = pos.position.x;
    img->y = pos.position.y;
    // A position-only update does not carry a new hotspot. Mutter, for
    // example, sends (0,0) in the hotspot fields on these updates.
    cache->positioned = cache->id == pos.id && img->pixels;
    if (!pos.bitmap_offset) return;
    uint32_t offset = pos.bitmap_offset;
    if (offset < sizeof pos || offset > meta->size || meta->size - offset < sizeof(struct spa_meta_bitmap))
        goto hide;
    const uint8_t *start = (const uint8_t *)meta->data + offset;
    struct spa_meta_bitmap bitmap;
    memcpy(&bitmap, start, sizeof bitmap);
    if (!bitmap.format) return; // Same convention as no new bitmap.
    uint32_t w = bitmap.size.width, h = bitmap.size.height;
    if (!w || !h || w > CURSOR_SIDE || h > CURSOR_SIDE || bitmap.stride < (int32_t)(w*4) ||
        pos.hotspot.x < 0 || pos.hotspot.y < 0 ||
        (uint32_t)pos.hotspot.x >= w || (uint32_t)pos.hotspot.y >= h ||
        bitmap.offset < sizeof bitmap ||
        (uint64_t)bitmap.offset + (uint64_t)(h-1)*bitmap.stride + w*4 > meta->size - offset)
        goto hide;
    bool rgb = bitmap.format == SPA_VIDEO_FORMAT_RGBA;
    if (!rgb && bitmap.format != SPA_VIDEO_FORMAT_BGRA) goto hide;
    if (img->width != (int32_t)w || img->height != (int32_t)h) {
        free(img->pixels);
        img->pixels = malloc(w*h*4);
        if (!img->pixels) goto hide;
    }
    img->hot_x = pos.hotspot.x;
    img->hot_y = pos.hotspot.y;
    img->width = (int32_t)w;
    img->height = (int32_t)h;
    bool visible = false;
    for (uint32_t y = 0; y < h; y++) {
        const uint8_t *src = start + bitmap.offset + (size_t)y*bitmap.stride;
        uint8_t *dst = img->pixels + y*w*4;
        for (uint32_t x = 0; x < w; x++, src+=4, dst+=4) {
            uint8_t a = src[3];
            if (a) visible = true;
            // Only premultiplied channels reach the BGRA Skia surface.
            dst[0] = SPA_MIN(src[rgb ? 2 : 0], a);
            dst[1] = SPA_MIN(src[1], a);
            dst[2] = SPA_MIN(src[rgb ? 0 : 2], a);
            dst[3] = a;
        }
    }
    if (!visible) goto hide;
    cache->id = pos.id;
    cache->positioned = true;
    return;
hide:
    // Includes bitmap.offset == 0, an explicit invisible cursor. Never
    // guess a missing shape or let a malformed update poison video capture.
    cursor_clear(cache);
    cache->changed = true;
}

static void cursor_snapshot(struct cursor_cache *cache, struct cursor_image *out) {
    *out = (struct cursor_image){0};
    cache->changed = false;
    if (!cache->positioned || !cache->image.pixels) return;
    size_t size = (size_t)cache->image.width*cache->image.height*4;
    uint8_t *pixels = malloc(size);
    if (!pixels) return;
    memcpy(pixels, cache->image.pixels, size);
    *out = cache->image;
    out->pixels = pixels;
}
