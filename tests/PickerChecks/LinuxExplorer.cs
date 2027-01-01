using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

// Hosted-only entry. All ordinary file-manager launches use the production Main.
internal static class LinuxExplorer
{
    internal const string FileName = "中文 置顶 100%.png";
    internal static string Fixture => Path.Combine(Environment.GetEnvironmentVariable("HOME")!, "Pictures", FileName);
    internal static void Log(string line) => File.AppendAllText(
        Path.Combine(AppContext.BaseDirectory,"events.txt"), line + "\n");

    [STAThread]
    public static int Main(string[] args)
    {
        string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsLinux() || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("RUNNER_OS")!="Linux" ||
            Env("HOME") is not { } home || Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") ||
            !Path.GetFileName(home).StartsWith("flypin-weston-",StringComparison.Ordinal) ||
            Env("XDG_DATA_HOME")!=Path.Combine(home,"data") || Env("XDG_RUNTIME_DIR")!=home ||
            Environment.ProcessPath!=Path.Combine(home,"FlyPin","FlyPin.Save")) return 3;
        if (args is ["--check-old-action"])
        {
            string folder=Path.Combine(home,"data","applications");
            Directory.CreateDirectory(folder);
            string old=Path.Combine(folder,FileAction.DesktopName);
            string pin=Path.Combine(folder,"app.flypin.desktop.pin-image.desktop");
            if (File.Exists(old) || File.Exists(pin)) return 7;
            string exe=Environment.ProcessPath!;
            foreach (bool single in new[]{true,false})
            {
                var content=FileAction.Linux(exe,legacy:single);
                File.WriteAllText(old,content);
                if(FileManagerIntegration.Read()!=(false,null)) return 8;
                FileManagerIntegration.Set(true);
                if(FileManagerIntegration.Read()!=(true,null) || File.ReadAllText(old)!=content ||
                    File.ReadAllText(pin)!=FileAction.Linux(exe,pin:true)) return 9;
                if (!single) File.Delete(old);
                if(FileManagerIntegration.Read()!=(true,null)) return 10;
                FileManagerIntegration.Set(false);
                if(File.Exists(pin) || FileManagerIntegration.Read()!=(false,null)) return 11;
                if(single && File.ReadAllText(old)!=content) return 12;
                File.Delete(old);
            }
            File.WriteAllText(old,FileAction.Linux(exe)+"# custom\n");
            if (FileManagerIntegration.Read().Unavailable==null) return 13;
            try { FileManagerIntegration.Set(false); return 14; } catch(IOException) { }
            if(File.ReadAllText(old)!=FileAction.Linux(exe)+"# custom\n") return 15;
            File.Delete(old);
            return 0;
        }
        if (args is ["--enable" or "--disable"])
        {
            bool enable=args[0]=="--enable";
            var old=FileManagerIntegration.Read();
            if(old.Unavailable!=null || old.Enabled==enable) return 4;
            FileManagerIntegration.Set(enable);
            var now=FileManagerIntegration.Read();
            return now.Enabled==enable && now.Unavailable==null ? 0 : 5;
        }
        if (args is not ["--pin-file",var file] || file!=Fixture) { Log("unexpected arguments"); return 6; }
        Log("launch "+Environment.ProcessId);
        return global::Program.Main(args);
    }
}

public partial class SaveWindow
{
    static SaveWindow()
    {
        void Log(string line) => LinuxExplorer.Log(line);
        Window.WindowOpenedEvent.AddClassHandler<Window>((w,_) =>
            Log(w switch { PinWindow=>"pin",SaveWindow s when s.workbench=>"workbench", _=>"unexpected "+w.GetType().Name }),
            RoutingStrategies.Direct|RoutingStrategies.Bubble);
        bool pinned=false, shown=false;
        string Pixels(SKBitmap pixels)
        {
            if(pixels.Width!=316 || pixels.Height!=178) return "bad-size";
            SKColor[] palette=[new(38,93,152),new(204,84,48),new(65,167,119),new(227,184,61)];
            for(int y=0;y<178;y++) for(int x=0;x<316;x++)
                if(pixels.GetPixel(x,y)!=palette[(x>=158 ? 1 : 0)+(y>=89 ? 2 : 0)]) return "bad-rgb";
            return "56248";
        }
        DispatcherTimer.Run(() =>
        {
            if(Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow owner || !owner.workbench) return true;
            if(!pinned && !owner.openingDocuments && owner.pins.Count==1 &&
                owner.pins.First() is {IsVisible:true,Topmost:true} pin)
            {
                pinned=true;
                using var image=SKBitmap.Decode(pin.ExportSnapshot(PinOutput.Original).Png);
                Log($"pinned {Pixels(image)} hidden={!owner.IsVisible} empty={owner.source==null} documents={owner.documentWindows.Count} default={OpenAsPins.Read(Portable.Data)} backend={owner.PlatformImpl?.GetType().Assembly.GetName().Name}");
            }
            if(pinned && !shown && File.Exists(Path.Combine(AppContext.BaseDirectory,"open-internal")))
            {
                shown=true;
                owner.Show();
                // Same dispatch as ChooseImage after picking the file. This
                // branch measures the editor, not the native picker dialog.
                _=owner.OpenImageAsync(LinuxExplorer.Fixture);
            }
            if(shown && owner.IsVisible && owner.source is { } bitmap && owner.Save.IsEnabled)
            {
                Log($"opened {Pixels(bitmap)} pins={owner.pins.Count} documents={owner.documentWindows.Count}");
                app.Shutdown();
                return false;
            }
            return !owner.closed;
        }, TimeSpan.FromMilliseconds(75));
    }
}
