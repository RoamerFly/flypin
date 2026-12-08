using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

internal sealed class PinAnimation : IDisposable
{
    internal const int MaximumBytes = 32 * 1024 * 1024;
    internal readonly byte[] Bytes;
    readonly MemoryStream stream;
    readonly Image image;
    readonly byte[] delays;
    readonly int count;
    int frame;

    internal static byte[] Read(string path)
    {
        using (var file = File.OpenRead(path))
        {
            if (file.Length == 0 || file.Length > MaximumBytes) return null;
            var bytes = new byte[(int)file.Length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = file.Read(bytes,offset,bytes.Length-offset);
                if (read == 0) return null;
                offset += read;
            }
            return bytes;
        }
    }

    internal PinAnimation(byte[] bytes)
    {
        Bytes = bytes;
        stream = new MemoryStream(bytes,false);
        try
        {
            image = Image.FromStream(stream,true,true);
            if (image.RawFormat.Guid != ImageFormat.Gif.Guid || !ImageAnimator.CanAnimate(image) ||
                (long)image.Width*image.Height > 16000000)
                throw new ArgumentException("需要可播放的 GIF，画布最多 1600 万像素。");
            count = image.GetFrameCount(FrameDimension.Time);
            if (Array.IndexOf(image.PropertyIdList,0x5100) >= 0) delays = image.GetPropertyItem(0x5100).Value;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal int Delay
    {
        get {
            int index = frame * 4;
            int value = delays != null && index + 4 <= delays.Length ? BitConverter.ToInt32(delays,index) : 10;
            return (int)Math.Max(20L,Math.Min(60000L,value*10L));
        }
    }
    internal Bitmap Snapshot() { return new Bitmap(image); }
    internal int Frame { get { return frame; } }
    internal Bitmap Advance()
    {
        Seek((frame+1)%count);
        return Snapshot();
    }
    internal void Seek(int index)
    {
        frame = Math.Max(0,Math.Min(count-1,index));
        image.SelectActiveFrame(FrameDimension.Time,frame);
    }
    public void Dispose()
    {
        if (image!=null) image.Dispose();
        stream.Dispose();
    }
}

internal sealed partial class Pin
{
    PinAnimation animation;
    Bitmap animationFrame;
    Timer animationTimer;
    bool animationPaused;

    internal void ConfigureAnimation(PinAnimation gif,bool paused,int frame=0)
    {
        if (frame!=0)
        {
            gif.Seek(frame);
            animationFrame=gif.Snapshot();
        }
        animation = gif;
        animationPaused = paused;
        animationTimer = new Timer { Interval=gif.Delay };
        animationTimer.Tick += (s,e) => {
            try
            {
                var next = animation.Advance();
                if (animationFrame!=null) animationFrame.Dispose();
                animationFrame=next;
                animationTimer.Interval=animation.Delay;
                RefreshOrientation();
                Invalidate();
            }
            catch (ArgumentException)
            {
                animationPaused=true;
                UpdateAnimationTimer();
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                animationPaused=true;
                UpdateAnimationTimer();
            }
        };
        VisibleChanged += AnimationVisibilityChanged;
        UpdateAnimationTimer();
    }

    void UpdateAnimationTimer()
    {
        if (animationTimer!=null) animationTimer.Enabled=Visible && !animationPaused;
    }
    void AnimationVisibilityChanged(object sender,EventArgs e) { UpdateAnimationTimer(); }
    void DisposeAnimation()
    {
        if (animation==null) return;
        VisibleChanged -= AnimationVisibilityChanged;
        animationTimer.Dispose();
        animationTimer=null;
        animation.Dispose();
        animation=null;
        if (animationFrame!=null) animationFrame.Dispose();
        animationFrame=null;
    }
}
