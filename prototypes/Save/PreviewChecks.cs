using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal static async Task VerifyMemory(string folder)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var metrics = new List<string>();
        void Measure(string phase)
        {
            process.Refresh();
            metrics.Add($"{phase}: working={process.WorkingSet64 >> 20} peak={process.PeakWorkingSet64 >> 20} managed={GC.GetTotalMemory(false) >> 20} MiB");
            File.WriteAllLines(Path.Combine(folder, "metrics.txt"), metrics);
        }
        metrics.Add($"heap_limit={GC.GetGCMemoryInfo().TotalAvailableMemoryBytes}");
        Measure("base");
        var editors = new[] { new SaveWindow(), new SaveWindow() };
        var buffers = new List<WeakReference>();
        try
        {
            foreach (var editor in editors)
            {
                editor.Show();
                editor.Format.SelectedIndex = 3;
            }
            await Task.WhenAll(editors.Select((editor, i) =>
                editor.OpenImageAsync(Path.Combine(folder, "..", $"{i}.png"))));
            await Task.WhenAll(editors.Select(e => e.pendingPreview)).WaitAsync(TimeSpan.FromSeconds(30));
            for (int i = 0; i < editors.Length; i++)
            {
                var e = editors[i];
                int pixels = i == 0 ? 32_000_000 : 12_000_000;
                if (!e.Save.IsEnabled || e.encoded == null || e.encoded.Length < pixels * 4 ||
                    e.preview == null || e.preview.PixelSize.Width * e.preview.PixelSize.Height != pixels)
                    throw new IOException("Incomplete full-size preview: " + e.Message.Text);
                buffers.Add(new WeakReference(e.encoded));
                e.Folder.Text = folder;
                e.Stem.Text = $"out{i}";
                e.WriteImage();
            }
            Measure("open");
        }
        finally { foreach (var editor in editors) editor.Close(); }
        await Task.Delay(500);
        Measure("closed");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Measure("collected");
        if (editors.Any(e => !e.closed) || buffers.Any(b => b.IsAlive))
            throw new IOException("Closed editors retained exported data");
        GC.KeepAlive(editors);

        var burst = new SaveWindow();
        burst.Show();
        try
        {
            await burst.VerifySwitching(folder);
            Measure("switched");
        }
        finally { if (!burst.closed) burst.Close(); }
    }

    private async Task VerifySwitching(string folder)
    {
        var limit = TimeSpan.FromSeconds(20);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        int calls = 0;
        string FileAt(int n) => Path.Combine(folder, "..", $"{n}.png");
        SKBitmap HeldDecode(string path)
        {
            if (Dispatcher.UIThread.CheckAccess()) throw new IOException("Decode on UI thread");
            int index = Interlocked.Increment(ref calls);
            var image = DesktopCapture.ReadImage(path);
            if (index <= 2)
            {
                (index == 1 ? started : both).TrySetResult();
                if (!(index == 1 ? releaseFirst : releaseSecond).Wait(limit))
                {
                    image.Dispose();
                    throw new TimeoutException("Decode barrier timed out");
                }
            }
            return image;
        }
        Format.SelectedIndex = 0; // Prior TIFF saves update the remembered format.
        var first = DecodeImageAsync(FileAt(0), HeldDecode);
        try
        {
            await started.Task.WaitAsync(limit);
            var second = DecodeImageAsync(FileAt(1), HeldDecode);
            await both.Task.WaitAsync(limit);
            var skipped = Enumerable.Range(0, 48)
                .Select(i => DecodeImageAsync(FileAt(i % 2), HeldDecode)).ToArray();
            var latest = DecodeImageAsync(FileAt(1), HeldDecode);
            await Task.WhenAll(skipped).WaitAsync(limit);
            if (calls != 2 || Save.IsEnabled || !loadingImage || latest.IsCompleted)
                throw new IOException("Obsolete queued decodes started or published");
            releaseSecond.Set();
            await Task.WhenAll(second, latest).WaitAsync(limit);
            await pendingPreview.WaitAsync(limit);
            if (calls != 3 || !Save.IsEnabled || loadingImage ||
                preview?.PixelSize != new PixelSize(4000, 3000))
                throw new IOException("Latest decode did not bypass the stalled file");
            Folder.Text = folder;
            Stem.Text = "latest";
            WriteImage();
            releaseFirst.Set();
            await first.WaitAsync(limit);
            if (source?.Width != 4000 || decodeSlots.CurrentCount != 2)
                throw new IOException("Late decode replaced current image");
            var replaced = OpenImageAsync(FileAt(1));
            var capture = new SKBitmap(23, 15);
            capture.Erase(SKColors.Orange);
            SetSource(capture);
            await replaced.WaitAsync(limit);
            if (!ReferenceEquals(source, capture) || !Save.IsEnabled || loadingImage)
                throw new IOException("Late open displaced the new capture");
            // Close before UI dispatch can publish a pending load.
            var closing = OpenImageAsync(FileAt(0));
            Close();
            await closing.WaitAsync(limit);
            if (!closed || source != null || encoded != null || loadingImage || decodeSlots.CurrentCount != 2)
                throw new IOException("Closed editor retained an image or a decode slot");
        }
        finally
        {
            releaseFirst.Set();
            releaseSecond.Set();
        }
    }

    internal async Task VerifyPreview(string folder)
    {
        Folder.Text = folder;
        var limit = TimeSpan.FromSeconds(25);
        await pendingPreview.WaitAsync(limit);
        if (!Save.IsEnabled || source?.Width != 2048) throw new IOException("Missing initial preview: " + Message.Text);
        var action = new RoutedEventArgs();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int beats = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => beats++;
        timer.Start();
        try
        {
            Format.SelectedIndex = 1;
            for (int i = 0; i < 24; i++) JpegQuality.Value = 45 + i;
            Format.SelectedIndex = 4;
            Rotate(null, action);
            FlipHorizontal(null,action);
            for (int i=0; i<8; i++)
            {
                ShowOriginal(null,action);
                ShowCurrent(null,action);
            }
            Format.SelectedIndex = 0;
            if (Save.IsEnabled || encoded != null || pendingPreview.IsCompleted)
                throw new IOException("Published a stale preview while editing");
            PinCurrent(null, action);
            if (pins.Count != 0) throw new IOException("Pinned stale preview");
            var elapsed = clock.ElapsedMilliseconds;
            await pendingPreview.WaitAsync(limit);
            if (beats < 2 || !Save.IsEnabled || preview?.PixelSize != new PixelSize(1152,2048))
                throw new IOException("UI did not make progress: " + Message.Text);
            Stem.Text = "旋转";
            WriteImage();
            PinCurrent(null, action);
            if (pins.Count != 1) throw new IOException("Pin failed: " + Message.Text);
            pins.Single().TogglePersistence();
            pins.Single().ExitSession();
            File.WriteAllText(Path.Combine(folder, "metrics.txt"), $"changes_ms={elapsed} ticks={beats}");
        }
        finally { timer.Stop(); }

        foreach (var index in new[] { 1, 2, 3, 4, 5 })
        {
            Format.SelectedIndex = index;
            await pendingPreview.WaitAsync(limit);
            if (!Save.IsEnabled || preview?.PixelSize != new PixelSize(1152, 2048))
                throw new IOException($"Large format {index}: " + Message.Text);
            WriteImage();
        }
        Format.SelectedIndex = 0;
        await pendingPreview.WaitAsync(limit);
        ShowOriginal(null,action);
        await pendingPreview.WaitAsync(limit);
        Stem.Text = "原始尺寸";
        WriteImage();
        ShowCurrent(null,action);
        await pendingPreview.WaitAsync(limit);
        Stem.Text = "恢复视图";
        WriteImage();
        var last = encoded;
        try
        {
            await OpenImageAsync(Path.Combine(folder, "不存在.png"));
            throw new InvalidOperationException("Missing source accepted");
        }
        catch (IOException) { }
        if (loadingImage || encoded != last || !Save.IsEnabled)
            throw new IOException("Decode failure lost prior edit");

        // Hold an actual worker result across a new source and a window close.
        async Task Late(SaveWindow window, bool close)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var job = window.RenderLater(new PreviewSpec(1024,576,0,".jpg",65,true,false), () => {
                if (Dispatcher.UIThread.CheckAccess()) throw new IOException("Work on UI thread");
                ready.TrySetResult();
                release.Wait(limit);
            });
            try
            {
                await ready.Task.WaitAsync(limit);
                if (close) window.Close();
                else
                {
                    var fresh = new SKBitmap(103,71);
                    fresh.Erase(SKColors.MediumSeaGreen);
                    window.SetSource(fresh);
                    if (!window.Save.IsEnabled) throw new IOException("Replacement delayed");
                }
            }
            finally { release.Set(); }
            await job.WaitAsync(limit);
            if (window.rendering != null || window.renderSlot.CurrentCount != 1 ||
                (!close && window.preview?.PixelSize != new PixelSize(103,71)))
                throw new IOException("Late result escaped cancellation");
        }
        await Late(this, false);
        Stem.Text = "替换";
        WriteImage();
        var other = new SaveWindow();
        other.Show();
        try
        {
            other.SetSource(new SKBitmap(640,360));
            await Late(other, true);
        }
        finally { if (!other.closed) other.Close(); }
    }
}
