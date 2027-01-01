// F06-11: generated pixels and a separate SPA cursor on a private PipeWire bus.
// F01-17: build with -DFLYPIN_TEST_MONITOR for a full Weston output and a
// distinct second cursor position. This is a separate executable in CI.
// Usage: wayland-cursor-source page.bgrx state.txt [--no-cursor]
// Atomically replace state.txt with "row hot_x hot_y [mode]\n".
// mode 1 (default) supplies the bitmap, 0 only moves it, -1 makes it invisible.
// mode 2 sends a position update without any video data (unchanged page).
#define _GNU_SOURCE
#include <pipewire/pipewire.h>
#include <spa/param/video/format-utils.h>
#include <fcntl.h>
#include <inttypes.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <unistd.h>

#ifdef FLYPIN_TEST_4K
enum { WIDTH=3840, HEIGHT=2160, ROWS=2*HEIGHT };
#elif defined(FLYPIN_TEST_MONITOR)
enum { WIDTH=1600, HEIGHT=1000, ROWS=HEIGHT };
#else
enum { WIDTH=320, HEIGHT=200, ROWS=440 };
#endif
enum { STRIDE=4*WIDTH, FRAME=STRIDE*HEIGHT,
       ICON=19, HOT=9, CURSOR=sizeof(struct spa_meta_cursor)+sizeof(struct spa_meta_bitmap)+4*ICON*ICON };
#ifdef FLYPIN_TEST_SYNC
enum { FRAME_HZ=25 };
#else
enum { FRAME_HZ=10 };
#endif
static uint8_t page[ROWS*STRIDE];
static const char *control;
static struct pw_main_loop *main_loop;
static struct pw_stream *stream;
static struct spa_source *timer;
static uint64_t serial;
static bool no_cursor;
static int result;

static void fail(const char *message)
{
    fprintf(stderr,"cursor source failed: %s\n",message);
    result=1;
    pw_main_loop_quit(main_loop);
}

static int private_socket(void)
{
    const char *home=getenv("HOME"), *runtime=getenv("XDG_RUNTIME_DIR"), *base=getenv("RUNNER_TEMP");
    const char *ci=getenv("GITHUB_ACTIONS"), *runner=getenv("RUNNER_ENVIRONMENT");
    struct stat info;
    struct sockaddr_un address={.sun_family=AF_UNIX};
    if (!home || !runtime || !base || !ci || !runner || strcmp(ci,"true") ||
        strcmp(runner,"github-hosted") || strcmp(runtime,home) || base[0]!='/' ||
        strncmp(runtime,base,strlen(base)) || runtime[strlen(base)]!='/' ||
        strstr(runtime,"/../") || lstat(runtime,&info) || !S_ISDIR(info.st_mode) ||
        info.st_uid!=geteuid() || (info.st_mode & 077) ||
        snprintf(address.sun_path,sizeof(address.sun_path),"%s/pipewire-0",runtime)>=(int)sizeof(address.sun_path) ||
        lstat(address.sun_path,&info) || !S_ISSOCK(info.st_mode) || info.st_uid!=geteuid()) return -1;
    // Explicit socket only. Never resolve a default session or inspect a desktop.
    int fd=socket(AF_UNIX,SOCK_STREAM|SOCK_CLOEXEC,0);
    if (fd>=0 && connect(fd,(struct sockaddr *)&address,sizeof(address))) { close(fd); return -1; }
    return fd;
}

static bool read_file(const char *path,void *bytes,size_t size,bool exact)
{
    int fd=open(path,O_RDONLY|O_NOFOLLOW|O_CLOEXEC|O_NONBLOCK);
    if (fd<0) return false;
    struct stat info;
    bool ok=!fstat(fd,&info) && S_ISREG(info.st_mode) && info.st_uid==geteuid() &&
        info.st_size>0 && (exact ? info.st_size==(off_t)size : info.st_size<(off_t)size) &&
        read(fd,bytes,size)==info.st_size;
    close(fd);
    return ok;
}

static void set_cursor(struct spa_meta_cursor *cursor,int x,int y,int mode)
{
    // Clear all fields first: the pool reuses buffers, including old bitmaps.
    memset(cursor,0,CURSOR);
    cursor->id=1;
    cursor->position=SPA_POINT(x,y);
    if (!mode || mode==2) return; // Same ID, no bitmap. Keep the previous nonzero hotspot.
    cursor->bitmap_offset=sizeof(*cursor);
    cursor->hotspot=SPA_POINT(HOT,HOT);
    struct spa_meta_bitmap *bitmap=(void *)(cursor+1);
    bitmap->format=SPA_VIDEO_FORMAT_BGRA;
    bitmap->size=SPA_RECTANGLE(ICON,ICON);
    bitmap->stride=ICON*4;
    if (mode<0) return; // Valid bitmap metadata with zero data offset means hidden.
    bitmap->offset=sizeof(*bitmap);
    uint8_t *p=(void *)(bitmap+1);
    for (int j=0;j<ICON;j++) for (int i=0;i<ICON;i++,p+=4) {
        if (i==HOT || j==HOT) {
            memset(p,255,4);
#ifdef FLYPIN_TEST_MONITOR
            // A fresh F5 grant carries a different shape bitmap at its new
            // position. Reusing only the old sprite must fail pixel checks.
            if (x==1030 && y==495) { p[0]=56; p[1]=190; }
#endif
        }
        else if (abs(i-HOT)==1 || abs(j-HOT)==1) p[3]=255;
    }
}

static void produce(void *unused)
{
    (void)unused;
    struct pw_buffer *buffer=pw_stream_dequeue_buffer(stream);
    if (!buffer) return;
    struct spa_buffer *frame=buffer->buffer;
    struct spa_meta_cursor *cursor=spa_buffer_find_meta_data(frame,SPA_META_Cursor,CURSOR);
    if ((!cursor && !no_cursor) || frame->n_datas!=1 || !frame->datas[0].data ||
        !frame->datas[0].chunk || frame->datas[0].maxsize<FRAME) {
        fail(cursor || no_cursor ? "no mapped BGRx buffer" : "SPA_META_Cursor not negotiated");
        return;
    }
    char line[96]={0},extra;
    int row,x,y,mode=1;
    int fields=read_file(control,line,sizeof(line),false)
        ? sscanf(line,"%d %d %d %d %c",&row,&x,&y,&mode,&extra) : 0;
    if ((fields!=3 && fields!=4) || row<0 || row>ROWS-HEIGHT ||
        x<0 || x>=WIDTH || y<0 || y>=HEIGHT || mode< -1 || mode>2 || (mode==2 && no_cursor)) {
        fail("invalid frame state");
        return;
    }
    struct spa_data *plane=&frame->datas[0];
    const int bytes=mode==2 ? 0 : FRAME;
    if (bytes) memcpy(plane->data,page+row*STRIDE,FRAME);
#ifdef FLYPIN_TEST_SYNC
    // Repeat a source sequence in each corner of the 320x128 recording.
    // The last two cells identify the corner, catching mirrored crops.
    if (bytes) for (int k=0;k<4;k++) {
        int left=(k&1)?208:0, top=36+((k&2)?120:0);
        unsigned code=(serial & 4095) | (k<<12);
        for (int bit=0;bit<14;bit++) for (int dy=0;dy<8;dy++)
            memset((uint8_t *)plane->data+(top+dy)*STRIDE+4*(left+8*bit),
                   (code>>bit)&1 ? 235 : 16,32);
    }
#endif
#ifdef FLYPIN_TEST_MONITOR
    // Distinguish a stale frame, a stale cursor and a mix of the two.
    if (serial) {
        x=1170; y=660;
        if (bytes) memcpy((uint8_t *)plane->data+444*STRIDE+800*4,(uint8_t[]){0,0,255,0},4);
    }
#endif
    *plane->chunk=(struct spa_chunk){.size=bytes,.stride=STRIDE};
    struct spa_meta_header *header=spa_buffer_find_meta_data(frame,SPA_META_Header,sizeof(*header));
    if (header) *header=(struct spa_meta_header){.seq=serial,.pts=(int64_t)serial*(1000000000/FRAME_HZ)};
    if (!no_cursor) set_cursor(cursor,x,y,mode);
    else if (cursor) memset(cursor,0,CURSOR);
    if (pw_stream_queue_buffer(stream,buffer)<0) { fail("frame submission"); return; }
    printf("frame=%" PRIu64 " row=%d x=%d y=%d mode=%d video=%d\n",serial++,row,x,y,mode,bytes);
    fflush(stdout);
}

static void negotiate(void *unused,uint32_t id,const struct spa_pod *param)
{
    (void)unused;
    if (id!=SPA_PARAM_Format || !param) return;
    struct spa_video_info_raw raw={0};
    if (spa_format_video_raw_parse(param,&raw)<0 || raw.format!=SPA_VIDEO_FORMAT_BGRx ||
        raw.size.width!=WIDTH || raw.size.height!=HEIGHT) { fail("unexpected format"); return; }
    uint8_t space[1024];
    struct spa_pod_builder b=SPA_POD_BUILDER_INIT(space,sizeof(space));
    const struct spa_pod *params[]={
        spa_pod_builder_add_object(&b,SPA_TYPE_OBJECT_ParamBuffers,SPA_PARAM_Buffers,
            SPA_PARAM_BUFFERS_buffers,SPA_POD_CHOICE_RANGE_Int(4,2,32),
            SPA_PARAM_BUFFERS_blocks,SPA_POD_Int(1), SPA_PARAM_BUFFERS_size,SPA_POD_Int(FRAME),
            SPA_PARAM_BUFFERS_stride,SPA_POD_Int(STRIDE),
            SPA_PARAM_BUFFERS_dataType,SPA_POD_CHOICE_FLAGS_Int(1<<SPA_DATA_MemFd)),
        spa_pod_builder_add_object(&b,SPA_TYPE_OBJECT_ParamMeta,SPA_PARAM_Meta,
            SPA_PARAM_META_type,SPA_POD_Id(SPA_META_Header),
            SPA_PARAM_META_size,SPA_POD_Int((int)sizeof(struct spa_meta_header))),
        spa_pod_builder_add_object(&b,SPA_TYPE_OBJECT_ParamMeta,SPA_PARAM_Meta,
            SPA_PARAM_META_type,SPA_POD_Id(SPA_META_Cursor),
            SPA_PARAM_META_size,SPA_POD_CHOICE_RANGE_Int(CURSOR,CURSOR,2*1024*1024))
    };
    if (pw_stream_update_params(stream,params,no_cursor ? 2 : 3)<0) fail("buffer negotiation");
}

static void tick(void *unused,uint64_t elapsed)
{
    (void)unused; (void)elapsed;
    if (pw_stream_trigger_process(stream)<0) fail("timer trigger");
}

static void state(void *unused,enum pw_stream_state old,enum pw_stream_state next,const char *error)
{
    (void)unused; (void)old;
    struct pw_loop *loop=pw_main_loop_get_loop(main_loop);
    struct timespec first={.tv_nsec=1},period={.tv_nsec=1000000000/FRAME_HZ};
    if (next==PW_STREAM_STATE_ERROR) fail(error ? error : "stream error");
    if (next==PW_STREAM_STATE_STREAMING) pw_loop_update_timer(loop,timer,&first,&period,false);
    if (next==PW_STREAM_STATE_PAUSED) pw_loop_update_timer(loop,timer,NULL,NULL,false);
}

static void quit(void *unused,int signal_number)
{
    (void)unused; (void)signal_number;
    pw_main_loop_quit(main_loop);
}

int main(int argc,char **argv)
{
    int fd=private_socket();
    no_cursor=argc==4 && !strcmp(argv[3],"--no-cursor");
    if (fd<0 || (argc!=3 && !no_cursor) || !read_file(argv[1],page,sizeof(page),true)) {
        fprintf(stderr,"Expected a private Actions socket and a %dx%d BGRx test page\n",WIDTH,ROWS);
        return 2;
    }
    control=argv[2];
    pw_init(NULL,NULL);
    main_loop=pw_main_loop_new(NULL);
    if (!main_loop) return 2;
    struct pw_loop *loop=pw_main_loop_get_loop(main_loop);
    struct pw_context *context=pw_context_new(loop,NULL,0);
    struct pw_core *core=context ? pw_context_connect_fd(context,fd,NULL,0) : NULL;
    if (!core) return 2;
    timer=pw_loop_add_timer(loop,tick,NULL);
    if (!timer || !pw_loop_add_signal(loop,SIGTERM,quit,NULL) || !pw_loop_add_signal(loop,SIGINT,quit,NULL)) return 2;
    stream=pw_stream_new(core,"FlyPin cursor fixture",pw_properties_new(
        PW_KEY_MEDIA_CLASS,"Video/Source",PW_KEY_NODE_NAME,"flypin-cursor-test",
        PW_KEY_MEDIA_TYPE,"Video",PW_KEY_MEDIA_ROLE,"Screen",NULL));
    if (!stream) return 2;
    static const struct pw_stream_events events={
        .version=PW_VERSION_STREAM_EVENTS,.state_changed=state,.param_changed=negotiate,.process=produce
    };
    struct spa_hook hook={0};
    pw_stream_add_listener(stream,&hook,&events,NULL);
    uint8_t space[512];
    struct spa_pod_builder b=SPA_POD_BUILDER_INIT(space,sizeof(space));
    const struct spa_pod *format=spa_pod_builder_add_object(&b,SPA_TYPE_OBJECT_Format,SPA_PARAM_EnumFormat,
        SPA_FORMAT_mediaType,SPA_POD_Id(SPA_MEDIA_TYPE_video),
        SPA_FORMAT_mediaSubtype,SPA_POD_Id(SPA_MEDIA_SUBTYPE_raw),
        SPA_FORMAT_VIDEO_format,SPA_POD_Id(SPA_VIDEO_FORMAT_BGRx),
        SPA_FORMAT_VIDEO_size,SPA_POD_Rectangle(&SPA_RECTANGLE(WIDTH,HEIGHT)),
        SPA_FORMAT_VIDEO_framerate,SPA_POD_Fraction(&SPA_FRACTION(FRAME_HZ,1)));
    if (pw_stream_connect(stream,PW_DIRECTION_OUTPUT,PW_ID_ANY,
        PW_STREAM_FLAG_MAP_BUFFERS|PW_STREAM_FLAG_DRIVER,&format,1)<0) return 2;
    if (pw_main_loop_run(main_loop)<0) result=1;
    spa_hook_remove(&hook);
    pw_stream_destroy(stream);
    pw_core_disconnect(core);
    pw_context_destroy(context);
    pw_main_loop_destroy(main_loop);
    pw_deinit();
    return result;
}
