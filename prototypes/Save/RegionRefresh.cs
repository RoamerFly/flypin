using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // The caller owns the original frame. Cursor stamps and refreshes are
    // independent snapshots. Transfer only the final accepted output.
    private sealed class FrameRefresh : IDisposable
    {
        private readonly Window host;
        private readonly RegionPicker parent;
        private readonly PixelRect? area;
        private readonly Action<SKBitmap>? refreshed;
        private readonly CancellationToken revoked;
        private readonly Bitmap initial;
        private readonly SKBitmap source;
        private Bitmap? latest;
        private SKBitmap? clean, stamped;
        private ScrollPointer? pointer;
        private bool live, disposed;
        private CancellationTokenSource? capture;
#if CLASSIC_NATIVE
        internal Func<CancellationToken, Task<SKBitmap?>>? ReadTestFrame { get; set; }
#endif
        private int generation;
        internal bool Busy => live || capture != null;
        internal bool IncludesCursor { get; private set; }

        internal FrameRefresh(Window host, RegionPicker parent, PixelRect? area,
            Action<SKBitmap>? refreshed, CancellationToken revoked)
        {
            this.host = host;
            this.parent = parent;
            this.area = area;
            this.refreshed = refreshed;
            this.revoked = revoked;
            initial = parent.image;
            source = parent.snapPixels!;
            if (refreshed != null && area is PixelRect desktop && !DesktopCapture.UsesPortal)
            {
                parent.frameControls = this;
                pointer = SampleCursor(desktop,source);
                if (parent.toolbar.IncludeCursor) ToggleCursor();
            }
        }

        private static ScrollPointer? SampleCursor(PixelRect desktop, SKBitmap frame)
        {
            var sample = new ScrollPointer(false);
            try
            {
                var target = OperatingSystem.IsMacOS() ? new PixelRect(0,0,frame.Width,frame.Height) : desktop;
                sample.Remember(target,0,0,frame,frame.Width,desktop,allowPartial:true);
                return sample;
            }
            catch (Exception)
            {
                // Unavailable cursor APIs should not prevent normal capture.
                sample.Dispose();
                return null;
            }
        }

        private void Show(SKBitmap raw, ScrollPointer? sample, bool includeCursor)
        {
            SKBitmap? overlay = null;
            try
            {
                if (includeCursor && sample != null)
                {
                    overlay = raw.Copy(SKColorType.Bgra8888) ?? throw new IOException("无法合成鼠标指针。");
                    sample.Draw(overlay,allowPartial:true);
                }
                var pixels = overlay ?? raw;
                var view = pixels == source ? null : new Bitmap(PixelFormat.Bgra8888,
                    pixels.AlphaType == SKAlphaType.Opaque ? AlphaFormat.Opaque : AlphaFormat.Premul,
                    pixels.GetPixels(),parent.selectionSize,new Vector(96,96),pixels.RowBytes);
                parent.ReleasePreview();
                latest?.Dispose();
                stamped?.Dispose();
                latest = view;
                stamped = overlay;
                overlay = null;
                parent.image = view ?? initial;
                parent.snapPixels = pixels;
                parent.layerWarning = null;
                parent.hover = null;
                IncludesCursor = includeCursor;
                parent.InvalidateVisual();
            }
            finally { overlay?.Dispose(); }
        }

        // The preference is the initial state only. As in 1.0.1, the
        // backtick key and selection menu change just this captured frame.
        internal void ToggleCursor()
        {
            if (Busy || disposed || parent.frameControls == null) return;
            try { Show(clean ?? source,pointer,!IncludesCursor); }
            catch (Exception ex)
            {
                parent.layerWarning = ex.Message;
                parent.InvalidateVisual();
            }
        }

        internal void Publish()
        {
            var result = stamped ?? clean;
            if (result == null || refreshed == null) return;
            refreshed(result);
            if (stamped != null) stamped = null;
            else clean = null;
        }

        internal void Begin()
        {
            if (disposed || Busy || parent.frameControls == null) return;
            live = true;
            parent.targets?.CancelControls();
            host.Opacity = 0;
        }

        internal void Cancel()
        {
            generation++;
            live = false;
            var pending = capture;
            capture = null;
            host.Opacity = 1;
            pending?.Cancel();
        }

        internal async void Finish()
        {
            if (!live || disposed || area is not PixelRect desktop || refreshed == null) return;
            int current = generation;
            live = false;
            using var pending = capture = CancellationTokenSource.CreateLinkedTokenSource(revoked);
            var token = pending.Token;
            SKBitmap? pixels = null;
            ScrollPointer? sample = null;
            try
            {
                await Task.Delay(100,token);
                if (disposed || generation != current || !host.IsVisible) return;
#if CLASSIC_NATIVE
                using var next = ReadTestFrame != null ? await ReadTestFrame(token) :
                    await DesktopCapture.Grab(desktop,false,token);
#else
                using var next = await DesktopCapture.Grab(desktop,false,token);
#endif
                if (disposed || generation != current || revoked.IsCancellationRequested || !host.IsVisible) return;
                if (next == null || next.Width != parent.selectionSize.Width || next.Height != parent.selectionSize.Height)
                    throw new IOException("画面尺寸发生变化，请重新截图。");
                pixels = next.Copy(SKColorType.Bgra8888) ?? throw new IOException("无法转换新画面。");
                sample = SampleCursor(desktop,pixels);
                var handle = host.TryGetPlatformHandle()?.Handle ?? 0;
                if (OperatingSystem.IsMacOS()) handle = MacPointer.SnapWindowNumber(handle);
                var controls = parent.targets?.Elements ?? parent.guides.CaptureDetectElements;
                var targets = await Task.Run(() => SnapTargets.Read(desktop,parent.selectionSize,token,controls,handle),token);
                if (disposed || generation != current || revoked.IsCancellationRequested || !host.IsVisible) return;
                Show(pixels,sample,IncludesCursor);
                parent.targets?.CancelControls();
                parent.targets = targets;
                parent.snapHit = null;
                clean?.Dispose();
                pointer?.Dispose();
                clean = pixels;
                pointer = sample;
                pixels = null;
                sample = null;
            }
            catch (Exception) when (disposed || token.IsCancellationRequested || generation != current) { }
            catch (Exception ex) { parent.layerWarning = "刷新失败，保留原画面。" + ex.Message; }
            finally
            {
                sample?.Dispose();
                pixels?.Dispose();
                // Esc permits a new refresh immediately. A late response from
                // the cancelled read must not reveal the new live view.
                if (capture == pending) capture = null;
                if (!disposed && current == generation && host.IsVisible)
                {
                    host.Opacity = 1;
                    if (parent.CanSnap && parent.hasPointer && parent.recalled == null) parent.Hover(parent.cursor);
                    parent.InvalidateVisual();
                }
            }
        }

        public void Dispose()
        {
            disposed = true;
            capture?.Cancel();
            latest?.Dispose();
            clean?.Dispose();
            stamped?.Dispose();
            pointer?.Dispose();
        }
    }
}
