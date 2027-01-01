using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal sealed class PipeWireVideo : IDisposable
{
    private const string Gst = "libgstreamer-1.0.so.0";
    private const string App = "libgstapp-1.0.so.0";
    [DllImport(Gst)] private static extern int gst_init_check(nint argc,nint argv,nint error);
    [DllImport(Gst)] private static extern nint gst_element_factory_find(string name);
    [DllImport(Gst)] private static extern nint gst_parse_launch(string description, out nint error);
    [DllImport("libglib-2.0.so.0")] private static extern void g_error_free(nint error);
    [DllImport(Gst)] private static extern nint gst_bin_get_by_name(nint bin,string name);
    [DllImport(Gst)] private static extern void gst_pipeline_use_clock(nint pipeline, nint clock);
    [DllImport(Gst)] private static extern int gst_element_set_state(nint element, int state);
    [DllImport(Gst)] private static extern void gst_object_unref(nint obj);
    [DllImport(Gst)] private static extern void gst_sample_unref(nint sample);
    [DllImport(Gst)] private static extern nint gst_sample_get_caps(nint sample);
    [DllImport(Gst)] private static extern nint gst_caps_get_structure(nint caps,uint index);
    [DllImport(Gst)] private static extern int gst_structure_get_int(nint structure,string field,out int value);
    [DllImport(Gst)] private static extern nint gst_sample_get_buffer(nint sample);
    [DllImport(Gst)] private static extern nuint gst_buffer_get_size(nint buffer);
    [DllImport(Gst)] private static extern nuint gst_buffer_extract(nint buffer,nuint offset,nint data,nuint size);
    [DllImport(Gst)] private static extern nint gst_element_get_bus(nint element);
    [DllImport(Gst)] private static extern nint gst_bus_pop_filtered(nint bus,uint flags);
    [DllImport(Gst)] private static extern void gst_message_unref(nint message);
    [DllImport(App)] private static extern nint gst_app_sink_try_pull_sample(nint sink,ulong timeout);
    [DllImport(App)] private static extern int gst_app_sink_is_eos(nint sink);
    [DllImport(Gst)] private static extern nint gst_buffer_get_meta(nint buffer,nuint api);
    [DllImport("libgstvideo-1.0.so.0")] private static extern nuint gst_video_crop_meta_api_get_type();
    [StructLayout(LayoutKind.Sequential)]
    private struct VideoCrop
    {
        public uint Flags;
        public nint Info;
        public uint X,Y,Width,Height;
    }
    private readonly nint pipeline, sink, bus;

    internal static void Check()
    {
        const string missing = "需要 GStreamer、基础插件和 PipeWire 插件。可关闭自动长截图后逐帧截取。";
        try
        {
            if (gst_init_check(0,0,0)==0) throw new IOException(missing);
            foreach (var name in new[] { "pipewiresrc", "identity", "videoconvert", "appsink" })
            {
                var factory = gst_element_factory_find(name);
                if (factory==0) throw new IOException(missing);
                gst_object_unref(factory);
            }
        }
        catch (DllNotFoundException e) { throw new IOException(missing,e); }
    }

    internal PipeWireVideo(SafeFileHandle remote, uint id, ulong? serial)
    {
        // The pipeline accepts only numeric identifiers from this portal session.
        string target = serial.HasValue ? $"target-object={serial.Value}" : $"path={id}";
        // Some portals recycle a small set of BGRx buffers. Drop invalid samples
        // before conversion and request BGRA so the sink does not retain those buffers.
        pipeline = gst_parse_launch($"pipewiresrc fd={remote.DangerousGetHandle()} {target} always-copy=true " +
            "! identity drop-buffer-flags=corrupted ! videoconvert ! video/x-raw,format=BGRA " +
            "! appsink name=frames max-buffers=1 drop=true sync=false", out var error);
        try
        {
            if (error!=0 || pipeline==0) throw new IOException("无法建立窗口视频通道。");
            // A discarded startup frame may have PTS zero and the following
            // frame a compositor uptime. Do not wait that interval in GstBaseSrc.
            // The app samples the latest frame on its own recording clock.
            gst_pipeline_use_clock(pipeline,0);
            sink = gst_bin_get_by_name(pipeline,"frames");
            bus = gst_element_get_bus(pipeline);
            if (sink==0 || bus==0 || gst_element_set_state(pipeline,4)==0)
                throw new IOException("窗口共享未启动。");
        }
        catch { Dispose(); throw; }
        finally { if (error!=0) g_error_free(error); }
    }

    internal SKBitmap? Read(bool first, CancellationToken cancel, bool windowCrop=false)
    {
        // A static window need not publish another frame. Keep the toolbar responsive.
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            cancel.ThrowIfCancellationRequested();
            var sample = gst_app_sink_try_pull_sample(sink,100_000_000);
            if (sample!=0)
            {
                try { return Copy(sample,windowCrop); }
                finally { gst_sample_unref(sample); }
            }
            var message = gst_bus_pop_filtered(bus,3); // error or EOS
            if (message!=0) gst_message_unref(message);
            if (message!=0 || gst_app_sink_is_eos(sink)!=0) throw new IOException("共享窗口已关闭或连接中断。");
            if (!first) return null;
        } while (timer.Elapsed.TotalSeconds<12);
        throw new IOException("未收到共享画面。请重新选择来源，并在共享的窗口或屏幕上滚动页面或移动窗口。");
    }

    private static SKBitmap Copy(nint sample,bool windowCrop)
    {
        nint caps = gst_sample_get_caps(sample), buffer = gst_sample_get_buffer(sample);
        var fields = caps!=0 ? gst_caps_get_structure(caps,0) : 0;
        if (fields==0 || buffer==0 || gst_structure_get_int(fields,"width",out int width)==0 ||
            gst_structure_get_int(fields,"height",out int height)==0 ||
            width<1 || height<1 || (long)width*height>32_000_000)
            throw new IOException("共享窗口尺寸无效或超出限制。");
        var size = (nuint)(width*height*4);
        if (gst_buffer_get_size(buffer)!=size) throw new IOException("共享窗口像素排列不受支持。");
        var image = new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        if (gst_buffer_extract(buffer,0,image.GetPixels(),size)!=size)
        {
            image.Dispose();
            throw new IOException("共享窗口像素读取不完整。");
        }
        // A compositor can store a window in a monitor-sized buffer. Use only
        // an explicit crop from this sample, never infer the bounds from colour.
        if (windowCrop)
        {
            try
            {
                var ptr=gst_buffer_get_meta(buffer,gst_video_crop_meta_api_get_type());
                if (ptr!=0)
                {
                    var crop=Marshal.PtrToStructure<VideoCrop>(ptr);
                    if (crop.Width==0 || crop.Height==0 || (long)crop.X+crop.Width>width || (long)crop.Y+crop.Height>height)
                        throw new IOException("共享窗口的可见范围无效。");
                    if (crop.Width!=width || crop.Height!=height)
                    {
                        var rect=SKRectI.Create((int)crop.X,(int)crop.Y,(int)crop.Width,(int)crop.Height);
                        using var subset=new SKBitmap();
                        if (!image.ExtractSubset(subset,rect)) throw new IOException("无法读取共享窗口范围。");
                        var copy=subset.Copy() ?? throw new IOException("无法复制共享窗口画面。");
                        image.Dispose();
                        image=copy;
                    }
                }
            }
            catch { image.Dispose(); throw; }
        }
        return DesktopCapture.MakeOpaque(image);
    }

    public void Dispose()
    {
        if (pipeline!=0) gst_element_set_state(pipeline,1);
        if (sink!=0) gst_object_unref(sink);
        if (bus!=0) gst_object_unref(bus);
        if (pipeline!=0) gst_object_unref(pipeline);
    }
}
