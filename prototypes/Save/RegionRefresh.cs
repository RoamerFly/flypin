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
        private bool live, disposed, passingPointer, restoreFullscreen;
        private readonly bool portal = DesktopCapture.UsesPortal;
        private CancellationTokenSource? capture;
#if CLASSIC_NATIVE
        internal Func<CancellationToken, Task<SKBitmap?>>? ReadTestFrame { get; set; }
#endif
        private int generation;
        internal bool Busy => live || capture != null;
        internal bool IncludesCursor { get; private set; }
        private readonly bool usesStill;
        private bool wantsCursor;
        internal bool AwaitingGrant { get; private set; }
        internal bool HasCursorMenu => !portal || usesStill;
        internal bool CanToggleCursor => !portal || pointer != null;

        internal FrameRefresh(Window host, RegionPicker parent, PixelRect? area,
            Action<SKBitmap>? refreshed, CancellationToken revoked, WindowCast.StillGrant? frozenCursor = null)
        {
            this.host = host;
            this.parent = parent;
            this.area = area;
            this.refreshed = refreshed;
            this.revoked = revoked;
            initial = parent.image;
            source = parent.snapPixels!;
            if (refreshed != null && area is PixelRect desktop)
            {
                if (portal)
                {
                    if (host.PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland" &&
                        MatchingOutput(desktop))
                    {
                        // Request an alpha surface before the first configure.
                        // Opacity alone can leave an opaque black background.
                        host.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
                        host.Background = Avalonia.Media.Brushes.Transparent;
                        parent.frameControls = this;
                        usesStill = frozenCursor != null;
                        wantsCursor = parent.toolbar.IncludeCursor;
                        pointer = FromGrant(frozenCursor?.Cursor,source);
                        if (wantsCursor && pointer != null) ToggleCursor();
                    }
                    return;
                }
                parent.frameControls = this;
                pointer = SampleCursor(desktop,source);
                if (parent.toolbar.IncludeCursor) ToggleCursor();
            }
        }

        private bool MatchingOutput(PixelRect desktop) =>
            host.Screens.All.Count == 1 && host.Screens.All[0].Bounds == desktop &&
            parent.selectionSize == desktop.Size;

        private static ScrollPointer? FromGrant(PortalCursor? cursor, SKBitmap frame)
        {
            if (cursor?.Sample(new PixelRect(0,0,frame.Width,frame.Height)) is not { } sample) return null;
            var result = new ScrollPointer(false);
            result.RememberSample(0,0,frame.Height,sample,cursor.Hotspot);
            return result;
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
            if (!CanToggleCursor || Busy || disposed || parent.frameControls == null) return;
            try
            {
                Show(clean ?? source,pointer,!IncludesCursor);
                wantsCursor = IncludesCursor;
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

        private void SetOpacity(double value)
        {
            if (OperatingSystem.IsMacOS()) MacPointer.SetPickerOpacity(host, value);
            host.Opacity = value;
        }

        internal void Begin(bool passPointer = false)
        {
            if (disposed || Busy || parent.frameControls == null) return;
            if (portal)
            {
                if (!host.IsActive || area is not PixelRect desktop || !MatchingOutput(desktop)) return;
                // Opacity alone still consumes wheel events. Keep keyboard
                // focus, but let the compositor route the pointer normally.
                // A toolbar press needs its own matching pointer release.
                if (passPointer)
                {
                    try
                    {
                        PinInput.SetPassThrough(host,true);
                        passingPointer = true;
                    }
                    catch (Exception error)
                    {
                        parent.layerWarning = "无法预览底层窗口。" + error.Message;
                        parent.InvalidateVisual();
                        return;
                    }
                }
            }
            live = true;
            parent.targets?.CancelControls();
            SetOpacity(0);
            if (portal && host.WindowState == WindowState.FullScreen)
            {
                // Weston places an opaque, input-capturing curtain immediately
                // beneath a fullscreen surface. Leave that layer only while
                // invisible. The capture/selection stays in output pixels.
                restoreFullscreen = true;
                host.WindowState = WindowState.Maximized;
            }
        }

        private void RestorePointer()
        {
            if (!passingPointer) return;
            try { PinInput.SetPassThrough(host,false); passingPointer = false; }
            catch (Exception error) { parent.layerWarning = "无法恢复鼠标操作。" + error.Message; }
        }

        private void ShowPicker()
        {
            RestorePointer();
            if (restoreFullscreen && host.IsVisible)
            {
                // On Weston, entering fullscreen activates the surface. A
                // click on the source or a portal dialog must keep its focus.
                if (host.IsActive) ResumeFullscreen(host,EventArgs.Empty);
                else host.Activated += ResumeFullscreen;
            }
            SetOpacity(1);
        }

        private void ResumeFullscreen(object? sender, EventArgs e)
        {
            host.Activated -= ResumeFullscreen;
            restoreFullscreen = false;
            if (!disposed && host.IsVisible) host.WindowState = WindowState.FullScreen;
        }

        internal void Cancel()
        {
            generation++;
            live = false;
            var pending = capture;
            capture = null;
            AwaitingGrant = false;
            ShowPicker();
            pending?.Cancel();
        }

        private async Task WaitForPicker(CancellationToken token)
        {
            // Never pull focus away from an unrelated app. Give the
            // compositor a moment to restore it after the system dialog.
            if (host.IsActive) return;
            var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Activated(object? sender, EventArgs args) => active.TrySetResult();
            host.Activated += Activated;
            try { await active.Task.WaitAsync(TimeSpan.FromSeconds(2),token); }
            catch (TimeoutException) { }
            finally { host.Activated -= Activated; }
        }

        internal async void Finish()
        {
            if (!live || disposed || area is not PixelRect desktop || refreshed == null) return;
            int current = generation;
            live = false;
            RestorePointer();
            using var pending = capture = CancellationTokenSource.CreateLinkedTokenSource(revoked);
            if (portal) pending.CancelAfter(TimeSpan.FromSeconds(90));
            var token = pending.Token;
            SKBitmap? pixels = null;
            ScrollPointer? sample = null;
            try
            {
                await Task.Delay(100,token);
                if (disposed || generation != current || !host.IsVisible) return;
                if (portal && (passingPointer || !host.IsActive || !MatchingOutput(desktop))) return;
                WindowCast.StillGrant? frozen = null;
                AwaitingGrant = usesStill && WindowCast.WantsStillPointer();
                using var next =
#if CLASSIC_NATIVE
                    ReadTestFrame != null ? await ReadTestFrame(token) :
#endif
                    AwaitingGrant
                        ? await WindowCast.CaptureStill(token, value => frozen = value)
                    : await DesktopCapture.Grab(desktop,false,token);
                if (disposed || generation != current || revoked.IsCancellationRequested || !host.IsVisible) return;
                if (AwaitingGrant && next != null) await WaitForPicker(token);
                if (disposed || generation != current || token.IsCancellationRequested || !host.IsVisible) return;
                if (portal && (!host.IsActive || !MatchingOutput(desktop) || next == null)) return;
                if (next == null || next.Width != parent.selectionSize.Width || next.Height != parent.selectionSize.Height)
                    throw new IOException("画面尺寸发生变化，请重新截图。");
                pixels = next.Copy(SKColorType.Bgra8888) ?? throw new IOException("无法转换新画面。");
                SnapTargets? targets = null;
                if (!portal)
                {
                    sample = SampleCursor(desktop,pixels);
                    var handle = host.TryGetPlatformHandle()?.Handle ?? 0;
                    if (OperatingSystem.IsMacOS()) handle = MacPointer.SnapWindowNumber(handle);
                    var controls = parent.targets?.Elements ?? parent.guides.CaptureDetectElements;
                    targets = await Task.Run(() => SnapTargets.Read(desktop,parent.selectionSize,token,controls,handle),token);
                }
                else sample = FromGrant(frozen?.Cursor,pixels);
                if (disposed || generation != current || revoked.IsCancellationRequested || !host.IsVisible) return;
                Show(pixels,sample,portal ? wantsCursor && sample != null : IncludesCursor);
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
                if (capture == pending) { capture = null; AwaitingGrant = false; }
                if (!disposed && current == generation && host.IsVisible)
                {
                    ShowPicker();
                    if (parent.CanSnap && parent.hasPointer && parent.recalled == null) parent.Hover(parent.cursor);
                    parent.InvalidateVisual();
                }
            }
        }

        public void Dispose()
        {
            disposed = true;
            if (restoreFullscreen) host.Activated -= ResumeFullscreen;
            capture?.Cancel();
            latest?.Dispose();
            clean?.Dispose();
            stamped?.Dispose();
            pointer?.Dispose();
        }
    }
}
