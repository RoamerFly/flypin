using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using FlyPin.Core;
using SkiaSharp;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Retain only a small in-memory reference image. The annotation file contains
// transparent strokes, never the underlying screenshot or any control chrome.
internal sealed class RecordingInkController : IDisposable
{
    private readonly SaveWindow owner;
    private readonly PixelRect target;
    private readonly RecordingClock clock;
    private readonly WindowRecording? feed;
    private string session;
    private readonly SKBitmap initial;
    private readonly CancellationTokenSource stop = new();
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private RecordingInkBoard? board;
    private bool closed, loading, live, blocked;
    private int revision;
    internal RecordingCueTrack Timeline { get; private set; }
    private bool WindowShare => feed != null && !monitor;
    private readonly bool monitor;
    private readonly bool fixture;

    internal RecordingInkController(SaveWindow owner, string session, RecordingClock clock,
        WindowRecording? feed, bool monitor, bool fixture, PixelRect target, PixelRect crop, SKBitmap frame)
    {
        this.owner = owner;
        this.session = session;
        this.clock = clock;
        this.feed = feed;
        this.monitor = monitor;
        this.fixture = fixture;
        this.target = target;
        Timeline = new(session, target.Size, Blank);
        double ratio = Math.Min(1, Math.Min(1280d / crop.Width, 800d / crop.Height));
        initial = new SKBitmap(Math.Max(1, (int)Math.Round(crop.Width * ratio)),
            Math.Max(1, (int)Math.Round(crop.Height * ratio)), SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(initial);
        using var image = SKImage.FromBitmap(frame);
        canvas.DrawImage(image, SKRect.Create(crop.X, crop.Y, crop.Width, crop.Height),
            SKRect.Create(0, 0, initial.Width, initial.Height), new SKSamplingOptions(SKFilterMode.Linear));
        refresh.Tick += (_, _) => { if (live) RefreshReference(); };
    }

    private byte[] Blank()
    {
        using var pixels = new SKBitmap(target.Width, target.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        pixels.Erase(SKColors.Transparent);
        using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray() ?? throw new IOException("无法准备标注图层。");
    }

    // The normal recording toolbar remains actionable. Reserve space for the
    // native window borders and title, including on a second scaled display.
    internal (PixelPoint Point, double Width, double Height)? Dock(Window bar)
    {
        if (monitor || OperatingSystem.IsMacOS()) return null;
        var controls = new PixelRect(bar.Position, new PixelSize((int)Math.Ceiling(bar.Width * bar.RenderScaling),
            (int)Math.Ceiling(bar.Height * bar.RenderScaling)));
        foreach (var screen in owner.Screens.All)
        {
            var area = screen.WorkingArea;
            double scale = screen.Scaling;
            if (area.Width < 540 * scale || area.Height < 415 * scale) continue;
            int gap = (int)Math.Ceiling(24 * scale);
            int top = (int)Math.Ceiling(47 * scale);
            int right = area.Right - gap, bottom = area.Bottom - gap;
            foreach (int y in new[] { area.Y + top, controls.Bottom + top, target.Bottom + top })
            foreach (int x in new[] { area.X + gap, controls.Right + gap, target.Right + gap })
            {
                if (x < area.X || y < area.Y || x >= right || y >= bottom) continue;
                foreach (var edgeX in new[] { right, controls.X - gap, target.X - gap })
                foreach (var edgeY in new[] { bottom, controls.Y - gap, target.Y - gap })
                {
                    int w = Math.Min((int)(900 * scale), Math.Min(right, edgeX) - x);
                    int h = Math.Min((int)(670 * scale), Math.Min(bottom, edgeY) - y);
                    if (w < 510 * scale || h < 340 * scale) continue;
                    var rect = new PixelRect(x - gap, y - top, w + 2 * gap, h + gap + top);
                    if (rect.Intersects(controls) || (!WindowShare && rect.Intersects(target))) continue;
                    return (new PixelPoint(x, y), w / scale, h / scale);
                }
            }
        }
        return null;
    }

    // Called only after discarding the previous take. Reset the ink timeline,
    // queued prompts and undo stack before opening the next worker.
    internal void Retake(string next)
    {
        Hide();
        var previous = board;
        board = null;
        previous?.Close();
        session = next;
        Timeline = new(session, target.Size, Blank);
    }

    internal bool CanDrawLive(Window bar) => WindowShare || Dock(bar) != null;

    internal void Open(Window bar, bool showClicks = false, RecordingInkBoard? monitorOverlay = null)
    {
        if (closed || blocked) return;
        if (board?.IsVisible == true) { board.Activate(); return; }
        if (board == null)
        {
            board = new RecordingInkBoard(target.Width, target.Height, data => {
                if (blocked || closed) throw new IOException("录屏正在切换，请稍后再画。");
                Timeline.Publish(clock.Frame, data);
            }, monitorOverlay: monitorOverlay);
            board.InsertCue = (point, secondary, label) => {
                if (blocked || closed) throw new IOException("录屏正在切换，请稍后再添加提示。");
                Timeline.Insert(clock.Frame, point, secondary, label);
            };
            board.SetBackdrop(initial);
            board.Closing += (sender, e) => { if (!closed && ReferenceEquals(board, sender)) { e.Cancel = true; Hide(); } };
            board.PositionChanged += (_, _) => GuardPlacement();
            board.SizeChanged += (_, _) => GuardPlacement();
        }
        if (live && !WindowShare)
        {
            var slot = Dock(bar) ?? throw new IOException("可用空间不足，请暂停后标注。");
            board.WindowStartupLocation = WindowStartupLocation.Manual;
            board.Width = slot.Width;
            board.Height = slot.Height;
            board.Position = slot.Point;
        }
        else board.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        board.SetBoardCues(live && WindowShare && showClicks);
        board.Show();
        board.Activate();
        RefreshReference();
        if (live) refresh.Start();
    }

    private void GuardPlacement()
    {
        if (!live || WindowShare || board is not { IsVisible: true }) return;
        var frame = board.FrameSize ?? board.Bounds.Size;
        var bounds = new PixelRect(board.Position, PixelSize.FromSize(frame, board.RenderScaling));
        if (bounds.Intersects(target)) Hide();
    }

    private void Hide()
    {
        refresh.Stop();
        revision++;
        board?.SetBoardCues(false);
        if (board?.IsVisible == true)
        {
            board.CancelGesture();
            board.Hide();
        }
    }

    internal void Transition(bool busy, bool recording)
    {
        blocked = busy;
        if (busy) Hide();
        else if (!recording) board?.SetBoardCues(false);
        live = recording;
    }

    private async void RefreshReference()
    {
        if (closed || loading || board?.IsVisible != true) return;
        loading = true;
        int generation = revision;
        try
        {
            using var frame = live
                ? feed != null ? feed.Preview() : fixture ? null : await DesktopCapture.Grab(target, false, stop.Token)
                : clock.Frame > 0 ? await LastFrame(stop.Token) : null;
            if (!closed && generation == revision && frame != null) board.SetBackdrop(frame);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or
            InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            if (!closed && generation == revision) board.Title = "FlyPin · 标注参考画面未更新";
        }
        finally { loading = false; }
    }

    // While paused read a sealed frame, never recapture the desktop. Crop away
    // the single-pixel padding that FFV1 may have needed for an odd selection.
    private async Task<SKBitmap?> LastFrame(CancellationToken cancel)
    {
        var clip = new DirectoryInfo(session).EnumerateFiles("clip-*.mkv")
            .Where(f => f.LinkTarget == null && (f.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderBy(f => f.Name, StringComparer.Ordinal).LastOrDefault();
        if (clip == null) return null;
        string tool = Path.Combine(AppContext.BaseDirectory, "env", "bin", OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        using var child = new Process { StartInfo = new ProcessStartInfo(tool) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = {
                "-v", "error", "-nostdin", "-sseof", "-0.12", "-protocol_whitelist", "file", "-f", "matroska",
                "-i", clip.FullName, "-an", "-sn", "-frames:v", "1",
                "-vf", $"crop={target.Width}:{target.Height}:0:0:exact=1,scale={initial.Width}:{initial.Height}",
                "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
            }
        } };
        if (!child.Start()) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var stopChild = timeout.Token.Register(() => {
            try { if (!child.HasExited) child.Kill(true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var data = new byte[initial.ByteCount];
        await Task.WhenAll(child.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
            child.StandardOutput.BaseStream.ReadExactlyAsync(data, timeout.Token).AsTask(),
            child.WaitForExitAsync(timeout.Token));
        if (child.ExitCode != 0) return null;
        var image = new SKBitmap(initial.Info);
        Marshal.Copy(data, 0, image.GetPixels(), data.Length);
        return image;
    }

    public void Dispose()
    {
        closed = true;
        refresh.Stop();
        stop.Cancel();
        board?.Close();
        initial.Dispose();
        stop.Dispose();
    }
}
