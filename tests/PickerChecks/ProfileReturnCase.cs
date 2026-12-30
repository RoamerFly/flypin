#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static class ProfileTestDesktop
    {
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(nint h,int index,StringBuilder name,int bytes,out int size);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(nint h,int index,out int value,int bytes,out int size);

        internal static string RequireProfileDesktop()
        {
            if (Assembly.GetEntryAssembly()?.EntryPoint?.DeclaringType != typeof(Evidence))
                throw new IOException("Only ClassicDesktopCheck may run this case");
            if (!OperatingSystem.IsWindows())
            {
                string? Env(string key) => Environment.GetEnvironmentVariable(key);
                var workspace = Env("GITHUB_WORKSPACE");
                var desktopName = OperatingSystem.IsMacOS() ? RuntimeInformation.RuntimeIdentifier :
                    OperatingSystem.IsLinux() && Env("WAYLAND_DISPLAY") == "flypin-check" && string.IsNullOrEmpty(Env("DISPLAY")) ?
                    "wayland" : OperatingSystem.IsLinux() && Env("FLYPIN_XVFB") == "1" && Env("DISPLAY")?.StartsWith(':') == true ?
                    "x11" : null;
                if (desktopName is not ("x11" or "wayland" or "osx-arm64" or "osx-x64") ||
                    Env("GITHUB_ACTIONS") != "true" || Env("RUNNER_ENVIRONMENT") != "github-hosted" ||
                    !Path.IsPathFullyQualified(workspace ?? "") ||
                    !Evidence.Root.StartsWith(Path.Combine(workspace!, "artifacts", "parity", desktopName) +
                        Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new IOException("Expected an isolated hosted profile on a known desktop");
                return desktopName;
            }
            return Require();
        }

        internal static string Require()
        {
            if (!OperatingSystem.IsWindows() || Assembly.GetEntryAssembly()?.EntryPoint?.DeclaringType != typeof(Evidence))
                throw new IOException("Only the Windows ClassicDesktopCheck entry point may run this case");
            var desktop = GetThreadDesktop(GetCurrentThreadId());
            var name = new StringBuilder(256);
            if (desktop == 0 || !GetUserObjectInformation(desktop,2,name,512,out _) ||
                !name.ToString().StartsWith("FlyPin-",StringComparison.Ordinal) ||
                !GetUserObjectInformation(desktop,6,out int active,4,out _) || active != 0)
                throw new IOException("Private non-input FlyPin desktop required");
            return name.ToString();
        }
    }

    private static string ProfileFingerprint(string folder)
    {
        var names = Directory.EnumerateFileSystemEntries(folder,"*",SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path => Path.GetRelativePath(folder,path)+"|"+
                (Directory.Exists(path) ? "/" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",names))));
    }

    internal async Task CheckProfileReturn(IClassicDesktopStyleApplicationLifetime app)
    {
        string desktop = ProfileTestDesktop.RequireProfileDesktop();
        string home = Path.Combine(Evidence.Root,"env","data");
        if (app.MainWindow != this || !workbench || IsVisible || canReactivate || tray != null ||
            registered.Count != 0 || Portable.Data != home || Directory.EnumerateFileSystemEntries(home).Any())
            throw new IOException("A new isolated profile is required");
        string[] all = ["paths","cancel","restart"];
        string? group = Environment.GetEnvironmentVariable("FLYPIN_PROFILE_RETURN");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token = limit.Token;
        if (group is "read-apply" or "read-undo")
        {
            var parent = Directory.GetParent(Evidence.Root)!;
            var data = Path.Combine(parent.FullName,"current","env","data");
            var ticket = Path.GetFileName(Evidence.Root);
            if (parent.Name != "restart" || !Guid.TryParseExact(ticket,"N",out _) ||
                ticket != Environment.GetEnvironmentVariable("FLYPIN_PROFILE_TICKET") ||
                File.ReadAllText(Evidence.Root+".fixture") != group+"\n"+desktop ||
                new[] { parent.FullName, Path.Combine(parent.FullName,"current"),Path.GetDirectoryName(data)!,data }
                    .Any(path => !Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                throw new IOException("Unexpected profile reader, directory or inherited desktop");
            try
            {
                Portable.Data = data;
                await ReadProfileReturn(parent.FullName,group=="read-apply",token);
            }
            finally { Portable.Data = home; }
            return;
        }
        var routes = group?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unexpected profile case");
        foreach (var route in routes)
        {
            string root = Path.Combine(Evidence.Root,route);
            if (Directory.Exists(root)) throw new IOException("Reused profile fixture");
            var data = Directory.CreateDirectory(Path.Combine(root,"current","env","data")).FullName;
            try
            {
                Portable.Data = data;
                ThemePreference.Write(data,ThemePreference.LightIndex);
                if (route == "paths")
                {
                    string nested = Directory.CreateDirectory(Path.Combine(data,"nested","env","data")).FullName;
                    File.WriteAllText(Path.Combine(nested,"settings.xml"),"<Preferences><Theme>Dark</Theme></Preferences>");
                    string snapshot = ProfileFingerprint(root);
                    await ProfileWizard(async view =>
                    {
                        foreach (var (kind,path) in new[] { ("same",Path.Combine(root,"current")),
                            ("ancestor",Path.GetDirectoryName(data)!), ("descendant",Path.Combine(data,"nested")) })
                        {
                            ProfilePath(view).Text = path;
                            ProfileClick(view,"检查副本");
                            await WaitProfile(view,"检查副本","请选择与现用目录分开的来源资料副本。",token);
                            Evidence.Check(ProfileFingerprint(root) == snapshot && ProfilePath(view).IsEffectivelyEnabled,
                                $"F12-06 {kind} rejected before staging, both directories unchanged");
                        }
                    },token);
                    continue;
                }

                string source = Path.Combine(root,"旧版 副本");
                string old = Directory.CreateDirectory(Path.Combine(source,"env","data")).FullName;
                string conflict = Path.Combine(root,"原保存目录");
                File.WriteAllText(conflict,"file blocks a former folder");
                File.WriteAllText(Path.Combine(old,"settings.xml"),
                    "<Preferences><Theme>Dark</Theme><HistoryLimit>77</HistoryLimit>"+
                    "<ChatInstructions>excluded-value</ChatInstructions></Preferences>");
                File.WriteAllText(Path.Combine(old,"capture-regions.txt"),"-25,50,120,30\n");
                new XElement("ImageSaveHistory",new XElement("LastFolder",conflict),new XElement("LastFormat",".png"),
                    new XElement("Favorites",new XElement("string",conflict))).Save(Path.Combine(old,"image-save.xml"));
                string original = ProfileFingerprint(source);
                var transfer = new ProfileTransfer(data);
                bool Unchanged() => ThemePreference.Read(data) == ThemePreference.LightIndex &&
                    !File.Exists(Path.Combine(data,"image-save.xml")) && !File.Exists(Path.Combine(data,RegionHistoryStore.FileName)) &&
                    !File.Exists(Path.Combine(data,"history-limit.txt")) && ProfileFingerprint(source) == original;
                await ProfileWizard(async view =>
                {
                    ProfilePath(view).Text = source;
                    foreach (var choice in view.GetVisualDescendants().OfType<CheckBox>())
                        choice.IsChecked = choice.Content is string title && !title.StartsWith("恢复贴图",StringComparison.Ordinal);
                    async Task Preview()
                    {
                        ProfileClick(view,"检查副本");
                        await WaitProfile(view,"确认导入","主题　深色",token);
                        var note = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.Contains("主题　深色")==true);
                        if (!note.Text!.Contains(conflict) || !note.Text.Contains("1 个选区") ||
                            note.Text.Contains("excluded-value") || !Unchanged() || transfer.Pending)
                            throw new IOException("Unexpected migration preview or early write");
                    }
                    await Preview();
                    if (route == "cancel")
                    {
                        ProfileClick(view,"返回");
                        await WaitProfile(view,"检查副本",null,token);
                        Evidence.Check(Unchanged() && !Directory.EnumerateDirectories(transfer.BackupDirectory).Any(),
                            "F12-06 preview Back discards only the temporary copy");
                        await Preview();
                    }
                    ProfileClick(view,"确认导入");
                    await WaitProfile(view,"取消待办","待办已保存",token);
                    Evidence.Check(transfer.Pending && Unchanged(),"F12-06 "+route+" changes queued only, old profile SHA256="+original);
                    if (route == "cancel")
                    {
                        ProfileClick(view,"取消待办");
                        await WaitProfile(view,"检查副本","待办已取消",token);
                        Evidence.Check(!transfer.Pending && !transfer.CanUndo && Unchanged() &&
                            !Directory.EnumerateDirectories(transfer.BackupDirectory).Any(),
                            "F12-06 cancel pending removes staged copy without importing");
                    }
                },token);
                if (route == "restart")
                {
                    await StartProfileReader(root,"read-apply",token);
                    Evidence.Check(transfer.Pending && ProfileFingerprint(source) == original,
                        "F12-06 new process staged undo, source unchanged after import");
                    await StartProfileReader(root,"read-undo",token);
                    Evidence.Check(Unchanged() && !transfer.Pending && !transfer.CanUndo &&
                        File.ReadAllText(conflict) == "file blocks a former folder",
                        "F12-06 original local profile restored, conflicting file intact, source SHA256="+original);
                }
            }
            finally { Portable.Data = home; }
        }
    }

    private static TextBox ProfilePath(Window view) => view.GetVisualDescendants().OfType<TextBox>()
        .Single(b => b.PlaceholderText == "来源 FlyPin 目录或其中的 env/data");
    private static Button? ProfileButton(Window view,string label) => view.GetVisualDescendants().OfType<Button>()
        .SingleOrDefault(b => b.Content as string == label && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
    private static void ProfileClick(Window view,string label)
    {
        var button = ProfileButton(view,label) ?? throw new IOException("Missing migration action "+label);
        button.BringIntoView();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static Task WaitProfile(Window view,string button,string? message,CancellationToken token) =>
        InkUndoCase.Until(() => ProfileButton(view,button) != null && (message == null ||
            view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(message)==true)),
            "Migration "+button+" "+message,token);

    private async Task ProfileWizard(Func<Window,Task> run,CancellationToken token)
    {
        var modal = ImportProfile(this);
        var dialog = settingsCaptures.Single().Dialog;
        try
        {
            await WaitProfile(dialog,"检查副本",null,token);
            await run(dialog);
            ProfileClick(dialog,"关闭");
            await modal.WaitAsync(token);
        }
        finally { if (dialog.IsVisible) dialog.Close(false); }
    }

    private async Task ReadProfileReturn(string root,bool apply,CancellationToken token)
    {
        string data = Portable.Data;
        var transfer = new ProfileTransfer(data);
        string notice = transfer.Activate() ?? throw new IOException("Missing launch transaction");
        if (!apply)
        {
            Evidence.Check(notice.StartsWith("已撤销上次导入") && !transfer.Pending && !transfer.CanUndo &&
                ThemePreference.Read(data) == ThemePreference.LightIndex &&
                !File.Exists(Path.Combine(data,RegionHistoryStore.FileName)) && !File.Exists(Path.Combine(data,"image-save.xml")),
                "F12-06 cold start restored prior settings and removed imported records");
            return;
        }
        string conflict = Path.Combine(root,"原保存目录");
        Evidence.Check(notice.StartsWith("旧资料导入完成") && transfer.CanUndo && !transfer.Pending &&
            ThemePreference.Read(data) == ThemePreference.DarkIndex && HistoryLimits.Read(data) == 77 &&
            File.ReadAllText(Path.Combine(data,RegionHistoryStore.FileName)).Trim() == "-25,50,120,30" &&
            ImageSaveHistory.Load().LastFolder == conflict && !File.Exists(Path.Combine(data,"settings.xml")),
            "F12-06 new process activated XML preferences, save history and old selection memory");
        var editor = new SaveWindow();
        try
        {
            editor.Show();
            await InkUndoCase.Until(() => editor.Relink.IsVisible && editor.Message.Text==MissingNotice,
                "imported path relocation guidance",token);
            Evidence.Check(editor.CurrentFolder == conflict && !Directory.Exists(conflict) && File.Exists(conflict),
                "F12-06 imported destination occupied by a file requires relocation, no automatic creation");
        }
        finally { editor.Close(); }
        await ProfileWizard(async dialog =>
        {
            ProfileClick(dialog,"撤销上次导入");
            await WaitProfile(dialog,"确认撤销","下次启动时恢复",token);
            ProfileClick(dialog,"确认撤销");
            await WaitProfile(dialog,"取消待办","待办已保存",token);
            Evidence.Check(transfer.Pending && ThemePreference.Read(data) == ThemePreference.DarkIndex,
                "F12-06 wizard defers confirmed undo until next launch");
        },token);
    }

    private static async Task StartProfileReader(string root,string phase,CancellationToken token)
    {
        string desktop = ProfileTestDesktop.RequireProfileDesktop();
        string ticket = Guid.NewGuid().ToString("N");
        string output = Path.Combine(root,ticket);
        var start = new ProcessStartInfo(Environment.ProcessPath!) {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Evidence).Assembly.Location);
        start.ArgumentList.Add(output);
        start.Environment["FLYPIN_CHECK_INCREMENT"] = "profile-return";
        start.Environment["FLYPIN_PROFILE_RETURN"] = phase;
        start.Environment["FLYPIN_PROFILE_TICKET"] = ticket;
        string marker = output+".fixture";
        File.WriteAllText(marker,phase+"\n"+desktop);
        try
        {
            using var child = Process.Start(start) ?? throw new IOException("Cannot start isolated profile reader");
            try
            {
                await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(11),token);
                string error = Path.Combine(output,"error.txt");
                if (child.ExitCode != 0)
                    throw new IOException(File.Exists(error) ? File.ReadAllText(error) : "Reader exited "+child.ExitCode);
                var log = File.ReadAllLines(Path.Combine(output,"checks.txt"));
                Evidence.Check(child.Id != Environment.ProcessId && log.Length == (phase == "read-apply" ? 4 : 2) &&
                    log[^1] == "PASS","F12-06 independent "+phase+" on same private desktop, "+ticket+"/checks.txt");
            }
            finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
        }
        finally { File.Delete(marker); }
    }
}
#endif
