// Linux portal video reader. Only connect to the descriptor returned by ScreenCast.
#define _GNU_SOURCE
#include <pipewire/pipewire.h>
#include <spa/param/video/format-utils.h>
#include <fcntl.h>
#include <pthread.h>
#include <inttypes.h>
#include <unistd.h>
#include "portal_cursor.h"

#ifdef FLYPIN_WINDOW_PROBE
#include <stdio.h>
#include <time.h>
// Hosted Mutter fixture only. Read the same stream as a normal window pin.
static int64_t probe_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (int64_t)t.tv_sec*1000 + t.tv_nsec/1000000;
}
static void probe_buffer(struct spa_buffer *buf) {
    struct spa_meta_header *header = spa_buffer_find_meta_data(buf, SPA_META_Header, sizeof *header);
    struct spa_meta_region *crop = spa_buffer_find_meta_data(buf, SPA_META_VideoCrop, sizeof *crop);
    struct spa_chunk *chunk = buf->n_datas ? buf->datas[0].chunk : NULL;
    char meta[100] = {0};
    size_t offset = 0;
    for (uint32_t i=0; i<buf->n_metas && offset<sizeof meta; i++)
        offset += snprintf(meta+offset,sizeof meta-offset,"%u,",buf->metas[i].type);
    fprintf(stderr, "PWPROBE %" PRId64 " meta=%s header=%d crop=%d,%d,%u,%u chunk=%d/%u\n",
            probe_ms(),meta,header ? (int)header->flags : -1,
            crop ? crop->region.position.x : -1, crop ? crop->region.position.y : -1,
            crop ? crop->region.size.width : 0, crop ? crop->region.size.height : 0,
            chunk ? (int)chunk->flags : -1, chunk ? chunk->size : 0);
}
#endif

struct capture {
    struct pw_thread_loop *loop;
    struct pw_context *context;
    struct pw_core *core;
    struct pw_stream *stream;
    struct spa_hook listener, registry_listener;
    struct pw_registry *registry;
    uint32_t window_node;
    struct spa_video_info_raw format;
    uint8_t *latest;
    int width, height;
    bool started, failed, rgb, cursor, first_only, window_crop;
    struct cursor_cache sprite;
    uint32_t pixel_bytes;
};

static pthread_once_t init = PTHREAD_ONCE_INIT;
static void initialize(void) { pw_init(NULL, NULL); }

static void fail(struct capture *c) {
    c->failed = true;
    pw_thread_loop_signal(c->loop, false);
}

// A window producer can disappear without revoking the portal session.
// Do not treat a paused stream or an idle frame clock as a destroyed window.
static void removed(void *data, uint32_t id) {
    struct capture *c = data;
    if (id == c->window_node) fail(c);
}

static const struct pw_registry_events registry_events = {
    .version = PW_VERSION_REGISTRY_EVENTS, .global_remove = removed
};

static void state(void *data, enum pw_stream_state old,
                  enum pw_stream_state current, const char *error) {
    (void)error;
#ifdef FLYPIN_WINDOW_PROBE
    if (((struct capture *)data)->window_crop)
        fprintf(stderr, "PWPROBE %" PRId64 " state=%d->%d\n",probe_ms(),old,current);
#endif
    if (current == PW_STREAM_STATE_ERROR ||
        (current == PW_STREAM_STATE_UNCONNECTED && old != PW_STREAM_STATE_UNCONNECTED))
        fail(data);
}

static void format(void *data, uint32_t id, const struct spa_pod *param) {
    struct capture *c = data;
#ifdef FLYPIN_WINDOW_PROBE
    if (c->window_crop)
        fprintf(stderr, "PWPROBE %" PRId64 " param=%u/%d\n",probe_ms(),id,param!=NULL);
#endif
    if (id != SPA_PARAM_Format || (c->first_only && c->latest)) return;
    free(c->latest);
    c->latest = NULL;
    cursor_clear(&c->sprite);
    c->format = (struct spa_video_info_raw){0};
    if (!param) return;
    if (spa_format_video_raw_parse(param, &c->format) < 0 ||
        !c->format.size.width || !c->format.size.height ||
        (uint64_t)c->format.size.width * c->format.size.height > 32000000) {
        fail(c);
        return;
    }
    switch (c->format.format) {
    case SPA_VIDEO_FORMAT_RGBx:
    case SPA_VIDEO_FORMAT_RGBA:
    case SPA_VIDEO_FORMAT_RGB:
        c->rgb = true;
        break;
    case SPA_VIDEO_FORMAT_BGRx:
    case SPA_VIDEO_FORMAT_BGRA:
    case SPA_VIDEO_FORMAT_BGR:
        c->rgb = false;
        break;
    default:
        fail(c);
        return;
    }
    c->pixel_bytes = (c->format.format == SPA_VIDEO_FORMAT_RGB ||
                      c->format.format == SPA_VIDEO_FORMAT_BGR) ? 3 : 4;
    uint8_t buf[512];
    struct spa_pod_builder b = SPA_POD_BUILDER_INIT(buf, sizeof buf);
    const struct spa_pod *params[2];
    params[0] = spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_ParamBuffers, SPA_PARAM_Buffers,
        SPA_PARAM_BUFFERS_dataType, SPA_POD_CHOICE_FLAGS_Int(1 << SPA_DATA_MemFd));
    if (c->cursor)
        params[1] = spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_ParamMeta, SPA_PARAM_Meta,
            SPA_PARAM_META_type, SPA_POD_Id(SPA_META_Cursor),
            SPA_PARAM_META_size, SPA_POD_CHOICE_RANGE_Int(CURSOR_META_BYTES(128),
                CURSOR_META_BYTES(1), CURSOR_META_BYTES(CURSOR_SIDE)));
    if (c->window_crop)
        params[1] = spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_ParamMeta, SPA_PARAM_Meta,
            SPA_PARAM_META_type, SPA_POD_Id(SPA_META_VideoCrop),
            SPA_PARAM_META_size, SPA_POD_Int(sizeof(struct spa_meta_region)));
    if (pw_stream_update_params(c->stream, params, (c->cursor || c->window_crop) ? 2 : 1) < 0) fail(c);
}

// Non-realtime callbacks run under the thread-loop lock. Return each shared
// buffer immediately, including while the editor is selecting or paused.
static void process(void *data) {
    struct capture *c = data;
    struct pw_buffer *pw = pw_stream_dequeue_buffer(c->stream);
    if (!pw) return;
    struct spa_buffer *buf = pw->buffer;
#ifdef FLYPIN_WINDOW_PROBE
    if (c->window_crop) probe_buffer(buf);
#endif
    uint32_t w = c->format.size.width, h = c->format.size.height;
    if (c->failed || !w || !h) goto done;
    // For a still image freeze both the very first complete frame and
    // its pointer before later callbacks can change either one.
    if (c->first_only && c->latest) goto done;
    struct spa_meta_header *header = spa_buffer_find_meta_data(buf, SPA_META_Header, sizeof *header);
    if (header && (header->flags & SPA_META_HEADER_FLAG_CORRUPTED)) goto done;
    if (c->cursor) {
        cursor_update(&c->sprite, buf);
        if (c->sprite.changed) pw_thread_loop_signal(c->loop, false);
        if (!buf->n_datas) goto done;
    }
    if (buf->n_datas != 1) goto invalid;
    struct spa_data *plane = buf->datas;
    struct spa_chunk *chunk = plane->chunk;
    if (!chunk || !chunk->size || (chunk->flags & SPA_CHUNK_FLAG_CORRUPTED)) goto done;
    uint32_t pitch = w*c->pixel_bytes;
    // MAP_BUFFERS can expose a mapped MemFd as MemPtr on older PipeWire.
    if (!plane->data || (plane->type != SPA_DATA_MemFd && plane->type != SPA_DATA_MemPtr)
        || chunk->stride < (int32_t)pitch
        || chunk->offset > plane->maxsize || chunk->size > plane->maxsize - chunk->offset
        || (uint64_t)(h-1)*chunk->stride + pitch > chunk->size) goto invalid;
    // Keep full-frame capacity if a later crop grows before the consumer reads.
    if (!c->latest) c->latest = malloc((size_t)w*h*4);
    if (!c->latest) goto invalid;
    const uint8_t *src = (const uint8_t *)plane->data + chunk->offset;
    if (c->window_crop) {
        struct spa_meta_region *crop = spa_buffer_find_meta_data(buf, SPA_META_VideoCrop, sizeof *crop);
        if (crop && crop->region.size.width && crop->region.size.height) {
            struct spa_region r = crop->region;
            if (r.position.x < 0 || r.position.y < 0 ||
                (uint64_t)r.position.x + r.size.width > w ||
                (uint64_t)r.position.y + r.size.height > h) goto invalid;
            src += (size_t)r.position.y * chunk->stride + (size_t)r.position.x * c->pixel_bytes;
            w = r.size.width;
            h = r.size.height;
        }
    }
    for (uint32_t y=0; y<h; y++) {
        const uint8_t *in = src + (size_t)y*chunk->stride;
        uint8_t *out = c->latest + (size_t)y*w*4;
        if (!c->rgb && c->pixel_bytes == 4) {
            memcpy(out, in, w*4);
            continue;
        }
        for (uint32_t x=0; x<w; x++, in+=c->pixel_bytes, out+=4) {
            out[0] = in[c->rgb ? 2 : 0];
            out[1] = in[1];
            out[2] = in[c->rgb ? 0 : 2];
            out[3] = 255;
        }
    }
    c->width = w;
    c->height = h;
    pw_thread_loop_signal(c->loop, false);
    goto done;
invalid:
    fail(c);
done:
    pw_stream_queue_buffer(c->stream, pw);
}

static const struct pw_stream_events events = {
    .version = PW_VERSION_STREAM_EVENTS, .state_changed = state,
    .param_changed = format, .process = process
};

void flypin_pw_close(struct capture *c) {
    if (!c) return;
    if (c->started) pw_thread_loop_stop(c->loop);
    if (c->registry) {
        spa_hook_remove(&c->registry_listener);
        pw_proxy_destroy((struct pw_proxy *)c->registry);
    }
    if (c->stream) {
        spa_hook_remove(&c->listener);
        pw_stream_destroy(c->stream);
    }
    if (c->core) pw_core_disconnect(c->core);
    if (c->context) pw_context_destroy(c->context);
    if (c->loop) pw_thread_loop_destroy(c->loop);
    free(c->latest);
    cursor_clear(&c->sprite);
    free(c);
}

static struct capture *connect_stream(int fd, uint32_t node, uint64_t serial, bool cursor, bool first_only, bool window_crop) {
    if (fd < 0 || node == PW_ID_ANY) return NULL;
    pthread_once(&init, initialize);
    struct capture *c = calloc(1, sizeof *c);
    if (!c) return NULL;
    c->cursor = cursor;
    c->window_crop = window_crop;
    c->first_only = first_only;
    if (!(c->loop = pw_thread_loop_new("flypin-portal", NULL))) goto error;
    if (!(c->context = pw_context_new(pw_thread_loop_get_loop(c->loop), NULL, 0))) goto error;
    int copy = fcntl(fd, F_DUPFD_CLOEXEC, 3);
    if (copy < 0) goto error;
    if (!(c->core = pw_context_connect_fd(c->context, copy, NULL, 0))) goto error;
    if (window_crop) {
        c->window_node = node;
        c->registry = pw_core_get_registry(c->core, PW_VERSION_REGISTRY, 0);
        if (!c->registry) goto error;
        pw_registry_add_listener(c->registry, &c->registry_listener, &registry_events, c);
    }
    struct pw_properties *props = pw_properties_new(PW_KEY_MEDIA_TYPE, "Video",
        PW_KEY_MEDIA_CATEGORY, "Capture", PW_KEY_MEDIA_ROLE, "Screen", NULL);
    if (!props) goto error;
    if (serial && pw_properties_setf(props, PW_KEY_TARGET_OBJECT, "%" PRIu64, serial) < 0) {
        pw_properties_free(props);
        goto error;
    }
    if (!(c->stream = pw_stream_new(c->core, "FlyPin", props))) goto error;
    pw_stream_add_listener(c->stream, &c->listener, &events, c);
    uint8_t buf[512];
    struct spa_pod_builder b = SPA_POD_BUILDER_INIT(buf, sizeof buf);
    const struct spa_pod *params[] = {
        spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_Format, SPA_PARAM_EnumFormat,
            SPA_FORMAT_mediaType, SPA_POD_Id(SPA_MEDIA_TYPE_video),
            SPA_FORMAT_mediaSubtype, SPA_POD_Id(SPA_MEDIA_SUBTYPE_raw),
            SPA_FORMAT_VIDEO_format, SPA_POD_CHOICE_ENUM_Id(7,
                SPA_VIDEO_FORMAT_BGRx, SPA_VIDEO_FORMAT_BGRx, SPA_VIDEO_FORMAT_BGRA,
                SPA_VIDEO_FORMAT_RGBx, SPA_VIDEO_FORMAT_RGBA, SPA_VIDEO_FORMAT_RGB, SPA_VIDEO_FORMAT_BGR))
    };
    if (pw_stream_connect(c->stream, PW_DIRECTION_INPUT, serial ? PW_ID_ANY : node,
            PW_STREAM_FLAG_AUTOCONNECT | PW_STREAM_FLAG_MAP_BUFFERS,
            params, 1) < 0 || pw_thread_loop_start(c->loop) < 0) goto error;
    c->started = true;
    return c;
error:
    flypin_pw_close(c);
    return NULL;
}

// Preserve the monitor ABI used by existing packages. Only grants
// requesting cursor_mode=Metadata negotiate SPA_META_Cursor.
struct capture *flypin_pw_open(int fd, uint32_t node, uint64_t serial) {
    return connect_stream(fd, node, serial, false, false, false);
}
struct capture *flypin_pw_open_window(int fd, uint32_t node, uint64_t serial) {
    return connect_stream(fd, node, serial, false, false, true);
}
struct capture *flypin_pw_open_cursor(int fd, uint32_t node, uint64_t serial) {
    return connect_stream(fd, node, serial, true, false, false);
}
struct capture *flypin_pw_open_still(int fd, uint32_t node, uint64_t serial) {
    return connect_stream(fd, node, serial, true, true, false);
}

// Transfer a private copy to the caller. The video and its cursor snapshot
// are taken under one lock. Status 2 is a cursor-only update, never a frame.
static int take_frame(struct capture *c, void **pixels, int *width, int *height,
                      struct cursor_image *sprite, bool wait) {
    pw_thread_loop_lock(c->loop);
    if (wait && !c->latest && !c->failed && !(sprite && c->sprite.changed)) {
        struct timespec deadline;
        pw_thread_loop_get_time(c->loop, &deadline, 100000000);
        pw_thread_loop_timed_wait_full(c->loop, &deadline);
    }
    int result = c->failed ? -1 : c->latest ? 1 : 0;
    if (sprite) {
        if (result == 0 && c->sprite.changed) result = 2;
        if (result > 0) cursor_snapshot(&c->sprite, sprite);
    }
    if (result == 1) {
        *width = c->width;
        *height = c->height;
        *pixels = c->latest;
        c->latest = NULL;
    }
    pw_thread_loop_unlock(c->loop);
    return result;
}

int flypin_pw_take_cursor(struct capture *c, void **pixels, int *width, int *height,
                          struct cursor_image *sprite) {
    return take_frame(c, pixels, width, height, sprite, true);
}

int flypin_pw_take_latest(struct capture *c, void **pixels, int *width, int *height) {
    return take_frame(c, pixels, width, height, NULL, false);
}

int flypin_pw_take(struct capture *c, void **pixels, int *width, int *height) {
    return flypin_pw_take_cursor(c, pixels, width, height, NULL);
}

void flypin_pw_free(void *pixels) { free(pixels); }
