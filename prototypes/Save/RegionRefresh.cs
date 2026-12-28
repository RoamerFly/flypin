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
        private bool live, capturing, disposed;
        private int generation;
        internal bool Busy => live || capturing;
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
                if (parent.toolbar.IncludeCursor) ToggleCursor(persist: false);
            }
        }

        private static ScrollPointer? SampleCursor(PixelRect desktop, SKBitmap frame)
        {
            var sample = new ScrollPointer(false);
            try
            {
                var target = OperatingSystem.IsMacOS() ? new PixelRect(0,0,frame.Width,frame.Height) : desktop;
                sample.Remember(target,0,0,frame,frame.Width,desktop);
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
                    sample.Draw(overlay);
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

        internal void ToggleCursor(bool persist = true)
        {
            if (Busy || disposed || parent.frameControls == null) return;
            try
            {
                var current = IncludesCursor;
                var next = parent.toolbar with { IncludeCursor = !current };
                Show(clean ?? source,pointer,!current);
                if (persist)
                {
                    try { next.Store(Portable.Data); }
                    catch { Show(clean ?? source,pointer,current); throw; }
                    parent.toolbar = next;
                }
            }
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
            host.Opacity = 1;
        }

        internal async void Finish()
        {
            if (!live || disposed || area is not PixelRect desktop || refreshed == null) return;
            int current = generation;
            live = false;
            capturing = true;
            SKBitmap? pixels = null;
            ScrollPointer? sample = null;
            try
            {
                await Task.Delay(100,revoked);
                if (disposed || generation != current || !host.IsVisible) return;
                using var next = await DesktopCapture.Grab(desktop,false,revoked);
                if (disposed || generation != current || revoked.IsCancellationRequested || !host.IsVisible) return;
                if (next == null || next.Width != parent.selectionSize.Width || next.Height != parent.selectionSize.Height)
                    throw new IOException("画面尺寸发生变化，请重新截图。");
                pixels = next.Copy(SKColorType.Bgra8888) ?? throw new IOException("无法转换新画面。");
                sample = SampleCursor(desktop,pixels);
                var handle = host.TryGetPlatformHandle()?.Handle ?? 0;
                if (OperatingSystem.IsMacOS()) handle = MacPointer.SnapWindowNumber(handle);
                var controls = parent.targets?.Elements ?? parent.guides.CaptureDetectElements;
                var targets = await Task.Run(() => SnapTargets.Read(desktop,parent.selectionSize,revoked,controls,handle),revoked);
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
            catch (OperationCanceledException) when (revoked.IsCancellationRequested) { }
            catch (Exception ex) { parent.layerWarning = "刷新失败，保留原画面。" + ex.Message; }
            finally
            {
                sample?.Dispose();
                pixels?.Dispose();
                capturing = false;
                if (!disposed && host.IsVisible)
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
            latest?.Dispose();
            clean?.Dispose();
            stamped?.Dispose();
            pointer?.Dispose();
        }
    }
}
