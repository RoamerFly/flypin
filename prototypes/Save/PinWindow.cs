using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

internal sealed class PinWindow : Window
{
    private sealed record Layout(int X, int Y, double Scale);
    private static string Store => Path.Combine(Portable.Data, "pin-prototype");
    private readonly Guid id;
    private readonly Bitmap bitmap;
    private readonly Action<string> report;
    private readonly MenuItem keep = new() { Header = "重启后保留" };
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private double zoom;
    private bool persisted;
    private bool exiting;
    private string FileName(string extension) => Path.Combine(Store, id.ToString("N") + extension);

    internal PinWindow(Bitmap snapshot, Action<string> report, Guid? restoredId = null)
    {
        this.report = report;
        bitmap = snapshot;
        id = restoredId ?? Guid.NewGuid();
        persisted = restoredId.HasValue;
        // A remapped GNOME surface gets a new compositor identity. Give its
        // replacement an opaque label which never contains the image path.
        Title = DesktopCapture.UsesPortal ? $"FlyPin 贴图 · {id.ToString("N")[..12]}" : "FlyPin 贴图";
        WindowDecorations = WindowDecorations.None;
        if (OperatingSystem.IsLinux()) WaylandProperties.SetAppId(this, "org.flypin.pin");
        Topmost = true;
        Focusable = true;
        Activated += (_, _) => Focus();
        ShowInTaskbar = false;
        CanResize = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        var copy = new MenuItem { Header = "复制图片" };
        var pass = new MenuItem { Header = "鼠标穿透" };
        var close = new MenuItem { Header = "关闭贴图" };
        copy.Click += (_, _) => Copy();
        pass.Click += (_, _) => PassThrough();
        close.Click += (_, _) => Close();
        keep.Click += (_, _) => TogglePersistence();
        UpdateMenu();
        var view = new Border {
            Background = Brushes.Transparent, BorderThickness = new Thickness(1),
            BorderBrush = Brush.Parse("#71007563"),
            Child = new Image { Source = snapshot, Stretch = Stretch.Uniform },
            ContextMenu = new ContextMenu { ItemsSource = new[] { copy, pass, keep, close } }
        };
        Content = view;
        view.PointerPressed += (_, e) => {
            if (!e.GetCurrentPoint(view).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) ResizeTo(1);
            else BeginMoveDrag(e);
        };
        view.PointerWheelChanged += (_, e) => {
            ResizeTo(zoom * Math.Pow(1.12, e.Delta.Y));
            e.Handled = true;
        };
        KeyDown += (_, e) => {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.P) PassThrough();
            else if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control)) TogglePersistence();
            else if (e.Key == Key.C && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) Copy();
        };
        PositionChanged += (_, _) => ScheduleSave();
        debounce.Tick += (_, _) => { debounce.Stop(); SaveLayout(); };
        Closed += (_, _) => {
            debounce.Stop();
            if (!exiting && persisted) Forget();
            bitmap.Dispose();
        };
    }

    private void UpdateMenu() => keep.Header = persisted ? "不再保留" : "重启后保留";

    private void ResizeTo(double scale)
    {
        var size = bitmap.PixelSize;
        int longest = Math.Max(size.Width, size.Height);
        zoom = Math.Clamp(scale, Math.Min(1, 40.0/longest), Math.Min(8, 12000.0/longest));
        Width = Math.Max(4, Math.Round(size.Width * zoom) + 2);
        Height = Math.Max(4, Math.Round(size.Height * zoom) + 2);
        ScheduleSave();
    }

    private void Center(int index, PixelRect? fallback = null)
    {
        var screen = (fallback is PixelRect r ? Screens.ScreenFromPoint(r.Position) : null)
            ?? Screens.Primary ?? Screens.All.First();
        var bounds = fallback ?? screen.Bounds;
        var area = screen.WorkingArea.Intersect(bounds);
        if (area.Width <= 0 || area.Height <= 0) area = bounds;
        double fit = Math.Min(area.Width / (double)bitmap.PixelSize.Width, area.Height / (double)bitmap.PixelSize.Height);
        ResizeTo(Math.Min(1, fit * .72 / screen.Scaling));
        int dx = Math.Max(0, (int)(area.Width - Width * screen.Scaling));
        int dy = Math.Max(0, (int)(area.Height - Height * screen.Scaling));
        Position = new PixelPoint(area.X + Math.Min(dx, dx/2 + 24*(index % 6)),
                                  area.Y + Math.Min(dy, dy/2 + 24*(index % 6)));
    }

    private static bool Reachable(PixelRect area, PixelPoint point) =>
        area.Contains(point) && area.Right - point.X >= 24 && area.Bottom - point.Y >= 24;

    private bool Reachable(PixelPoint position) =>
        Screens.All.Any(s => Reachable(s.WorkingArea.Intersect(s.Bounds), position));

    internal void CheckMonitors(PixelRect[] monitors, int index)
    {
        if (exiting || !IsVisible || monitors.Length == 0 || monitors.Any(a => Reachable(a, Position))) return;
        var primary = Screens.Primary?.Bounds;
        Center(index, primary is PixelRect area && monitors.Contains(area) ? area : monitors[0]);
        ScheduleSave();
    }

    internal void CheckWorkArea(int index)
    {
        if (!exiting && IsVisible && Screens.All.Count > 0 && !Reachable(Position))
            Center(index);
    }

    internal void Display(int index)
    {
        Center(index);
        if (persisted)
        {
            try
            {
                var path = FileName(".json");
                if (new FileInfo(path).Length > 4096) throw new JsonException();
                var layout = JsonSerializer.Deserialize<Layout>(File.ReadAllText(path))
                    ?? throw new JsonException();
                var point = new PixelPoint(layout.X, layout.Y);
                if (Reachable(point) && double.IsFinite(layout.Scale) && layout.Scale > 0)
                {
                    ResizeTo(layout.Scale);
                    Position = point;
                }
            }
            catch (JsonException)
            {
                report("贴图位置记录损坏，已在主屏恢复图片。");
            }
        }
        Show();
    }

    internal void Recover(int index)
    {
        bool wasPassing = !IsHitTestVisible;
        bool wayland = PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland";
        // KWin recalculates focus in place with the pin-above rule. A new
        // mapping instead asks the compositor to pick a new position.
        bool kde = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "")
            .Split(':').Contains("KDE", StringComparer.OrdinalIgnoreCase);
        bool remap = wasPassing && wayland && !kde;
        if (!IsHitTestVisible) PinInput.SetPassThrough(this, false);
        if (remap) Hide();
        IsHitTestVisible = true;
        Opacity = 1;
        WindowState = WindowState.Normal;
        if (!wayland || !wasPassing) Center(index);
        Show();
        Activate();
        Focus();
    }

    internal void PassThrough()
    {
        try { PinInput.SetPassThrough(this, true); }
        catch (Exception ex) { report(ex.Message); return; }
        IsHitTestVisible = false;
        Opacity = .8;
        // Mutter can retain pointer focus on the old mapped surface even
        // after the empty input region has been committed. Remapping forces
        // it to pick the window underneath on the next click.
        if (PinInput.IsGnomeWayland(this))
        {
            Hide();
            Show();
            try { PinInput.SetPassThrough(this, true); }
            catch (Exception error)
            {
                IsHitTestVisible = true;
                Opacity = 1;
                report(error.Message);
                return;
            }
        }
        report("已开启鼠标穿透，点击主窗口的“找回贴图”恢复。");
    }

    internal Task CopyBitmap() => PublishBitmap(this, Png());

    internal static async Task PublishBitmap(Window sender, byte[] bytes)
    {
        var clipboard = sender.Clipboard ?? throw new IOException("无法连接剪贴板。");
        if (PinInput.IsGnomeWayland(sender))
        {
            await GnomeClipboard.Publish("image/png", bytes);
            return;
        }
        if (sender.PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland")
        {
            // A clipboard manager may read the image before the paste target
            // connects. Serve immutable encoded bytes for every request.
            var item = new DataTransferItem();
            item.Set(DataFormat.Bitmap, () =>
            {
                using var input = new MemoryStream(bytes, writable: false);
                return new Bitmap(input);
            });
            var transfer = new DataTransfer();
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
            return;
        }
        using var stream = new MemoryStream(bytes);
        await clipboard.SetBitmapAsync(new Bitmap(stream));
    }

    private async void Copy()
    {
        try { await CopyBitmap(); report("已复制贴图。"); }
        catch (Exception error) { report(error.Message); }
    }

    private byte[] Png()
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    private void ScheduleSave()
    {
        if (!persisted || !IsVisible || exiting) return;
        debounce.Stop();
        debounce.Start();
    }

    private void Write(string extension, byte[] data)
    {
        Directory.CreateDirectory(Store);
        var temp = FileName("." + Guid.NewGuid().ToString("N") + ".tmp");
        try { File.WriteAllBytes(temp, data); File.Move(temp, FileName(extension), true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private void SaveLayout()
    {
        if (!persisted) return;
        try { Write(".json", JsonSerializer.SerializeToUtf8Bytes(new Layout(Position.X, Position.Y, zoom))); }
        catch (Exception ex) { report("保存贴图位置失败。" + ex.Message); }
    }

    internal void TogglePersistence()
    {
        if (persisted) { Forget(); return; }
        try
        {
            Write(".png", Png());
            Write(".json", JsonSerializer.SerializeToUtf8Bytes(new Layout(Position.X, Position.Y, zoom)));
            persisted = true;
            UpdateMenu();
            report("已保留贴图，关闭这张贴图时会删除记录。");
        }
        catch (Exception ex) { Forget(); report("保存贴图失败。" + ex.Message); }
    }

    private void Forget()
    {
        debounce.Stop();
        try
        {
            File.Delete(FileName(".png"));
            File.Delete(FileName(".json"));
            persisted = false;
            UpdateMenu();
        }
        catch (Exception ex) { report("清除贴图记录失败。" + ex.Message); }
    }

    internal void ExitSession(bool save = true)
    {
        exiting = true;
        if (save) SaveLayout();
        Close();
    }

    internal static Bitmap ReadSnapshot(string path)
    {
        using var source = DesktopCapture.ReadImage(path);
        using var png = source.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var stream = png.AsStream();
        return new Bitmap(stream);
    }

    internal PixelSize SnapshotSize => bitmap.PixelSize;

    internal static void Restore(Action<PinWindow> add, Action<string> report)
    {
        if (!Directory.Exists(Store)) return;
        foreach (var path in Directory.GetFiles(Store, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var key)) continue;
            try
            {
                var png = Path.ChangeExtension(path, ".png");
                add(new PinWindow(ReadSnapshot(png), report, key));
            }
            catch (Exception ex) { report("跳过无法恢复的贴图。" + ex.Message); }
        }
    }
}

public partial class SaveWindow
{
    private readonly List<PinWindow> pins = new();
    private DispatcherTimer? pinMonitorCheck;
    private PixelRect[] lastMonitors = [];

    private void PinScreensChanged(object? sender, EventArgs args)
    {
        lastMonitors = [];
        for (int i = 0; i < pins.Count; i++) pins[i].CheckWorkArea(i);
    }

    private void CheckPinMonitors(object? sender, EventArgs args)
    {
        // RandR logical monitor removal can leave the framebuffer unchanged
        // without a screen event. One timer serves all pins on X11 only.
        if (closed || pins.Count == 0 || Screens.All.Count == 0) return;
        PixelRect[] monitors;
        try { monitors = DesktopCapture.Displays(Screens, queryPointer: false).Areas; }
        catch (IOException) { return; }
        if (monitors.SequenceEqual(lastMonitors)) return;
        lastMonitors = monitors;
        for (int i = 0; i < pins.Count; i++) pins[i].CheckMonitors(monitors,i);
    }

    private void AddPin(PinWindow pin)
    {
        try { pin.Display(pins.Count); }
        catch { pin.ExitSession(false); throw; }
        pins.Add(pin);
        if (pins.Count == 1) Screens.Changed += PinScreensChanged;
        RecoverPins.IsVisible = true;
        if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
        {
            lastMonitors = [];
            if (pinMonitorCheck == null)
            {
                pinMonitorCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                pinMonitorCheck.Tick += CheckPinMonitors;
            }
            pinMonitorCheck.Start();
        }
        pin.Closed += (_, _) => {
            pins.Remove(pin);
            RecoverPins.IsVisible = pins.Count != 0;
            if (pins.Count == 0)
            {
                Screens.Changed -= PinScreensChanged;
                pinMonitorCheck?.Stop();
            }
        };
    }

    private async void PastePins(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try { await PasteFromClipboard(); }
        catch (Exception error) { Report(error.Message); }
    }

    private async Task PasteFromClipboard(string? testDirectory = null)
    {
        var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
        var items = (await clipboard.TryGetFilesAsync())?.ToArray();
        if (items is { Length: > 0 })
        {
            int added = 0;
            foreach (var item in items)
            {
                using (item)
                {
                    if (item is not IStorageFile || item.TryGetLocalPath() is not string path) continue;
                    if (testDirectory != null && Path.GetDirectoryName(path) != testDirectory)
                        throw new IOException("Unexpected clipboard file location");
                    if (Path.GetExtension(path).ToLowerInvariant() is not
                        (".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif")) continue;
                    try
                    {
                        var snapshot = await Task.Run(() => PinWindow.ReadSnapshot(path));
                        if (closed) { snapshot.Dispose(); return; }
                        AddPin(new PinWindow(snapshot, Report));
                        added++;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            Report(added == 0 ? "没有可读取的图片文件。" : $"已贴出 {added} 张图片，跳过 {items.Length-added} 项。");
            return;
        }
        if (testDirectory != null) throw new IOException("Clipboard did not contain files");
        var image = await clipboard.TryGetBitmapAsync();
        if (image == null) { Report("请先复制图片或图片文件。"); return; }
        if (closed) { image.Dispose(); return; }
        AddPin(new PinWindow(image, Report));
        Report("已贴出剪贴板图片。");
    }

    private void PinCurrent(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (preview == null || !Save.IsEnabled) { Report("请先打开图片或截图。"); return; }
        try
        {
            using var stream = new MemoryStream();
            preview.Save(stream, new PngBitmapEncoderOptions());
            stream.Position = 0;
            AddPin(new PinWindow(new Bitmap(stream), Report));
            Report("拖动移动 · 滚轮缩放 · 右键查看贴图操作");
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private void RestoreInteraction(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try { for (int i = 0; i < pins.Count; i++) pins[i].Recover(i); }
        catch (Exception ex) { Report(ex.Message); return; }
        Report("已找回贴图并恢复鼠标操作。");
    }

    internal void RestorePins() => PinWindow.Restore(AddPin, Report);
}
