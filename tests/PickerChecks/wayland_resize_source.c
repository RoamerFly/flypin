// F09-15: renegotiate a single private PipeWire node while recording.
// Command file '0' green 800x500, '1' magenta 704x500,
// '2' blue 800x500, '3' magenta 800x416. No desktop input or real media.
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


static int wanted,active=-1;
static const char *control;
static struct pw_main_loop *main_loop;
static struct pw_stream *stream;
static struct spa_source *timer;
static uint64_t serial;
static int result;
#ifdef SECONDARY_RESIZE
static int width(int mode) { return mode==1 ? 1184 : 1280; }
static int height(int mode) { return mode==3 ? 636 : 720; }
#else
static int width(int mode) { return mode==1 ? 704 : 800; }
static int height(int mode) { return mode==3 ? 416 : 500; }
#endif
static void fail(const char *message)
{
    fprintf(stderr,"resize source failed: %s\n",message);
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


static int announce(bool initial)
{
    uint8_t space[512];
    struct spa_pod_builder b=SPA_POD_BUILDER_INIT(space,sizeof(space));
    const struct spa_pod *format=spa_pod_builder_add_object(&b,SPA_TYPE_OBJECT_Format,SPA_PARAM_EnumFormat,
        SPA_FORMAT_mediaType,SPA_POD_Id(SPA_MEDIA_TYPE_video),
        SPA_FORMAT_mediaSubtype,SPA_POD_Id(SPA_MEDIA_SUBTYPE_raw),
        SPA_FORMAT_VIDEO_format,SPA_POD_Id(SPA_VIDEO_FORMAT_BGRx),
        SPA_FORMAT_VIDEO_size,SPA_POD_Rectangle(&SPA_RECTANGLE(width(wanted),height(wanted))),
        SPA_FORMAT_VIDEO_framerate,SPA_POD_Fraction(&SPA_FRACTION(10,1)));

    if (!initial) return pw_stream_update_params(stream,&format,1);
    return pw_stream_connect(stream,PW_DIRECTION_OUTPUT,PW_ID_ANY,
        PW_STREAM_FLAG_MAP_BUFFERS|PW_STREAM_FLAG_DRIVER,&format,1);
}

static void produce(void *unused)
{
    (void)unused;
    if (active<0 || active!=wanted) return;
    struct pw_buffer *buffer=pw_stream_dequeue_buffer(stream);
    if (!buffer) return;
    struct spa_buffer *frame=buffer->buffer;
    int stride=width(active)*4,bytes=stride*height(active);
    if (frame->n_datas!=1 || !frame->datas[0].data || !frame->datas[0].chunk ||
        frame->datas[0].maxsize<(uint32_t)bytes) { fail("bad BGRx buffer"); return; }
    struct spa_data *plane=&frame->datas[0];
    uint32_t color=active==0 ? 0x00ff00 : active==2 ? 0x0000ff : 0xff00ff;
    for (int i=0;i<bytes/4;i++) ((uint32_t *)plane->data)[i]=color;
    *plane->chunk=(struct spa_chunk){.size=bytes,.stride=stride};
    struct spa_meta_header *header=spa_buffer_find_meta_data(frame,SPA_META_Header,sizeof(*header));
    if (header) *header=(struct spa_meta_header){.seq=serial,.pts=(int64_t)serial*100000000};
    if (pw_stream_queue_buffer(stream,buffer)<0) { fail("submit"); return; }
    printf("mode=%d frame=%" PRIu64 " size=%dx%d\n",active,serial++,width(active),height(active));
    fflush(stdout);
}
static void negotiate(void *unused,uint32_t id,const struct spa_pod *param)
{
    (void)unused;
    if (id!=SPA_PARAM_Format) return;
    active=-1;
    if (!param) return;
    struct spa_video_info_raw raw={0};
    if (spa_format_video_raw_parse(param,&raw)<0 || raw.format!=SPA_VIDEO_FORMAT_BGRx ||
        raw.size.width!=width(wanted) || raw.size.height!=height(wanted)) { fail("unexpected format"); return; }
    active=wanted;
    int stride=width(active)*4;
    uint8_t space[1024];
    struct spa_pod_builder b=SPA_POD_BUILDER_INIT(space,sizeof(space));
    const struct spa_pod *params[]={
        spa_pod_builder_add_object(&b,SPA_TYPE_OBJECT_ParamBuffers,SPA_PARAM_Buffers,
            SPA_PARAM_BUFFERS_buffers,SPA_POD_CHOICE_RANGE_Int(4,2,32),
            SPA_PARAM_BUFFERS_blocks,SPA_POD_Int(1), SPA_PARAM_BUFFERS_size,SPA_POD_Int(stride*height(active)),
            SPA_PARAM_BUFFERS_stride,SPA_POD_Int(stride),
            SPA_PARAM_BUFFERS_dataType,SPA_POD_CHOICE_FLAGS_Int(1<<SPA_DATA_MemFd)),
        spa_pod_builder_add_object(&b,SPA_TYPE_OBJECT_ParamMeta,SPA_PARAM_Meta,
            SPA_PARAM_META_type,SPA_POD_Id(SPA_META_Header),
            SPA_PARAM_META_size,SPA_POD_Int((int)sizeof(struct spa_meta_header))),

    };
    if (pw_stream_update_params(stream,params,2)<0) fail("buffer negotiation");
}

static void tick(void *unused,uint64_t elapsed)
{
    (void)unused; (void)elapsed;
    char line[8]={0};
    if (!read_file(control,line,sizeof(line),false) || line[0]<'0' || line[0]>'3') {
        fail("bad control"); return;
    }
    if (wanted!=line[0]-'0') {
        wanted=line[0]-'0';
        active=-1;
        fprintf(stderr,"request mode=%d\n",wanted);
        if (announce(false)<0) fail("renegotiation");
        return;
    }
    if (active>=0 && pw_stream_trigger_process(stream)<0) fail("trigger");
}
static void state(void *unused,enum pw_stream_state old,enum pw_stream_state next,const char *error)
{
    (void)unused; (void)old;
    struct pw_loop *loop=pw_main_loop_get_loop(main_loop);
    struct timespec first={.tv_nsec=1},period={.tv_nsec=100000000};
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

    if (fd<0 || argc!=2) return 2;
    control=argv[1];
    pw_init(NULL,NULL);
    main_loop=pw_main_loop_new(NULL);
    if (!main_loop) return 2;
    struct pw_loop *loop=pw_main_loop_get_loop(main_loop);
    struct pw_context *context=pw_context_new(loop,NULL,0);
    struct pw_core *core=context ? pw_context_connect_fd(context,fd,NULL,0) : NULL;
    if (!core) return 2;
    timer=pw_loop_add_timer(loop,tick,NULL);
    if (!timer || !pw_loop_add_signal(loop,SIGTERM,quit,NULL) || !pw_loop_add_signal(loop,SIGINT,quit,NULL)) return 2;
    stream=pw_stream_new(core,"FlyPin resize fixture",pw_properties_new(
        PW_KEY_MEDIA_CLASS,"Video/Source",PW_KEY_NODE_NAME,"flypin-resize-test",
        PW_KEY_MEDIA_TYPE,"Video",PW_KEY_MEDIA_ROLE,"Screen",NULL));
    if (!stream) return 2;
    static const struct pw_stream_events events={
        .version=PW_VERSION_STREAM_EVENTS,.state_changed=state,.param_changed=negotiate,.process=produce
    };
    struct spa_hook hook={0};
    pw_stream_add_listener(stream,&hook,&events,NULL);
    if (announce(true)<0) return 2;
    if (pw_main_loop_run(main_loop)<0) result=1;
    spa_hook_remove(&hook);
    pw_stream_destroy(stream);
    pw_core_disconnect(core);
    pw_context_destroy(context);
    pw_main_loop_destroy(main_loop);
    pw_deinit();
    return result;
}
