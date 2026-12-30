using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

// Private headless Shell only. The driver chooses a fixed crop of an
// opt-in window stream. Never derive a desktop position from the stream.
internal sealed class WaylandScrollLayout : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsLinux() || args.Length!=0 || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("flypin-weston-") ||
            home!=Env("XDG_RUNTIME_DIR") || Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            Env("WAYLAND_DISPLAY")!="flypin-test" || Env("DISPLAY")!=null ||
            File.Exists("ready") || Directory.Exists("env") || !DesktopCapture.UsesPortal) return 2;
        return AppBuilder.Configure<WaylandScrollLayout>().UsePlatformDetect().UseWayland()
            .StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize()=>Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new IOException();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host=new SaveWindow();
                app.MainWindow=host;
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(44));
                await host.WaylandWindowLayout(app,timeout.Token);
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText("failure.txt",error.ToString());
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task WaylandWindowLayout(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        static void Check(bool valid,string detail)
        {
            if (!valid) throw new IOException(detail);
        }
        Check(HasWaylandWindow && !IsVisible && WindowSharing.IsVisible && WindowSharing.IsChecked!=true &&
            !allowSharedWheel && source==null && app.MainWindow==this,"expected an unconfigured native Wayland app");
        WindowSharing.IsChecked=true;
        int selections=0, clicks=0, wheels=0;
        var capture=Capture(horizontal:false,select:size=>
        {
            Check(size==new PixelSize(400,500) && ++selections==1,"unexpected private grant size "+size);
            return new PixelRect(24,48,320,200);
        },cancel:token);
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin 滚动截图");
        async Task Wait(Func<bool> ready)
        {
            while (!ready())
            {
                if (capture.IsCompleted) { await capture; throw new IOException("toolbar ended early"); }
                await Task.Delay(45,token);
            }
            await Task.Delay(360,token);
        }
        await Wait(()=>Bar()?.GetVisualDescendants().OfType<Border>()
            .Any(c=>c.Name=="longPreviewDock" && c.IsEffectivelyVisible && c.Bounds.Width>0)==true);
        var bar=Bar()!;
        var dimensions=bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="dimensions");
        var strip=bar.GetVisualDescendants().OfType<StackPanel>().Single(p=>p.Children.Contains(dimensions));
        var controls=strip.Children.Where(c=>c.IsVisible).ToArray();
        Check(bar.PlatformImpl?.GetType().Assembly.GetName().Name=="Avalonia.Wayland" && bar.RenderScaling==1 &&
            bar.ClientSize.Width==694 && bar.Topmost && !bar.ShowActivated &&
            app.Windows.Where(w=>w.IsVisible).SequenceEqual([bar]),"unexpected extra surface or toolbar "+bar.ClientSize);
        Check(controls.Length==14 && strip.Orientation==Orientation.Horizontal &&
            controls.All(c=>c.IsEffectivelyVisible) && controls[0] is TextBlock {Text:"⠿",Width:17} &&
            ToolTip.GetTip(controls[0]) as string=="拖动工具栏" && AutomationProperties.GetName(controls[0])=="拖动工具栏" &&
            controls[1]==dimensions && dimensions.Text=="320 × 200" && dimensions.Width==98 &&
            controls[2] is ComboBox { Name:"direction",SelectedIndex:0,Width:96,Height:34,IsEffectivelyEnabled:true } &&
            controls[3] is CheckBox { Name:"auto",Width:67,Height:34,IsChecked:false,IsEffectivelyEnabled:false } &&
            AutomationProperties.GetName(controls[2])=="拼接方向" && AutomationProperties.GetName(controls[3])=="自动滚动" &&
            ToolTip.GetTip(controls[3]) is string grant && grant.Contains("需桌面授权"),
            $"grip, dimensions, direction, or auto permission {controls.Length} {dimensions.Text}");
        string[] names=["restart","toggleLongPreview","splitPdf","quickLong","ocrLong","pinLong","saveLong","done","copyLong","closeLong"];
        string[] tips=["重新开始（L）","拼接预览","分片 PDF","快速保存（Ctrl+Shift+S）","识字（Shift+C）",
            "贴图（Ctrl+T）","保存（Ctrl+S）","送到工作台（E）","复制（Ctrl+C）","结束（Esc）"];
        for (int n=0;n<10;n++)
        {
            var b=(Button)controls[n+4];
            var at=b.TranslatePoint(default,bar);
            bool accent=b.Foreground is ISolidColorBrush brush &&
                brush.Color==Color.Parse(b.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark?"#7CEEC0":"#14684F") &&
                b.Background!=Brushes.Transparent;
            Check(b.Name==names[n] && b.IsEffectivelyEnabled && b.Bounds.Size==new Size(36,34) &&
                at==new Point(292+40*n,5) && ToolTip.GetTip(b) as string==tips[n] &&
                AutomationProperties.GetName(b)==tips[n] && accent==(n is 1 or 8) &&
                b.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(p=>p.Data!=null),
                $"button {n} {b.Name} {at} {b.Bounds.Size} {ToolTip.GetTip(b)} accent={accent}");
        }
        bar.AddHandler(PointerWheelChangedEvent,(_,_)=>wheels++,RoutingStrategies.Tunnel,true);
        var done=(Button)controls[11];
        done.Click+=(_,_)=>clicks++;
        void Publish(string stage)
        {
            Check(Bar()==bar && app.Windows.Where(w=>w.IsVisible).SequenceEqual([bar]) &&
                done.IsEffectivelyEnabled && clicks+wheels==0,"changed panel or extra input");
            using var surface=new RenderTargetBitmap(PixelSize.FromSize(bar.ClientSize,1),new Vector(96,96));
            surface.Render(bar);
            surface.Save(stage+".png",new PngBitmapEncoderOptions());
            var at=done.TranslatePoint(new Point(18,17),bar)!.Value;
            File.WriteAllText(stage,$"{at.X} {at.Y}");
        }
        Publish("ready");
        await Wait(()=>dimensions.Text=="320 × 248" && AutomationProperties.GetHelpText(dimensions)=="已拼接 248 px");
        Publish("appended");
        await capture.WaitAsync(token);
        Check(clicks==1 && wheels==0 && selections==1 && scrollController==null && !bar.IsVisible &&
            !app.Windows.Contains(bar) && IsVisible && source is {Width:320,Height:248},"delivery or release failed");
        using var result=source!.Encode(SKEncodedImageFormat.Png,100);
        File.WriteAllBytes("result.png",result.ToArray());
    }
}
