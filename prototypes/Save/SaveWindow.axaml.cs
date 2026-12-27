using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using SkiaSharp;
using System.Diagnostics;

namespace FlyPin.Desktop;

public partial class SaveWindow : Window
{
    private static readonly string[] Extensions = [".png", ".jpg", ".pdf"];
    private readonly ImageSaveHistory history = ImageSaveHistory.Load();
    private SKBitmap? source;
    private Bitmap? preview;
    private int rotation;
    private bool? scrollAxis;
    private bool adjusting;

    internal static void ConfigureEditor(TextBox field)
    {
        // With a selection, End can collapse to its start before an IME commit.
        field.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) =>
        {
            if (field.AcceptsReturn || e.Key != Avalonia.Input.Key.End || e.KeyModifiers != Avalonia.Input.KeyModifiers.None ||
                field.SelectionStart == field.SelectionEnd) return;
            int end = field.Text?.Length ?? 0;
            field.SelectionStart = field.SelectionEnd = field.CaretIndex = end;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        var menu = new ContextMenu();
        MenuItem Add(string label, Action execute)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => execute();
            menu.Items.Add(item);
            return item;
        }
        var undo = Add("撤销", field.Undo);
        var redo = Add("重做", field.Redo);
        menu.Items.Add(new Separator());
        var cut = Add("剪切", field.Cut);
        var copy = Add("复制", field.Copy);
        var paste = Add("粘贴", field.Paste);
        var delete = Add("删除", () => field.SelectedText = "");
        menu.Items.Add(new Separator());
        var select = Add("全选", field.SelectAll);
        menu.Opening += (_, _) =>
        {
            undo.IsEnabled = field.CanUndo;
            redo.IsEnabled = field.CanRedo;
            cut.IsEnabled = delete.IsEnabled = field.CanCut;
            copy.IsEnabled = field.CanCopy;
            paste.IsEnabled = field.CanPaste;
            select.IsEnabled = !string.IsNullOrEmpty(field.Text);
        };
        field.ContextMenu = menu;
    }

    public SaveWindow()
    {
        InitializeComponent();
        ConfigureEditor(Folder);
        ConfigureEditor(Stem);
        Record.IsVisible = RecordingToolbar.Available;
        if (DesktopCapture.UsesPortal)
        {
            Record.Content = "窗口录屏";
            ToolTip.SetTip(Record, "选择共享窗口后框选录制区域，默认不录声音和摄像头  Ctrl+Shift+R");
        }
        Recover.IsVisible = RecordingRecovery.Available;
        RecordActions.IsVisible = Record.IsVisible || Recover.IsVisible;
        if (!DesktopCapture.UsesPortal && (Screens.Primary ?? Screens.All.FirstOrDefault()) is { } primary)
        {
            var available = primary.WorkingArea.Intersect(primary.Bounds);
            double factor = OperatingSystem.IsMacOS() ? 1 : primary.Scaling;
            if (available.Width > 0 && available.Height > 0)
            {
                Width = Math.Clamp(available.Width / factor - 16, MinWidth, Width);
                Height = Math.Clamp(available.Height / factor - 48, MinHeight, Height);
            }
        }
        SizeChanged += (_, e) => {
            bool wrap = e.NewSize.Width < (Record.IsVisible && Recover.IsVisible ? 1002 : 896);
            Grid.SetRow(RecordActions, wrap ? 0 : 1);
            Grid.SetColumnSpan(RecordActions, wrap ? 2 : 1);
            RecordActions.Margin = wrap ? new Thickness(0,0,0,8) : new Thickness(0,0,8,0);
        };
        var lastFolder = ResolvePlace(history.LastFolder);
        Folder.Text = Path.IsPathFullyQualified(lastFolder) ? lastFolder :
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        Format.ItemsSource = new[] { "PNG", "JPEG", "PDF" };
        Format.SelectedIndex = Math.Max(0, Array.IndexOf(Extensions, history.LastFormat));
        RefreshPlaces();
        Folder.TextChanged += (_, _) =>
        {
            ToolTip.SetTip(Folder, Folder.Text);
            if (!FolderComparer.Equals(missingPlace, CurrentFolder)) ClearMissingPlace();
            UpdateFavorite();
        };
        if (Path.IsPathFullyQualified(lastFolder) && !Directory.Exists(lastFolder))
            ShowMissingPlace();
        Format.SelectionChanged += (_, _) => UpdatePreview();
        PixelsWide.ValueChanged += (_, _) => SizeChangedByUser(true);
        PixelsHigh.ValueChanged += (_, _) => SizeChangedByUser(false);
        CopyCommand.IsVisible = WindowSharing.IsVisible = DesktopCapture.UsesPortal;
        Closing += (_, _) => {
            questions?.Close();
            shortcut?.Dispose();
            shortcut = null;
            foreach (var pin in pins.ToArray()) pin.ExitSession();
        };
        KeyDown += (_, e) => {
            if (e.Key == Avalonia.Input.Key.D2 && e.KeyModifiers == Avalonia.Input.KeyModifiers.Control)
            {
                e.Handled = true;
                PinCurrent(this, e);
                return;
            }
            if (e.Key != Avalonia.Input.Key.F1) return;
            e.Handled = true;
            CaptureScreen(this, e);
        };
        Closed += (_, _) => { closed = true; preview?.Dispose(); source?.Dispose(); };
    }

    internal void Report(string message)
    {
        Message.Foreground = Avalonia.Media.Brush.Parse(message.StartsWith("已保存") ? "#007563" : "#8E3927");
        Message.Text = message;
    }

    private async void ChooseImage(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = "打开图片", FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.png","*.jpg","*.jpeg","*.webp","*.bmp"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path) LoadImage(path);
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private async void ChooseFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
                Title = "选择保存目录"
            });
            using var selected = folders.FirstOrDefault();
            if (selected?.TryGetLocalPath() is string path) Folder.Text = path;
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private static readonly StringComparer FolderComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private string CurrentFolder => Path.TrimEndingDirectorySeparator((Folder.Text ?? "").Trim());

    // Older portable profiles store paths relative to the executable, sometimes
    // using Windows separators. Resolve env/data against the active profile only.
    private static string ResolvePlace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (Path.IsPathFullyQualified(value)) return Path.TrimEndingDirectorySeparator(value);
        var parts = value.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "env" || parts[1] != "data" ||
            value.StartsWith('/') || value.StartsWith('\\') ||
            parts.Any(part => part is "." or ".." || part.Contains(':'))) return value;
        return parts.Skip(2).Aggregate(Portable.Data, (folder, segment) => Path.Combine(folder, segment));
    }

    private static string StoredPlace(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(folder);
        var root = Path.TrimEndingDirectorySeparator(Portable.Data);
        if (FolderComparer.Equals(path, root)) return "env/data";
        if (path.Length <= root.Length || !FolderComparer.Equals(path[..root.Length], root) ||
            !Path.EndsInDirectorySeparator(path[..(root.Length + 1)])) return folder;
        string relative = "env/data/" + path[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        // Keep native paths with literal backslashes, colons or ambiguous components intact.
        return FolderComparer.Equals(ResolvePlace(relative), path) ? relative : folder;
    }

    private static bool SameFolder(string? path, string current) =>
        !string.IsNullOrWhiteSpace(path) && FolderComparer.Equals(ResolvePlace(path), current);

    private void UpdateFavorite() =>
        Favorite.Content = history.Favorites.Any(path => SameFolder(path, CurrentFolder)) ? "取消收藏" : "收藏";

    private void RefreshPlaces()
    {
        var entries = new List<ComboBoxItem>();
        var seen = new HashSet<string>(FolderComparer);
        foreach (var stored in history.Favorites.Concat(history.Recent).Append(history.LastFolder))
        {
            var path = ResolvePlace(stored);
            if (path.Length == 0 || !seen.Add(path)) continue;
            var label = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var category = history.Favorites.Contains(stored, FolderComparer) ? "收藏" : "最近";
            var item = new ComboBoxItem { Content = $"{category} · {(label.Length == 0 ? path : label)}", Tag = path };
            ToolTip.SetTip(item, path);
            entries.Add(item);
        }
        Recent.ItemsSource = entries;
        UpdateFavorite();
    }

    private void ToggleFavorite(object? sender, RoutedEventArgs e)
    {
        var path = CurrentFolder;
        bool removed = history.Favorites.Any(p => SameFolder(p, path));
        if (!removed && (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)))
        {
            Report("请先选择可用的完整目录。");
            return;
        }
        try
        {
            history.Update(next => {
                next.Favorites.RemoveAll(p => SameFolder(p, path));
                if (!removed) next.Favorites.Insert(0, StoredPlace(path));
            });
        }
        catch (Exception ex)
        {
            Report("收藏更新失败。" + ex.Message);
            return;
        }
        RefreshPlaces();
        if (!HasPlace(path)) ClearMissingPlace();
        Report(removed ? "已取消收藏" : "已收藏当前目录");
    }

    private void UseDesktop(object? sender, RoutedEventArgs e)
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Directory.Exists(path)) Folder.Text = path;
        else Report("未找到桌面目录，请点击更改选择保存路径。");
    }

    private void SelectRecent(object? sender, SelectionChangedEventArgs e)
    {
        if (Recent.SelectedItem is not ComboBoxItem { Tag: string path }) return;
        Folder.Text = path;
        Recent.SelectedIndex = -1;
        ClearMissingPlace();
        if (Path.IsPathFullyQualified(path) && Directory.Exists(path)) { Report(""); return; }
        ShowMissingPlace();
    }

    private bool canReactivate;
    internal Action? PauseSharedScreen { get; set; }

    internal void ListenForActivation(DesktopActivation channel)
    {
        channel.Listen(capture => Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (PauseSharedScreen is { } pause) pause();
            else ActivateEditor(capture);
        }));
        canReactivate = true;
        if (DesktopCapture.UsesPortal)
        {
            Record.Content = "屏幕录制";
            ToolTip.SetTip(Record, "选择窗口或显示器。拖选区域或按 Enter 录制全部，默认不录声音和摄像头。");
        }
    }

    internal Action? CaptureDialog { get; set; }
    private bool capturing, closed;

    private async void CopyCaptureCommand(object? sender, RoutedEventArgs e)
    {
        try
        {
            var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
            var command = Environment.ProcessPath ?? throw new IOException("无法读取程序路径。");
            static string Quote(string path) => "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("$", "\\$").Replace("`", "\\`") + "\"";
            string launch = Quote(command);
            if (Path.GetFileNameWithoutExtension(command) == "dotnet")
                launch += " " + Quote(typeof(Program).Assembly.Location);
            await clipboard.SetTextAsync(launch + " --capture");
            Report("已复制截图命令，请粘贴到系统自定义快捷键设置。");
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private QuestionWindow? questions;
    internal SKBitmap? ChatSource => source;

    private void AskImage(object? sender, RoutedEventArgs e)
    {
        if (questions == null)
        {
            questions = new QuestionWindow(this);
            questions.Closed += (_, _) => questions = null;
            questions.Show();
        }
        if (questions.WindowState == WindowState.Minimized) questions.WindowState = WindowState.Normal;
        questions.Activate();
    }

    private void CaptureScreen(object? sender, RoutedEventArgs e) => ActivateEditor(true);

    private async void RecordRegion(object? sender, RoutedEventArgs e)
    {
        if (!RecordingToolbar.Available || capturing || closed) return;
        try { await Capture(record: true); }
        catch (OperationCanceledException) { Report("录屏选区已取消。"); }
        catch (Exception ex) { Report(ex.Message); }
    }

    private void ScrollVertical(object? sender, RoutedEventArgs e) => ActivateEditor(true, false);
    private void ScrollHorizontal(object? sender, RoutedEventArgs e) => ActivateEditor(true, true);

    internal async void ActivateEditor(bool capture, bool? horizontal = null)
    {
        if (closed) return;
        if (capture && horizontal == null && CaptureDialog is { } snapshot)
        {
            snapshot();
            return;
        }
        if (capturing) return;
        if (capture && horizontal == null && questions is { IsActive: true })
        {
            questions.CaptureNext();
            return;
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!capture) { Show(); Activate(); return; }
        try { await Capture(horizontal: horizontal); }
        catch (OperationCanceledException) { Report("截图已超时，请重试。"); }
        catch (Exception ex) { Report(ex.Message); }
    }

    internal async Task Capture(PixelRect? fixture = null, Func<PixelSize, PixelRect?>? select = null,
        TimeSpan? limit = null, bool? horizontal = null, bool record = false, Action<SKBitmap>? attachment = null)
    {
        if (capturing || closed) return;
        capturing = true;
        try
        {
            var (displays, current) = DesktopCapture.Displays(Screens);
            bool multiple = displays.Length > 1 && fixture == null && select == null;
            bool allowCombined = multiple && !OperatingSystem.IsMacOS() && !record && horizontal == null;
            bool combined = false;
            if (IsVisible) Hide();
            while (!closed)
            {
                await Task.Delay(400);
                if (closed) return;
                var display = displays[current];
                var area = fixture ?? (combined ? DesktopCapture.Combined(displays) : display);
                using var timeout = new CancellationTokenSource(limit ?? TimeSpan.FromSeconds(90));
                bool automatic = DesktopCapture.UsesPortal && (record || (horizontal.HasValue && WindowSharing.IsChecked == true));
                await using var cast = automatic ? await WindowCast.Open(timeout.Token, allowMonitor: record && canReactivate) : null;
                if (automatic && cast == null) { Report("已取消窗口共享。"); return; }
                using var frame = cast == null ? await DesktopCapture.Grab(area, fixture.HasValue, timeout.Token)
                    : await cast.Read(true, timeout.Token);
                if (frame == null || closed) return;
                int? change = null;
                var region = select == null ? await RegionPicker.Select(frame, display,
                    multiple && cast == null ? step => change = step : null, allowCombined, combined, cast?.Revoked ?? default)
                    : select(new PixelSize(frame.Width, frame.Height));
                if (cast?.Revoked.IsCancellationRequested == true) throw new IOException("窗口共享已结束。");
                if ((change != null || region != null) && !DesktopCapture.UsesPortal &&
                    !DesktopCapture.Displays(Screens).Areas.SequenceEqual(displays))
                    throw new IOException("显示器布局已变化，请重新截图。");
                if (change is int step)
                {
                    if (step == 0) combined = !combined;
                    else
                    {
                        current = (current + step + displays.Length) % displays.Length;
                        combined = false;
                    }
                    continue;
                }
                if (region is PixelRect r && !closed)
                {
                    if (attachment == null) await UseSelection(frame, area, r, horizontal, record, cast);
                    else
                    {
                        using var part = new SKBitmap();
                        if (r.Width < 1 || r.Height < 1 || !frame.ExtractSubset(part, new SKRectI(r.X, r.Y, r.Right, r.Bottom)))
                            throw new IOException("选区无效。");
                        attachment(part);
                    }
                }
                return;
            }
        }
        finally
        {
            capturing = false;
            if (!closed) { Show(); Activate(); }
        }
    }

    private async Task UseSelection(SKBitmap frame, PixelRect area, PixelRect r, bool? horizontal, bool record, WindowCast? cast)
    {
        if (record)
        {
            string folder = (Folder.Text ?? "").Trim();
            if (!Directory.Exists(folder)) throw new IOException("请先选择可用的保存目录。");
            var path = await RecordingToolbar.Run(this, area, r,
                Screens.ScreenFromPoint(area.Position)?.Scaling ?? 1, folder, cast, frame);
            Report(path == null ? "已取消录屏。" : "已保存   " + Path.GetFileName(path));
            return;
        }
        using var part = new SKBitmap();
        if (r.Width < 1 || r.Height < 1 || !frame.ExtractSubset(part, new SKRectI(r.X, r.Y, r.Right, r.Bottom)))
            throw new IOException("选区无效。");
        if (horizontal is bool across)
        {
            var size = new PixelSize(frame.Width, frame.Height);
            var session = new ScrollSession(part, across);
            // ExtractSubset shares storage with the original desktop buffer.
            part.Dispose();
            frame.Dispose();
            var result = await ScrollToolbar.Run(session, area, r, size,
                Screens.ScreenFromPoint(area.Position)?.Scaling ?? 1, across, cast);
            if (result == null) return;
            SetSource(result, across);
        }
        else SetSource(part.Copy() ?? throw new IOException("无法复制截图。"));
        Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
    }

    internal void LoadImage(string path) => SetSource(DesktopCapture.ReadImage(path));

    private void SetSource(SKBitmap bitmap, bool? horizontal = null)
    {
        source?.Dispose();
        source = bitmap;
        scrollAxis = horizontal;
        Info.Text = $"原图   {source.Width} × {source.Height} px";
        Hint.IsVisible = false;
        rotation = 0;
        SetSize(source.Width, source.Height);
    }

    private int OriginalWidth => rotation % 2 == 0 ? source!.Width : source!.Height;
    private int OriginalHeight => rotation % 2 == 0 ? source!.Height : source!.Width;

    private static void CheckSize(int width, int height)
    {
        if (width < 1 || height < 1 || Math.Max(width, height) > 32768 || (long)width * height > 32000000)
            throw new ArgumentException("请将尺寸控制在 3200 万像素以内，单边不超过 32768 像素。");
    }

    private void SizeChangedByUser(bool byWidth)
    {
        if (adjusting || source == null) return;
        if (Locked.IsChecked == true && PixelsWide.Value.HasValue && PixelsHigh.Value.HasValue)
        {
            int w = (int)PixelsWide.Value, h = (int)PixelsHigh.Value;
            if (byWidth) h = Math.Max(1, (int)Math.Round(w * (double)OriginalHeight / OriginalWidth));
            else w = Math.Max(1, (int)Math.Round(h * (double)OriginalWidth / OriginalHeight));
            if (Math.Max(w,h) > 32768) { Save.IsEnabled = false; Report("等比尺寸超出范围"); return; }
            SetSize(w, h);
        }
        else UpdatePreview();
    }

    private void SetSize(int w, int h)
    {
        adjusting = true;
        try { PixelsWide.Value = w; PixelsHigh.Value = h; }
        finally { adjusting = false; }
        UpdatePreview();
    }

    private void HalfSize(object? sender, RoutedEventArgs e)
    {
        if (source != null) SetSize(Math.Max(1, OriginalWidth/2), Math.Max(1, OriginalHeight/2));
    }

    private void ResetSize(object? sender, RoutedEventArgs e)
    {
        if (source == null) return;
        rotation = 0;
        SetSize(OriginalWidth, OriginalHeight);
    }

    private void Rotate(object? sender, RoutedEventArgs e)
    {
        if (source == null) return;
        rotation = (rotation + 1) % 4;
        SetSize((int)(PixelsHigh.Value ?? OriginalWidth), (int)(PixelsWide.Value ?? OriginalHeight));
    }

    private byte[]? encoded;

    private void UpdatePreview()
    {
        Save.IsEnabled = false;
        encoded = null;
        Estimate.Text = "";
        if (source == null || PixelsWide.Value == null || PixelsHigh.Value == null) return;
        try
        {
            int width = (int)PixelsWide.Value, height = (int)PixelsHigh.Value;
            CheckSize(width, height);
            bool jpeg = Format.SelectedIndex == 1, pdf = Format.SelectedIndex == 2;
            using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(jpeg || pdf ? SKColors.White : SKColors.Transparent);
            canvas.Translate(width/2f, height/2f);
            canvas.RotateDegrees(rotation * 90);
            float w = (rotation % 2 == 0 ? width : height) / 2f;
            float h = (rotation % 2 == 0 ? height : width) / 2f;
            using var original = SKImage.FromBitmap(source);
            var sampling = width == OriginalWidth && height == OriginalHeight
                ? new SKSamplingOptions(SKFilterMode.Nearest)
                : new SKSamplingOptions(SKCubicResampler.Mitchell);
            canvas.DrawImage(original, new SKRect(-w, -h, w, h), sampling);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 92);
            var bytes = data.ToArray();
            using var stream = new MemoryStream(bytes);
            var next = new Bitmap(stream);
            Preview.Source = next;
            preview?.Dispose();
            preview = next;
            bool across = scrollAxis.HasValue ? scrollAxis.Value ^ (rotation % 2 != 0) : width > height;
            encoded = pdf ? ImagePages.Encode(bitmap, across) : bytes;
            int pages = ((across ? width : height) + ImagePages.Span - 1) / ImagePages.Span;
            string label = pdf ? $"PDF · {pages} 页" : "输出";
            Estimate.Text = $"{label}   {width} × {height} px     {encoded.Length / 1024.0:F1} KB";
            Report(missingPlace == null ? "" : MissingNotice);
            Save.IsEnabled = true;
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private string WriteImage()
    {
        if (!Save.IsEnabled || encoded == null) throw new InvalidOperationException("请先检查图片尺寸。");
        var folder = (Folder.Text ?? "").Trim();
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            if (Path.IsPathFullyQualified(folder) && HasPlace(CurrentFolder))
            {
                ShowMissingPlace();
                throw new IOException(MissingNotice);
            }
            throw new IOException("请选择可用的完整目录。");
        }
        string name = (Stem.Text ?? "").Trim();
        var extension = Extensions[Format.SelectedIndex];
        // Strip only a known suffix. Path helpers can discard a directory before validation.
        var suffix = Extensions.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        if (suffix != null) name = name[..^suffix.Length];
        if (string.IsNullOrWhiteSpace(name)) throw new IOException("请填写文件名。");
        // Keep exported files usable when the folder is copied to a Windows machine.
        if (name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c)) ||
            System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new IOException("文件名无效，请避开系统保留名称、路径和特殊字符。");
        string path = Path.Combine(folder, name + extension);
        if (File.Exists(path)) throw new IOException("同名文件已存在，请修改文件名。");
        string temp = Path.Combine(folder, $".flypin-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, encoded);
            File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        ClearMissingPlace();
        try
        {
            var current = CurrentFolder;
            history.Remember(StoredPlace(folder), extension, p => SameFolder(p, current));
            RefreshPlaces();
            Report("已保存   " + Path.GetFileName(path));
        }
        catch (Exception) { Report("图片已保存，目录记录写入失败。"); }
        return path;
    }

    private void SaveImage(object? sender, RoutedEventArgs e)
    {
        try { WriteImage(); }
        catch (Exception ex) { Report(ex.Message); }
    }

    internal async Task VerifyPortalRecovery(bool realPortal)
    {
        if (!DesktopCapture.UsesPortal || !CopyCommand.IsVisible || GlobalF1.IsVisible)
            throw new IOException("Expected portal shortcut UI");
        Rotate(null, new RoutedEventArgs());
        var previous = encoded;
        var name = Stem.Text;
        void AssertRestored()
        {
            if (closed || capturing || !IsVisible || previous == null || encoded != previous ||
                rotation != 1 || Stem.Text != name || !Save.IsEnabled)
                throw new IOException("Portal request lost editor state");
        }
        if (realPortal)
        {
            try
            {
                await Capture(select: _ => null, limit: TimeSpan.FromSeconds(3));
                Console.WriteLine("Portal returned before client timeout");
            }
            catch (OperationCanceledException) { Console.WriteLine("Portal timed out in editor"); }
            AssertRestored();
            Console.WriteLine("PASS native portal editor recovery");
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTION_PORTAL") == "1")
        {
            await VerifyQuestionPortal();
            AssertRestored();
        }
        await Capture(select: _ => throw new IOException("Declined request returned pixels"));
        AssertRestored();
        try
        {
            await Capture(select: _ => null);
            throw new InvalidOperationException("Invalid URI was accepted");
        }
        catch (IOException ex) when (ex.Message.Contains("授权")) { }
        AssertRestored();
        await Capture(select: _ => null);
        AssertRestored();
        await Capture(select: size => new PixelRect(0, 0, size.Width, size.Height));
        if (source?.Width != 48 || source.Height != 24 || rotation != 0 || !IsVisible || !Save.IsEnabled)
            throw new IOException("Retry did not replace source");
        Console.WriteLine("PASS simulated portal decline, invalid URI, cancel and retry in editor");
    }

    internal async Task VerifyCapture()
    {
        if (DesktopCapture.UsesPortal) throw new InvalidOperationException("Use a dedicated portal test session");
        var union = DesktopCapture.Combined([new PixelRect(-1920,-180,1920,1080),new PixelRect(0,0,2560,1440)]);
        if (union != new PixelRect(-1920,-180,4480,1620)) throw new IOException("Incorrect virtual desktop");
        foreach (var scale in new[]{1.25,1.5,2})
        {
            var rect = new Rect(12,20,1920/scale,1080/scale);
            var crop = RegionPicker.ToPixels(rect,new PixelSize(1920,1080),
                new Point(rect.X+1500/scale,rect.Y+840/scale),new Point(rect.X+120/scale,rect.Y+96/scale));
            if (crop != new PixelRect(120,96,1380,744)) throw new IOException("Scaled crop changed");
        }
        var grid = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("*,*") };
        var colors = new[] { Avalonia.Media.Brushes.Red, Avalonia.Media.Brushes.Lime,
                             Avalonia.Media.Brushes.Blue, Avalonia.Media.Brushes.Yellow };
        for (int i = 0; i < colors.Length; i++)
        {
            var tile = new Border { Background = colors[i] };
            Grid.SetColumn(tile, i % 2);
            Grid.SetRow(tile, i / 2);
            grid.Children.Add(tile);
        }
        var fixture = new Window { Width = 320, Height = 160, Content = grid, Topmost = true,
            WindowDecorations = WindowDecorations.None, Position = new PixelPoint(120,120) };
        fixture.Show();
        try
        {
            await Task.Delay(650);
            var a = grid.PointToScreen(new Point(0,0));
            var b = grid.PointToScreen(new Point(320,160));
            var rect = new PixelRect(a, new PixelSize(b.X-a.X, b.Y-a.Y));
            if (Environment.GetEnvironmentVariable("FLYPIN_TEST_NATIVE_F1") == "1" &&
                (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
                await ShortcutChecks.VerifyPointer(rect);
            var before = encoded;
            await Capture(rect, _ => null);
            if (!IsVisible || before == null || before != encoded) throw new Exception("Cancel changed image");
            await Capture(rect, size => {
                var content = new Rect(10, 20, 400, 200);
                if (RegionPicker.ToPixels(content, size, new Point(-5,-5), new Point(500,500)).Size != size)
                    throw new Exception("Clamping failed");
                return RegionPicker.ToPixels(content, size, new Point(310,170), new Point(110,70));
            });
            if (!IsVisible || before == encoded) throw new Exception("Image missing");
            var img = source!;
            Format.SelectedIndex = 0;
            using var unscaled = SKBitmap.Decode(encoded!) ?? throw new IOException("Missing original PNG");
            var samples = new[] { SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.Yellow };
            for (int i = 0; i < 4; i++)
            {
                var c = unscaled.GetPixel(img.Width * (1 + 2*(i%2))/4, img.Height * (1 + 2*(i/2))/4);
                var v = samples[i];
                if (c.Alpha != 255 || Math.Abs(c.Red-v.Red)+Math.Abs(c.Green-v.Green)+Math.Abs(c.Blue-v.Blue) > 110)
                    throw new IOException($"Unexpected captured color {i} {c} at {rect}");
            }
        }
        finally { fixture.Close(); }
    }

    internal void Verify(string output, long opened)
    {
        var folder = Directory.CreateDirectory(Path.Combine(output, "导出 目录")).FullName;
        Folder.Text = folder;
        Stem.Text = "测试图片";
        Format.SelectedIndex = 0;
        int expectedWidth = OriginalHeight / 2, expectedHeight = OriginalWidth / 2;
        HalfSize(null, new RoutedEventArgs());
        Rotate(null, new RoutedEventArgs());
        foreach (var invalid in new[] { "Nul.png", "CON .文档", "LPT1", "COM²", "a:b", "a?b",
                                         "a/b.jpg", @"a\b.png", "x..png", "x .pdf", ".PNG", "a\u0001b" })
        {
            Stem.Text = invalid;
            try { WriteImage(); throw new Exception($"Accepted invalid name {invalid}"); }
            catch (IOException e) when (e.Message.StartsWith("文件名无效") || e.Message == "请填写文件名。") { }
        }
        if (Directory.EnumerateFileSystemEntries(folder).Any()) throw new Exception("Invalid name wrote a file");
        Stem.Text = "测试图片.PNG";
        var path = WriteImage();
        if (Path.GetFileName(path) != "测试图片.png") throw new Exception("Incorrect suffix");
        using var png = SKBitmap.Decode(path);
        if (png.Width != expectedWidth || png.Height != expectedHeight)
            throw new IOException("Incorrect transformed dimensions");
        try { WriteImage(); throw new Exception("Collision not rejected"); }
        catch (IOException e) when (e.Message.Contains("同名")) { }
        if (!File.ReadAllBytes(path).SequenceEqual(encoded!)) throw new Exception("Existing file changed");
        Format.SelectedIndex = 1;
        using var jpeg = SKBitmap.Decode(WriteImage());
        if (jpeg.Width != png.Width || jpeg.Height != png.Height) throw new IOException("JPEG size");
        var restored = ImageSaveHistory.Load();
        if (restored.LastFolder != folder || restored.LastFormat != ".jpg" || restored.Recent.Count != 1)
            throw new Exception("Save history did not persist");
        var bookmark = Directory.CreateDirectory(Path.Combine(output, "临时收藏")).FullName;
        Folder.Text = bookmark + Path.DirectorySeparatorChar;
        ToggleFavorite(null, new RoutedEventArgs());
        var added = ImageSaveHistory.Load();
        if (!added.Favorites.SequenceEqual([bookmark]) || added.LastFolder != folder ||
            added.LastFormat != ".jpg" || !added.Recent.SequenceEqual([folder]))
            throw new Exception("Favorite changed export history");
        Folder.Text = folder;
        Recent.SelectedIndex = 0;
        if (Folder.Text != bookmark) throw new Exception("Cannot recall favorite");
        Directory.Delete(bookmark);
        ToggleFavorite(null, new RoutedEventArgs());
        ToggleFavorite(null, new RoutedEventArgs());
        if (ImageSaveHistory.Load().Favorites.Count != 0) throw new Exception("Missing favorite was retained");
        Recent.SelectedIndex = 0;
        if (Folder.Text != folder) throw new Exception("Cannot recall last folder");
        Console.WriteLine("PASS favorite, history and offline path removal");
        using var shot = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height));
        shot.Render(this);
        shot.Save(Path.Combine(output, "window.png"), new PngBitmapEncoderOptions());
        using var process = Process.GetCurrentProcess();
        File.WriteAllText(Path.Combine(output, "result.txt"),
            $"PASS {png.Width}x{png.Height} PNG JPEG history collision opened_ms={opened} peak_bytes={process.PeakWorkingSet64}");
    }
}
