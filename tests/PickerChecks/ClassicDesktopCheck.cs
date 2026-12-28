using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

// Test-only entry point. Never registers global shortcuts or installs a tray icon.
// Run on an isolated native desktop with a fresh directory, no real documents.
internal sealed class ClassicDesktopCheck : Application
{
    internal static string Root = "";
    [STAThread]
    public static int Main(string[] args)
    {
        Root = Path.GetFullPath(args.Single());
        if (Directory.Exists(Root)) return 2;
        Portable.Data = Directory.CreateDirectory(Path.Combine(Root,"env","data")).FullName;
        var builder = AppBuilder.Configure<ClassicDesktopCheck>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) builder.UseWayland();
        return builder.StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new InvalidOperationException();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host = new SaveWindow();
                host.ConfigureWorkbench();
                app.MainWindow = host;
                await host.CheckClassic(app).WaitAsync(TimeSpan.FromSeconds(35));
                File.AppendAllText(Path.Combine(Root,"checks.txt"), "PASS\n");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(Root,"error.txt"),error.ToString());
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }

    internal static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException(step);
        File.AppendAllText(Path.Combine(Root,"checks.txt"),step+"\n");
    }

    internal static async Task Snap(Window window, string name)
    {
        await Task.Delay(190);
        window.UpdateLayout();
        using var rendered = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width,
            (int)window.ClientSize.Height),new Vector(96,96));
        rendered.Render(window);
        rendered.Save(Path.Combine(Root,name+".png"),new PngBitmapEncoderOptions());
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task<PinMark[]> CheckClassicOverlay(SKBitmap frame, PixelRect box)
    {
        using var png = ChatImage.EncodePng(frame,frame.Width,frame.Height);
        using var stream = new MemoryStream(png.ToArray());
        using var pixels = new Bitmap(stream);
        RegionAction? command = null;
        var picker = new RegionPicker(pixels,_=>{}) {
            Focusable = true, toolbarOnRelease = RegionReleasePreference.ShowToolbar(),
            picked = _=>{}, regionAction = c=>command=c, recalled = box, primary = RegionAction.Copy
        };
        var window = new Window { Width = frame.Width, Height = frame.Height, Content = picker.Surface(),
            WindowDecorations = WindowDecorations.None };
        window.Show();
        try
        {
            await Task.Delay(120);
            picker.UpdateActionBar();
            ClassicDesktopCheck.Check(picker.KeepSelection(KeyModifiers.None) && picker.Child is { IsVisible:true },
                "F01-04 ordinary release keeps toolbar");
            ClassicDesktopCheck.Check(picker.ChooseAction(RegionAction.Arrow) && command == null,
                "F02-01 arrow stays on frozen screen");
            var ink = picker.ink ?? throw new IOException("Missing in-place editor");
            ink.Begin(new MarkPoint(479,154)); ink.End(new MarkPoint(260,205));
            picker.RefreshInk();
            await ClassicDesktopCheck.Snap(window,"selection");
            var marks = ink.InRegion(box);
            ClassicDesktopCheck.Check(marks.Length==1 && marks[0].Valid(box.Size), "F02-03 local layer for delivery");
            picker.HandleActionKey(new KeyEventArgs { Key=Key.S, KeyModifiers=KeyModifiers.Control });
            ClassicDesktopCheck.Check(command == RegionAction.Save, "F03-01 explicit Ctrl+S");
            return marks;
        }
        finally { picker.ReleasePreview(); window.Close(); }
    }
}

public partial class SaveWindow
{
    internal async Task CheckClassic(IClassicDesktopStyleApplicationLifetime app)
    {
        var root = ClassicDesktopCheck.Root;
        void Check(bool ok,string step) => ClassicDesktopCheck.Check(ok,step);
        Check(!IsVisible && workbench, "F10-01 startup shell hidden");
        Check(ShortcutProfile.Read(Portable.Data).SequenceEqual(ShortcutProfile.Defaults), "F10-18 fresh hotkey defaults");
        var menu = BuildClassicTrayMenu();
        Check(menu.Items.OfType<NativeMenuItem>().Any(i => i.Header == "打开工作台"),"F10-06 workbench in tray");
        using var frame = new SKBitmap(1024,544, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var surface = new SKCanvas(frame))
        using (var ink = new SKPaint { Color = new SKColor(37,82,93),IsAntialias = true })
        using (var font = new SKFont(SKTypeface.Default,28))
        {
            surface.Clear(SKColors.White);
            surface.DrawText("FlyPin    /    1.0.1",95,146,SKTextAlign.Left,font,ink);
            surface.DrawText("squares = [x ** 2 for x in range(10)]",95,239,SKTextAlign.Left,font,ink);
        }
        var box = new PixelRect(61,100,873,295);
        var marks = await RegionPicker.CheckClassicOverlay(frame,box);
        SetSource(new SKBitmap(77,33));
        var previous = source;
        workbenchNote!.Text = "draft";
        async Task<SelectionDelivery> Prepare(RegionAction kind)
        {
            SelectionDelivery? delivery = null;
            await UseSelection(frame,new PixelRect(-40,0,1024,544),box,null,false,null,
                directAction:kind, marks:marks, deliver:value=>delivery=value);
            return delivery ?? throw new IOException("Missing selection delivery");
        }
        using (var save = await Prepare(RegionAction.Save))
        {
            Check(save.Marks.Length==1 && save.Original!=null && (save.Bounds.X==21 || DesktopCapture.UsesPortal),
                "F04-01 original and editable layer retained");
            var task = DeliverSelection(save);
            await Task.Delay(300);
            var dialog = pinEditor ?? throw new IOException("No dialog");
            Check(dialog.IsVisible && !IsVisible && dialog.Title=="保存图片", "F03-01 save opens standalone window");
            dialog.Folder.Text = root;
            dialog.Stem.Text = "selection-output";
            await dialog.pendingPreview;
            await ClassicDesktopCheck.Snap(dialog,"save");
            await dialog.SaveImageAsync();
            await task;
            using var actual = SKBitmap.Decode(Path.Combine(root,"selection-output.png"));
            Check(actual != null && actual.Width==box.Width && actual.Height==box.Height &&
                actual.GetPixel(410,56)==save.Image.GetPixel(410,56) &&
                actual.GetPixel(410,56)!=save.Original!.GetPixel(410,56), "F03 PNG includes arrow on untouched base");
            Check(!IsVisible && source==previous && workbenchNote.Text=="draft", "F03 return preserves hidden draft");
        }
        using (var pin = await Prepare(RegionAction.Pin))
        {
            await DeliverSelection(pin);
            Check(pins.Count == 1 && pins[0].IsVisible && !IsVisible && source==previous, "F04-01 pin without a save window");
            var layers = pins[0].ExportSnapshot(PinOutput.Layers);
            Check(layers.Layers != null, "F04-22 pin layers re-export");
            pins[0].ExitSession(false);
        }
        ShowPreferences();
        await Task.Delay(260);
        var settings = app.Windows.OfType<ClassicPreferences>().Single();
        Check(settings.Navigation.Children.Count==12 && !IsVisible, "F10-11 settings with twelve categories");
        await ClassicDesktopCheck.Snap(settings,"settings");
        settings.DismissButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(120);
        Check(!settings.IsVisible && !IsVisible, "F10-12 settings cancel returns to tray");
        using var edit = await Prepare(RegionAction.Edit);
        await DeliverSelection(edit);
        Check(IsVisible && editorMarks.Length==1 && uncropped!= null,"F02-22 explicit workbench open");
        await ClassicDesktopCheck.Snap(this,"workbench");
        ExportWorkbench();
        await Task.Delay(200);
        var cancel = pinEditor ?? throw new IOException("Workbench export did not open");
        Check(cancel.CurrentFolder == root, "F03 last save folder recalled");
        cancel.CancelExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(110);
        Check(IsVisible && pinEditor == null && editorMarks.Length==1, "F03 export cancel returns to workbench");
    }
}
