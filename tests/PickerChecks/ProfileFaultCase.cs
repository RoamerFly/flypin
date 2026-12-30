#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckProfileFault(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows()) ProfileTestDesktop.RequireProfileDesktop();
        if (app.MainWindow!=this || !workbench || IsVisible || tray!=null ||
            registered.Count!=0 || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("An isolated fresh profile is required.");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        Task Wait(Func<bool> ready,string name) => InkUndoCase.Until(ready,name,limit.Token);
        var profile = new ProfileTransfer(Portable.Data);
        string imports = profile.BackupDirectory;
        string original = Path.Combine(Portable.Data,"theme.txt");
        string preserved = Path.Combine(Portable.Data,"unchanged.txt");
        File.WriteAllText(original,"dark");
        File.WriteAllText(preserved,"原有本地文件");
        using var draft = profile.Begin();
        var staged = Path.Combine(draft.Staging,"theme.txt");
        File.WriteAllText(staged,"light");
        draft.Inspect(limit.Token);
        draft.Queue();
        string pending = Path.Combine(imports,"pending");
        string applying = Path.Combine(imports,"applying");
        string old = Directory.CreateDirectory(Path.Combine(imports,File.ReadAllText(pending),"old")).FullName;
        string backup = Path.Combine(old,"theme.txt");
        // Unix permits renaming open files. Interrupt just after backup and
        // occupy the destination with an empty directory in this fixture.
        File.Move(pending,applying);
        File.Move(original,backup);
        bool windows = OperatingSystem.IsWindows();
        if (windows) File.Move(staged,original);
        else Directory.CreateDirectory(original);
        using (var held = windows ? File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read) : null)
        {
            string message;
            try { new ProfileTransfer(Portable.Data).Activate(); throw new InvalidOperationException("Expected blocked restore"); }
            catch (IOException error) { message = "迁移未完成。" + error.Message; }
            Check(profile.RecoveryRequired && File.ReadAllText(backup)=="dark" && File.ReadAllText(staged)=="light" &&
                File.ReadAllText(preserved)=="原有本地文件","F12-07 interrupted swap and blocked restore retain both copies and marker");
            byte[]? bytes = null;
            SKBitmap? view = null;
            var recovery = new ProfileRecoveryWindow(message,imports)
            {
                CaptureRegion = (sender,token) =>
                {
                    view = RenderDialog(sender,1);
                    var bounds = sender.Screens.ScreenFromWindow(sender)?.Bounds ?? throw new IOException("No display");
                    return SelectDialogRegion(sender,view,bounds,null,token,(_,png) =>
                    {
                        bytes = png;
                        return Task.CompletedTask;
                    });
                }
            };
            try
            {
                recovery.Show();
                var info = recovery.GetVisualDescendants().OfType<TextBox>().Single(t=>t.IsReadOnly);
                await Wait(()=>info.Bounds.Width>300 && info.IsEffectivelyVisible,"visible message");
                info.Focus();
                Check(info.Text?.Contains(message)==true && info.Text.Contains(imports) && !IsVisible,
                    "F12-07 startup dialog contains error and backup directory with editor hidden");
                await Snap(recovery,"failure");
                var key = new KeyEventArgs { Key=Key.F1, RoutedEvent=InputElement.KeyDownEvent };
                info.RaiseEvent(key);
                RegionPicker? Selection() => app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域")?
                    .GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault();
                await Wait(()=>Selection()?.Bounds.Width>0,"recovery selection");
                var pos = info.TranslatePoint(default,recovery)!.Value;
                var rect = new PixelRect((int)pos.X,(int)pos.Y,(int)info.Bounds.Width,(int)info.Bounds.Height);
                Selection()!.DragRetake(rect);
                await Wait(()=>bytes!=null && recovery.Title?.Contains("已复制截图")==true,"PNG transfer");
                using var picture = SKBitmap.Decode(bytes!);
                Check(key.Handled && recovery.IsVisible && !IsVisible && view!=null && picture!=null &&
                    picture.Width==rect.Width && picture.Height==rect.Height,"F12-07 F1 from error field copies region and leaves dialog open");
                int opaque=0,changed=0,dark=0;
                for(int y=0;y<rect.Height;y++)
                for(int x=0;x<rect.Width;x++)
                {
                    var expected = view!.GetPixel(rect.X+x,rect.Y+y);
                    if (expected.Alpha!=255) continue;
                    opaque++;
                    if (expected.Red<128) dark++;
                    if (picture!.GetPixel(x,y)!=expected) changed++;
                }
                Check(opaque>500 && dark>100 && changed==0,$"F12-07 error and path match {opaque} opaque pixels in in-memory PNG");
                File.WriteAllBytes(Path.Combine(Root,"copied.png"),bytes!);
            }
            finally { recovery.Close(); view?.Dispose(); }
        }
        if (!windows) Directory.Delete(original,recursive:false);
        var retry = new ProfileTransfer(Portable.Data);
        string? result = retry.Activate();
        Check(result?.Contains("已恢复导入前的资料")==true && !retry.RecoveryRequired && !retry.Pending &&
            File.ReadAllText(original)=="dark" && File.ReadAllText(preserved)=="原有本地文件" &&
            File.ReadAllText(staged)=="light" && !File.Exists(applying),
            "F12-07 fresh startup transfer after unlock restores original and preserves source");
    }
}
#endif
