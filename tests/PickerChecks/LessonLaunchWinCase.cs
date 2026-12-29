#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckLessonLaunchWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        var route=Environment.GetEnvironmentVariable("FLYPIN_LESSON_LAUNCH_WIN");
        if (!OperatingSystem.IsWindows() || route is not ("tray" or "workbench") || !workbench || app.MainWindow!=this ||
            app.Windows.Any(w=>w.IsVisible) || tray!=null || source!=null || TestLessonPage!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a fresh private Windows desktop");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var token=stop.Token;
        var expected=Path.Combine(Root,"env","tools","recorder.html");
        var edge=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Microsoft","Edge","Application","msedge.exe");
        if (!File.Exists(edge) || File.Exists(expected)) throw new IOException("Expected installed Edge and no old web tool");
        var pages=new List<string>();
        TestLessonPage=pages.Add; // Never invoke the user's file association from a test.
        int opened=0;
        Opened+=(_,_)=>opened++;
        if (route=="tray")
        {
            var item=BuildClassicTrayMenu().Items.OfType<NativeMenuItem>().Single(i=>i.Header=="网页录课…");
            typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(item,null);
        }
        else
        {
            Show();
            await InkUndoCase.Until(()=>IsVisible && ClientSize.Width>0,"visible workbench",token);
            var item=BuildMediaMenu().Items.OfType<MenuItem>().Single(i=>i.Header as string=="网页录课…");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        await InkUndoCase.Until(()=>pages.Count==1 && !openingRecorder,"lesson launch",token);
        if (pages[0]!=expected || !File.Exists(expected)) throw new IOException("Wrong lesson tools path");
        using var file=await StorageProvider.TryGetFileFromPathAsync(expected) ?? throw new IOException("Not a local file");
        if (file.Path.LocalPath!=expected || !file.Path.IsFile) throw new IOException("Unexpected storage path");
        var profile=Directory.CreateTempSubdirectory("FlyPin-Edge-lesson-");
        var info=new ProcessStartInfo(edge) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, StandardOutputEncoding=Encoding.UTF8,
            RedirectStandardError=true,
            ArgumentList={"--headless=new","--user-data-dir="+profile.FullName,"--disable-background-networking","--no-first-run",
                "--no-default-browser-check","--disable-extensions","--disable-sync","--host-resolver-rules=MAP * ~NOTFOUND",
                "--dump-dom",file.Path.AbsoluteUri}
        };
        File.WriteAllText(Path.Combine(Root,"private-profile.txt"),profile.FullName);
        using var browser=Process.Start(info) ?? throw new IOException("Cannot start isolated Edge");
        try
        {
            var html=browser.StandardOutput.ReadToEndAsync(token);
            var errors=browser.StandardError.ReadToEndAsync(token);
            await browser.WaitForExitAsync(token);
            var dom=await html;
            if (browser.ExitCode!=0 || !dom.Contains("<title>网页录课 · FlyPin</title>") ||
                !dom.Contains("id=\"start\"") || !dom.Contains("选择标签页并录制"))
                throw new IOException($"Edge {browser.ExitCode}, DOM {dom.Length} chars, diagnostics {(await errors).Length} chars");
            Check(pages.Count==1 && opened==(route=="tray"?0:1) && IsVisible==(route=="workbench") &&
                pinEditor==null && !savingImage && !app.Windows.Any(w=>w!=this && w.IsVisible),
                $"F09-01 {route} -> env/tools/recorder.html -> isolated Edge {FileVersionInfo.GetVersionInfo(edge).FileVersion} rendered lesson title and start button, DOM {dom.Length} chars; opened workbench {opened} times, no editor");
        }
        finally
        {
            if (!browser.HasExited) { browser.Kill(); await browser.WaitForExitAsync(); }
        }
    }
}
#endif
