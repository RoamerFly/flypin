using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

// Keep one compositing surface per GIF, not one full bitmap per frame.
internal sealed class GifFrames : IDisposable
{
    private readonly SKCodec codec;
    private readonly SKBitmap surface;
    private readonly SKCodecFrameInfo[] frames;
    private int decoded = -1;
    internal byte[] Bytes { get; }
    internal int Count => frames.Length;
    internal int Delay(int frame) => Math.Clamp(frames[frame].Duration,20,60000);

    private GifFrames(byte[] bytes, SKCodec codec)
    {
        Bytes = bytes;
        this.codec = codec;
        frames = codec.FrameInfo;
        var info = codec.Info;
        surface = new SKBitmap(info.Width,info.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
    }

    internal static GifFrames? Open(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length <= 0) return null;
        if (input.Length > 32*1024*1024)
        {
            using var codec = SKCodec.Create(input);
            if (codec is { EncodedFormat: SKEncodedImageFormat.Gif, FrameCount: > 1 })
                throw new IOException("GIF 动图文件最多 32 MiB。");
            return null;
        }
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return Open(bytes);
    }

    internal static GifFrames? Open(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        var codec = SKCodec.Create(data);
        if (codec == null) return null;
        try
        {
            if (codec.EncodedFormat != SKEncodedImageFormat.Gif || codec.FrameCount < 2)
                return null;
            if (bytes.Length > 32*1024*1024 || (long)codec.Info.Width*codec.Info.Height > 16000000)
                throw new IOException("GIF 动图文件最多 32 MiB，画布最多 1600 万像素。");
            DesktopCapture.CheckImageSize(codec.Info.Width,codec.Info.Height);
            var result = new GifFrames(bytes,codec);
            codec = null;
            return result;
        }
        finally { codec?.Dispose(); }
    }

    internal Bitmap Decode(int index)
    {
        bool reuse = decoded >= 0 && decoded+1 == index && frames[index].RequiredFrame >= 0 &&
            frames[decoded].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious;
        var options = reuse ? new SKCodecOptions(index,decoded) : new SKCodecOptions(index);
        decoded = -1;
        if (codec.GetPixels(surface.Info,surface.GetPixels(),surface.RowBytes,options) != SKCodecResult.Success)
            throw new IOException("动图帧解码失败。");
        decoded = index;
        return new Bitmap(PixelFormat.Bgra8888,AlphaFormat.Premul,surface.GetPixels(),
            new PixelSize(surface.Width,surface.Height),new Vector(96,96),surface.RowBytes);
    }

    public void Dispose()
    {
        surface.Dispose();
        codec.Dispose();
    }
}

internal sealed partial class PinWindow
{
    private GifFrames? animation;
    private int frame;
    private bool paused, decoding;
    private DispatcherTimer? playback;
    private MenuItem? toggle, freeze;
    private Image? picture;

    private void SetUpPlayback(List<MenuItem> menu)
    {
        playback = new DispatcherTimer();
        playback.Tick += Advance;
        toggle = new MenuItem { Header = "暂停动图", InputGesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.Space) };
        freeze = new MenuItem { Header = "转为图片贴图", InputGesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.F) };
        toggle.Click += (_,_) => PauseAnimation(!paused);
        freeze.Click += (_,_) => FreezeFrame();
        menu.Add(toggle);
        menu.Add(freeze);
        PropertyChanged += (_,e) => {
            if (e.Property == IsVisibleProperty) ScheduleFrame();
        };
    }

    private void ScheduleFrame()
    {
        playback?.Stop();
        if (animation == null || decoding || paused || !IsVisible || exiting) return;
        playback!.Interval = TimeSpan.FromMilliseconds(animation.Delay(frame));
        playback.Start();
    }

    private async void Advance(object? sender, EventArgs args)
    {
        playback!.Stop();
        var source = animation;
        if (source == null || paused || decoding || exiting) return;
        decoding = true;
        try
        {
            int next = (frame+1)%source.Count;
            var requested = effects;
            var (pixels,view) = await Task.Run(() => {
                var raw = source.Decode(next);
                try { return (raw,requested.Render(raw)); }
                catch { raw.Dispose(); throw; }
            });
            if (animation != source || paused || !IsVisible || exiting || requested != effects)
            {
                view?.Dispose();
                pixels.Dispose();
                return;
            }
            ReplaceFrame(pixels,next,view);
        }
        catch (Exception)
        {
            if (animation == source)
            {
                PauseAnimation(true);
                report("无法解码下一帧，已暂停动图。");
            }
        }
        finally
        {
            decoding = false;
            if (source != animation) source.Dispose();
            ScheduleFrame();
        }
    }

    private void ReplaceFrame(Bitmap pixels, int index, Bitmap? view = null)
    {
        var old = bitmap;
        ShowAdjusted(view,pixels);
        bitmap = pixels;
        frame = index;
        old?.Dispose();
    }

    private void PauseAnimation(bool pause)
    {
        paused = pause;
        toggle!.Header = paused ? "播放动图" : "暂停动图";
        ScheduleFrame();
        SaveLayout();
    }

    private void RestorePlayback(int? index)
    {
        if (animation == null || index == null) return;
        int saved = Math.Clamp(index.Value,0,animation.Count-1);
        if (saved != frame) ReplaceFrame(animation.Decode(saved),saved);
        paused = true;
        toggle!.Header = "播放动图";
    }

    private void StopPlayback()
    {
        playback?.Stop();
        if (!decoding) animation?.Dispose();
        animation = null;
    }

    private void FreezeFrame()
    {
        if (animation == null) return;
        try
        {
            // A completed PNG takes precedence over its GIF if interrupted here.
            if (persisted) Write(".png",Png(source:true));
            StopPlayback();
            toggle!.IsVisible = freeze!.IsVisible = false;
            editInk!.IsVisible = hideInk!.IsVisible = true;
            if (persisted) { SaveLayout(); File.Delete(FileName(".gif")); }
            report("已将当前帧转为图片贴图。");
        }
        catch (Exception error) { report("定格保存失败。" + error.Message); }
    }

    private static (Bitmap Pixels,GifFrames? Frames) OpenPicture(string path)
    {
        if (Path.GetExtension(path).Equals(".gif",StringComparison.OrdinalIgnoreCase) &&
            GifFrames.Open(path) is { } gif)
        {
            try { return (gif.Decode(0),gif); }
            catch { gif.Dispose(); throw; }
        }
        return (ReadSnapshot(path),null);
    }

    internal static async Task<PinWindow?> LoadPicture(string path, Action<string> report, Func<bool> closed)
    {
        var (pixels,frames) = await Task.Run(() => OpenPicture(path));
        if (closed()) { pixels.Dispose(); frames?.Dispose(); return null; }
        return new PinWindow(pixels,report,frames:frames);
    }
}
