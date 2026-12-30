using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SkiaSharp;
using Tmds.DBus.Protocol;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool quickBusy;
    private string? quickLocation;
#if CLASSIC_NATIVE
    private Action<System.Diagnostics.ProcessStartInfo>? testQuickRevealRequest;
#endif

    private void LocateQuick(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (quickLocation is not string path || !e.GetCurrentPoint(Message).Properties.IsLeftButtonPressed) return;
        RevealQuickFile(path);
    }

    // Opening the folder alone loses the saved item among similarly named captures.
    private static MessageBuffer FileSelection(DBusConnection bus, string path)
    {
        const string name = "org.freedesktop.FileManager1";
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(name,"/org/freedesktop/FileManager1",name,"ShowItems","ass");
        writer.WriteArray(new[] { new Uri(path).AbsoluteUri });
        writer.WriteString("");
        return writer.CreateMessage();
    }

    private static async Task<bool> SelectLinuxFile(string path)
    {
        if (DBusAddress.Session is not { } address) return false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var bus = new DBusConnection(address);
            await bus.ConnectAsync().AsTask().WaitAsync(timeout.Token);
            await bus.CallMethodAsync(FileSelection(bus, path)).WaitAsync(timeout.Token);
            return true;
        }
        catch (Exception) { return false; } // desktops without FileManager1 still allow xdg-open
    }

    private async void RevealQuickFile(string path)
    {
        try
        {
            if (!File.Exists(path)) throw new IOException("文件已移动或删除。");
#if CLASSIC_NATIVE
            if (testRevealFile != null) { testRevealFile(path); return; }
#endif
            var info = new System.Diagnostics.ProcessStartInfo { UseShellExecute = false };
            if (OperatingSystem.IsWindows())
            {
                info.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                // Keep the file attached to /select, as in Tray.cs. Explorer's
                // parser must see one switch even for spaces and commas.
                info.Arguments = "/select,\"" + path + "\"";
            }
            else if (OperatingSystem.IsMacOS())
            {
                info.FileName = "/usr/bin/open";
                info.ArgumentList.Add("-R");
                info.ArgumentList.Add(path);
            }
            else
            {
                if (await SelectLinuxFile(path) || closed) return;
                info.FileName = "xdg-open";
                info.ArgumentList.Add(Path.GetDirectoryName(path)!);
            }
#if CLASSIC_NATIVE
            if (testQuickRevealRequest != null) { testQuickRevealRequest(info); return; }
#endif
            if (OperatingSystem.IsWindows())
            {
                bool native = await Task.Run(() => WindowsQuickReveal.TrySelect(path));
                if (closed) return;
                if (!native)
                {
                    if (!File.Exists(path)) throw new IOException("文件已移动或删除。");
                    using var explorer = System.Diagnostics.Process.Start(info);
                }
                await Task.Run(() => WindowsQuickReveal.CompleteSelection(path, native));
                return;
            }
            using var process = System.Diagnostics.Process.Start(info);
        }
        catch (Exception error) { Report(error.Message); }
    }
    private Window? quickNotice;
    private WindowsTrayNotice? quickBalloon;
    private long quickNoticeSerial;

    // A hidden resident window has no visible status bar. Never activate the
    // editor just to acknowledge a completed save, including from a pin.
    private void QuickSaved(string path, bool notify)
    {
        if (closed) return;
        long serial = ++quickNoticeSerial;
        // An older balloon and its queued clicks have the same tray ID.
        // Until its final callback arrives every replacement must stay inline.
        bool replacing = quickBalloon?.Pending == true;
        if (replacing) quickBalloon!.Withdraw();
        else quickBalloon = null;
        var previous = quickNotice;
        quickNotice = null;
        previous?.Close();
        Report("已保存：" + path);
        if (!notify) return;
        quickLocation = path;
        ToolTip.SetTip(Message, path);
        const string title = "截图已保存，点击定位文件";
        if (!replacing)
        {
            quickBalloon = WindowsTrayNotice.Show(tray,title,path,() =>
            {
                if (!closed && quickNoticeSerial == serial && File.Exists(path)) RevealQuickFile(path);
            });
            if (quickBalloon != null) return;
        }
        var popup = new Window
        {
            Title = title, Width = 350, Height = 88, ShowInTaskbar = false,
            CanResize = false, WindowDecorations = WindowDecorations.None, Topmost = true,
            ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual
        };
        var name = ClassicText(path);
        name.FontSize = 12;
        var heading = ClassicText(title);
        heading.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        var locate = ClassicButton(title, () => {
            // A queued click from an expired or replaced notice must not
            // reveal a different capture, or release the active notice.
            if (closed || quickNotice != popup || !popup.IsVisible) return;
            popup.Close();
            if (File.Exists(path)) RevealQuickFile(path);
        });
        locate.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        locate.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        var body = new StackPanel { Spacing = 5, Children = { heading, name } };
        locate.Content = body;
        Avalonia.Automation.AutomationProperties.SetName(locate, title);
        Avalonia.Automation.AutomationProperties.SetHelpText(locate, path);
        ToolTip.SetTip(locate, path);
        popup.Content = locate;
        void OnOwnerClosed(object? sender, EventArgs args) => popup.Close();
        IDisposable? timeout = null;
        popup.Closed += (_, _) =>
        {
            timeout?.Dispose();
            Closed -= OnOwnerClosed;
            if (quickNotice == popup) quickNotice = null;
        };
        Closed += OnOwnerClosed;
        quickNotice = popup;
        try
        {
            var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
            var scale = OperatingSystem.IsMacOS() ? 1 : screen?.Scaling ?? 1;
            if (screen != null) popup.Width = Math.Min(popup.Width,Math.Max(150,screen.WorkingArea.Width/scale-28));
            // Reserve the button's inset and measure the wrapped full path.
            // Keep a short notice compact and the entire surface clickable.
            body.MaxWidth = popup.Width-32;
            body.Measure(new Avalonia.Size(body.MaxWidth,double.PositiveInfinity));
            popup.Height = Math.Max(88,Math.Ceiling(body.DesiredSize.Height)+20);
            if (screen != null) popup.Height = Math.Min(popup.Height,Math.Max(88,screen.WorkingArea.Height/scale-28));
            if (!DesktopCapture.UsesPortal && screen != null)
            {
                var area = screen.WorkingArea;
                popup.Position = new Avalonia.PixelPoint(
                    Math.Max(area.X, area.Right - (int)Math.Ceiling((popup.Width + 14) * scale)),
                    Math.Max(area.Y, area.Bottom - (int)Math.Ceiling((popup.Height + 14) * scale)));
            }
            popup.Show();
            timeout = Avalonia.Threading.DispatcherTimer.RunOnce(popup.Close, TimeSpan.FromMilliseconds(2500));
        }
        catch
        {
            Closed -= OnOwnerClosed;
            quickNotice = null;
            if (popup.IsVisible) popup.Close();
            throw;
        }
    }

    internal static bool IsQuickSave(KeyEventArgs e) => e.Key == Key.S &&
        (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) ||
         OperatingSystem.IsMacOS() && e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift));

    private sealed record QuickOptions(string Folder, string Template, bool Overwrite, bool Notify)
    {
        internal static QuickOptions Defaults => new("", "FlyPin_$yyyy-MM-dd_HH-mm-ss$.png", false, true);
        private static string FilePath => Path.Combine(Portable.Data,"quick-save.json");

        internal static QuickOptions Read()
        {
            try
            {
                using var input = File.OpenRead(FilePath);
                if (input.Length > 65536) throw new InvalidDataException("快速保存配置过大。");
                return JsonSerializer.Deserialize<QuickOptions>(input) is { Folder: not null, Template: not null } options
                    ? options : throw new InvalidDataException("请重新设置快速保存。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            string? Legacy(string key) => HistorySettings.LegacyValue(Portable.Data,key);
            return new(Legacy("QuickFolder") ?? "", Legacy("QuickName") ?? Defaults.Template,
                Legacy("QuickOverwrite") == "true", Legacy("QuickNotify") != "false");
        }

        internal void Store()
        {
            Directory.CreateDirectory(Portable.Data);
            string temp = FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(this));
                File.Move(temp,FilePath,true);
            }
            finally { File.Delete(temp); }
        }

        // Only an explicitly changed destination can acquire portable semantics.
        // Loading an older absolute path or editing its template must not migrate it.
        internal string EditedFolder(string path)
        {
            if (path == Folder || !Path.IsPathFullyQualified(path)) return path;
            string stored = StoredPlace(OperatingSystem.IsWindows() ? path.Replace('/','\\') : path);
            return Path.IsPathFullyQualified(stored) ? path : stored;
        }

        internal string DirectoryPath()
        {
            if (string.IsNullOrWhiteSpace(Folder))
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (desktop.Length == 0) throw new IOException("没有可用的桌面目录，请设置快速保存路径。");
                return desktop;
            }
            if (!OperatingSystem.IsWindows() && (Regex.IsMatch(Folder,@"^[a-zA-Z]:") || Folder.StartsWith('\\')))
                throw new IOException("请将 Windows 保存路径更改为本机目录。");
            string path = Path.IsPathRooted(Folder) ? Folder : ResolvePlace(Folder);
            if (!OperatingSystem.IsWindows() && !Path.IsPathRooted(path)) path = path.Replace('\\','/');
            return Path.GetFullPath(path,AppContext.BaseDirectory);
        }

        internal string Name(int width,int height,DateTime now)
        {
            if (Template.Length > 512) throw new IOException("文件名模板过长。");
            var culture = CultureInfo.InvariantCulture;
            string name = Regex.Replace(Template,@"\$([^$]*)\$|%([^%]*)%|[$%]", m => m.Value switch {
                "$$" => "$", "%%" => "%", "%width%" => width.ToString(culture),
                "%height%" => height.ToString(culture), "%uuid%" => Guid.NewGuid().ToString("N"),
                _ when m.Groups[1].Success => now.ToString(m.Groups[1].Value,culture),
                _ => throw new IOException("无法识别文件名变量 "+m.Value)
            });
            if (name != Path.GetFileName(name) || name.Contains('\\')) throw new IOException("请将路径填入目录栏。");
            ValidateStem(Path.GetFileNameWithoutExtension(name));
            if (NormalizeExtension(Path.GetExtension(name)) is not (".png" or ".jpg" or ".bmp" or ".gif" or ".tif"))
                throw new IOException("请使用 PNG、JPEG、BMP、TIFF 或 GIF 扩展名。");
            return name;
        }
    }

    private string ExportQuick(SKBitmap frame, PreviewSpec spec, QuickOptions options,DateTime now)
    {
        string folder = options.DirectoryPath();
        string name = options.Name(spec.Width,spec.Height,now);
        if (File.Exists(folder)) throw new IOException("保存路径指向已有文件，请改用文件夹。\n"+folder);
        Directory.CreateDirectory(folder);
        string ext = Path.GetExtension(name);
        var rendered = RenderImage(frame,spec with { Extension = NormalizeExtension(ext) },CancellationToken.None);
        rendered.Preview.Dispose();
        string stem = Path.GetFileNameWithoutExtension(name);
        for (int i=0; i<=10000; i++)
        {
            string path = Path.Combine(folder,i == 0 ? name : $"{stem}_{i}{ext}");
            if (!options.Overwrite && Path.Exists(path)) continue;
            var existing = options.Overwrite ? InspectExisting(path) : null;
            try
            {
                WriteFile(new ImageExport(folder,path,ext,rendered.Bytes),existing);
                return path;
            }
            catch (IOException) when (!options.Overwrite && File.Exists(path)) { }
        }
        throw new IOException("同名文件过多，请修改快速保存模板。");
    }

    private bool preparingQuickSheet;

    private async void QuickEditor(object? sender,RoutedEventArgs e)
    {
        if (source == null || !Save.IsEnabled || capturing || savingImage || !IsEnabled ||
            preparingQuickSheet || editingInk || loadingImage || boardText != null || board?.Active == true ||
            OwnedWindows.Any(w => w.IsVisible)) return;
        try
        {
            // Review.Sheet() in 1.0.1 saves both views, their masks and the
            // caption. The source alone contains only the annotated baseline.
            if (workbench && workbenchAfter != null)
            {
                preparingQuickSheet = true;
                try
                {
                    using var sheet = await ComparisonSheet();
                    if (closed || capturing || savingImage || !IsEnabled) return;
                    currentArchive?.Save(ArchiveTrigger.Save, sheet);
                    await QuickWrite(this,sheet,new(sheet.Width,sheet.Height,0,"",92,false,true));
                }
                finally { preparingQuickSheet = false; }
                return;
            }
            var (w,h) = OutputSize();
            using var copy = source.Copy() ?? throw new IOException("无法复制当前图片。");
            ArchiveCurrent(ArchiveTrigger.Save);
            await QuickWrite(this,copy,new(w,h,rotation,"", (int)(JpegQuality.Value ?? 92),false,
                w == OriginalWidth && h == OriginalHeight,flipX,flipY));
        }
        catch (Exception error) { Report(error.Message); }
    }

    private async void QuickPinImage(PinWindow pin)
    {
        if (capturing || savingImage || !IsEnabled) return;
        try
        {
            var (png,_,size) = pin.ExportSnapshot(PinOutput.View);
            using var frame = SKBitmap.Decode(png) ?? throw new IOException("无法读取贴图。");
            pin.Archive?.Save(ArchiveTrigger.Save, frame);
            await QuickWrite(pin,frame,new(size.Width,size.Height,0,"",92,false,
                size.Width == frame.Width && size.Height == frame.Height));
        }
        catch (Exception error) { Report(error.Message); }
    }

    private async Task<bool> QuickWrite(Window owner,SKBitmap frame,PreviewSpec spec)
    {
        if (savingImage || closed || CaptureDialog != null) return false;
        savingImage = quickBusy = true;
        var now = DateTime.Now;
        bool saved = false;
        try
        {
            while (!closed)
            {
                try
                {
                    var options = QuickOptions.Read();
                    string path = await Task.Run(() => ExportQuick(frame,spec,options,now));
                    saved = true;
                    // A failed notification must never cause a second file write.
                    try { QuickSaved(path, options.Notify); }
                    catch (Exception) { if (!closed) Report("已保存：" + path); }
                    return true;
                }
                catch (Exception error) when (!saved)
                {
                    if (closed || !await QuickError(owner,error.Message)) return false;
                }
            }
            return false;
        }
        finally
        {
            savingImage = quickBusy = false;
            bool exit = closeAfterWrite && saved;
            closeAfterWrite = false;
            if (exit && !closed) Close();
        }
    }
}
