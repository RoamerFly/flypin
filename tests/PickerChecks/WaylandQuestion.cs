using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    static partial void ObserveBitmapRoute(bool bridge)
    {
        if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_QUESTION")=="1")
            RegionPicker.InputLog(bridge ? "bitmap wl-copy" : "bitmap native");
    }
}

// Private Wayland test build only. Bootstrap the same offline conversation
// as on X11. The test app never reads the enclosing display.
public partial class SaveWindow
{
    static SaveWindow()
    {
        string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsLinux() || Env("FLYPIN_WAYLAND_QUESTION")!="1" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            Env("DISPLAY")!=null || Env("WAYLAND_DISPLAY")!="flypin-test" ||
            Env("HOME") is not { } home || !Path.GetFileName(home).StartsWith("flypin-weston-") ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || home!=Env("XDG_RUNTIME_DIR")) return;
        DispatcherTimer.Run(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow owner || !owner.PortalKeysActive ||
                owner.tray is not { IsVisible:true } || !File.Exists("open-question")) return true;
            if (!owner.HasWaylandWindow || owner.questions!=null || owner.IsVisible ||
                owner.PauseFullscreen.IsChecked==true) throw new IOException("Unexpected resident state");
            owner.ShowQuestions();
            owner.questions!.ObserveBrowserQueue();
            owner.questions.ObserveWaylandQuestion();
            return false;
        },TimeSpan.FromMilliseconds(40));
    }
}

internal sealed partial class RegionPicker
{
    internal static void InputLog(string line) =>
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"input-events.txt"),line+"\n");
}

public partial class QuestionWindow
{
    internal void ObserveWaylandQuestion()
    {
        static void Log(string line) => RegionPicker.InputLog(line);
        string PointInWindow(Control target)
        {
            var p=target.TranslatePoint(new Point(target.Bounds.Width/2,target.Bounds.Height/2),this)
                ?? throw new IOException("Detached question control");
            return $"{(int)p.X},{(int)p.Y}";
        }
        AddHandler(KeyDownEvent,(_,e)=>Log($"chat-down {e.Key}"),RoutingStrategies.Tunnel,true);
        AddHandler(KeyUpEvent,(_,e)=>Log($"chat-up {e.Key}"),RoutingStrategies.Tunnel,true);
        Activated+=(_,_)=>Log("chat-activated");
        Deactivated+=(_,_)=>Log("chat-deactivated");
        string? prior=null;
        int snapshot=1,clipboard=1;
        DispatcherTimer.Run(() =>
        {
            if (closed) return false;
            if (!IsVisible || Transcript.Bounds.Height<20 || Draft.Bounds.Width<20) return true;
            bool cancelled=Status.Text?.StartsWith("未添加截图")==true;
            var state=$"client active={IsActive} top={Topmost} cancelled={cancelled} " +
                $"copied={Status.Text?.StartsWith("已复制截图")==true} failed={Status.Text?.StartsWith("截图未完成")==true} " +
                $"view={PointInWindow(Transcript)} box={PointInWindow(Draft)}";
            if (prior!=state) Log(state);
            prior=state;
            if (File.Exists("render-chat-"+snapshot))
            {
                using var image=new RenderTargetBitmap(new PixelSize((int)ClientSize.Width,(int)ClientSize.Height),
                    new Vector(96,96));
                image.Render(this);
                image.Save("chat-"+snapshot+".png",new PngBitmapEncoderOptions());
                Log("rendered "+snapshot++);
            }
            if (IsActive && File.Exists("read-clipboard-"+clipboard)) _=CheckClipboard(clipboard++);
            return true;
        },TimeSpan.FromMilliseconds(50));

        async Task CheckClipboard(int index)
        {
            bool same=Clipboard!=null && await Clipboard.TryGetTextAsync()=="FlyPin offline page";
            Log($"clipboard {index} {same}");
        }
    }
}
