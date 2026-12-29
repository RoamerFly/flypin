#if CLASSIC_NATIVE
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static void MoveFixture(string directory)
    {
        ProfileTestDesktop.Require();
        var data = new DirectoryInfo(directory);
        var env = data.Parent;
        var bin = env?.Parent;
        string? ticket = Environment.GetEnvironmentVariable("FLYPIN_PROFILE_TICKET");
        if (!Guid.TryParseExact(ticket,"N",out _) || data.Name!="data" || env?.Name!="env" || bin==null ||
            Portable.Data!=data.FullName || !bin.Exists)
            throw new IOException("Expected test client env/data and an isolated profile ticket");
        var shell = bin.Parent;
        bool rollback = bin.Name=="FlyPin" && shell?.Name=="host-rollback";
        var marker = new FileInfo(rollback ? Path.Combine(shell!.FullName,".restore-check-fixture") :
            Path.Combine(bin.FullName,".profile-move-test"));
        foreach (FileSystemInfo entry in new FileSystemInfo[] { marker,bin,env,data })
            if (entry.LinkTarget!=null || entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Linked move fixture");
        if (!marker.Exists || marker.Length>128 || File.ReadAllText(marker.FullName).Trim()!=ticket ||
            rollback && (shell!.LinkTarget!=null || shell.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException("Invalid test move marker");
    }

    // Shared with the isolated host rollback test. The UI thread owns pin decoding.
    internal static void EnsureMoveSample(string directory,bool write)
    {
        MoveFixture(directory);
        const string relative = "env/data/成品 图";
        string target = Path.Combine(directory,"成品 图");
        if (write)
        {
            if (Directory.EnumerateFileSystemEntries(Directory.CreateDirectory(directory).FullName).Any())
                throw new IOException("Move sample requires empty env/data");
            ThemePreference.Write(directory,ThemePreference.DarkIndex);
            Directory.CreateDirectory(target);
            ImageSaveHistory.Load().Remember(StoredPlace(target),".png");
            using var image = new SKBitmap(89,51,SKColorType.Bgra8888,SKAlphaType.Premul);
            image.Erase(SKColors.Teal);
            Task.Run(() => LegacyReview.Archive(directory,image,null,CancellationToken.None)).GetAwaiter().GetResult();
            image.Erase(SKColors.Orange);
            using var stream = new MemoryStream(EditorInkRenderer.Png(image));
            var pin = new PinWindow(new Avalonia.Media.Imaging.Bitmap(stream),_=>{});
            try { pin.TogglePersistence(); }
            finally { pin.ExitSession(false); }
        }
        var history = ImageSaveHistory.Load();
        if (ThemePreference.Read(directory)!=ThemePreference.DarkIndex || history.LastFolder!=relative ||
            ResolvePlace(history.LastFolder)!=target || !Directory.Exists(target))
            throw new IOException("Moved preferences or remembered image path mismatch");
        static void Pixels(byte[] png,SKColor expected)
        {
            using var image = SKBitmap.Decode(png);
            if (image==null || image.Width!=89 || image.Height!=51 || image.GetPixel(44,25)!=expected)
                throw new IOException("Moved image size or pixel mismatch");
        }
        string record = Directory.GetFiles(Path.Combine(directory,"history"),"*.flypin").Single();
        Pixels(LegacyReview.Load(record,false).Png,SKColors.Teal);
        var opened = new List<PinWindow>();
        try
        {
            PinWindow.Restore(opened.Add,text=>throw new IOException(text),_=>throw new IOException("Unexpected file pin"));
            Pixels(opened.Single().Png(source:true),SKColors.Orange);
        }
        finally { foreach (var pin in opened) pin.ExitSession(false); }
    }

    internal async Task CheckProfileMove(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        var home = Path.Combine(Evidence.Root,"env","data");
        var client = new DirectoryInfo(AppContext.BaseDirectory);
        var expected = Path.Combine(client.FullName,"env","data");
        string? layout = Environment.GetEnvironmentVariable("FLYPIN_PROFILE_LAYOUT");
        string? phase = Environment.GetEnvironmentVariable("FLYPIN_PROFILE_MOVE");
        bool managed = layout=="managed";
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            Portable.Data!=home || Directory.EnumerateFileSystemEntries(home).Any() || PortableLaunch.Managed ||
            phase is not ("seed" or "moved") || layout is not ("portable" or "managed") ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLYPIN_PORTABLE_READY")))
            throw new IOException("Expected isolated Windows seed/moved client");
        // ClassicDesktopCheck has already replaced Portable.Data with its empty
        // output directory. Remove only that test cache so Resolve runs normally.
        var cache = typeof(Portable).GetField("profile",BindingFlags.Static|BindingFlags.NonPublic)
            ?? throw new MissingFieldException("Portable.profile");
        try
        {
            cache.SetValue(null,null);
            if (Portable.Data!=expected || Portable.Notice!=null)
                throw new IOException("Windows profile is not beside the diagnostic client");
            MoveFixture(expected);
            string shell = managed ? client.Parent!.FullName : Path.TrimEndingDirectorySeparator(client.FullName);
            if (managed && (client.Name!="FlyPin" || !File.Exists(Path.Combine(shell,".FlyPin.active"))) ||
                !managed && client.Name=="FlyPin" && File.Exists(Path.Combine(client.Parent!.FullName,".FlyPin.active")) ||
                !PortableLaunch.Enter() || PortableLaunch.Managed!=managed)
                throw new IOException("Unexpected Windows launcher layout");
            var install = ComponentInstallation.Detect(client.FullName);
            Evidence.Check(install.Kind==(managed ? "托管便携版" : "便携版") &&
                Path.TrimEndingDirectorySeparator(install.Folder!)==shell &&
                Portable.Workspace("tools",false)==Path.Combine(client.FullName,"env","tools") &&
                Portable.Workspace("temp",false)==Path.Combine(client.FullName,"env","temp"),
                $"F12-05 {layout} {phase} installation={shell} client data={expected}");
            string stamp = Path.Combine(expected,"profile-move.fixture");
            if (phase=="seed")
            {
                EnsureMoveSample(expected,true);
                File.WriteAllLines(stamp,[layout,expected]);
                Evidence.Check(true,"F12-05 seeded portable preferences, image history, one restorable pin and relative destination");
                return;
            }
            var origin = File.ReadAllLines(stamp);
            if (origin.Length!=2 || origin[0]!=layout || string.Equals(origin[1],expected,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Profile did not move between launches");
            EnsureMoveSample(expected,false);
            Evidence.Check(true,"F12-05 cold read after move from "+origin[1]+", history and pin pixels preserved");
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(client.FullName,"env","runtime-manifest.json")));
            foreach (string name in new[] { "env/bin/node.exe","env/bin/ffmpeg.exe" })
            {
                var item = manifest.RootElement.GetProperty("files").EnumerateArray().Single(f=>f.GetProperty("path").GetString()==name);
                using var input = File.OpenRead(Path.Combine(client.FullName,name));
                Evidence.Check(input.Length==item.GetProperty("bytes").GetInt64() &&
                    Convert.ToHexString(SHA256.HashData(input)).Equals(item.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase),
                    "F12-05 moved runtime independently matches manifest "+name);
            }
            await CheckMoveSettings(expected);
        }
        finally { Portable.Data=home; }
    }

    private sealed partial class PreferenceEditor
    {
        internal void OpenMoveProfile()
        {
            unavailable["login"]=unavailable["menu"]=unavailable["documents"]=unavailable["privacy"]="isolated";
            OpenDraft(new PreferenceDraft { Theme=ThemePreference.Read(Data), Look=ClassicAppearance.Read(Data) },"导入与导出");
        }
    }

    private async Task CheckMoveSettings(string data)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        Task Wait(Func<bool> condition,string label) => InkUndoCase.Until(condition,label,limit.Token);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var view = new ClassicPreferences();
        new PreferenceEditor(this,view).OpenMoveProfile();
        var result = ShowSettingsDialog(view,this);
        try
        {
            await Wait(()=>view.IsVisible && view.Rows.Bounds.Width>0,"profile location settings");
            var label = view.Rows.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Text==data);
            label.BringIntoView();
            await Evidence.Snap(view,"data-location");
            var open = view.Rows.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="打开数据目录");
            Evidence.Check(label.IsEffectivelyVisible && label.Bounds.Width>0 && label.Bounds.Height>0 &&
                open.IsEffectivelyEnabled && AutomationProperties.GetName(open)==data,
                "F12-05 settings display the actual moved client profile beside the open-folder button");
            Click(view.Navigation.Children.OfType<Button>().Single(b=>b.Content as string=="外观"));
            view.UpdateLayout();
            var motion = view.Rows.GetVisualDescendants().OfType<ToggleButton>().Single(b=>AutomationProperties.GetName(b)=="按钮悬停动画");
            motion.IsChecked=false;
            Click(motion);
            string snapshot = ProfileFingerprint(data);
            string detached = data+".detached-"+Guid.NewGuid().ToString("N");
            // Only the synthetic profile is disconnected. Hold a file at its
            // mount point so CreateDirectory cannot silently make a new profile.
            Directory.Move(data,detached);
            try
            {
                using var missing = new FileStream(data,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
                Click(view.ApplyButton);
                await Wait(()=>view.ApplyButton.IsEffectivelyEnabled && !string.IsNullOrWhiteSpace(view.Feedback.Text),
                    "temporary profile loss feedback");
                Evidence.Check(view.IsVisible && motion.IsChecked==false && Portable.Data==data &&
                    ProfileFingerprint(detached)==snapshot && !Directory.EnumerateFileSystemEntries(Path.Combine(Evidence.Root,"env","data")).Any(),
                    "F12-05 simulated profile unavailability preserves draft and records without fallback");
            }
            finally { Directory.Move(detached,data); }
            Click(view.ApplyButton);
            if (!await result.WaitAsync(limit.Token)) throw new IOException("Reattached profile was not saved");
            EnsureMoveSample(data,false);
            Evidence.Check(!ClassicAppearance.Read(data).Animations && Portable.Data==data,
                "F12-05 same settings dialog retries after simulated reconnection, history and pin remain readable");
        }
        finally { if (view.IsVisible) view.Close(false); }
    }
}
#endif
