#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Globalization;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// No OS grabs. Retain callbacks after release to simulate queued native
// messages arriving after a failed reassignment or after a profile switch.
public partial class SaveWindow
{
    private sealed class LifecycleKey(ShortcutBinding key, Action callback) : GlobalShortcut
    {
        internal ShortcutBinding Binding => key;
        internal int Released { get; private set; }
        public override void Dispose() => Released++;
        internal void Fire() => callback();
    }

    internal async Task VerifyShortcutLifecycle(string output)
    {
        string original = Portable.Data;
        if (Path.GetFullPath(original) != Path.GetFullPath(Path.Combine(output,"env","data")) ||
            canReactivate || tray != null || registered.Count != 0 ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
            throw new IOException("Detached shortcut checks only");
        string part = Environment.GetEnvironmentVariable("FLYPIN_SHORTCUT_PART") ?? "all";
        if (part is not ("all" or "fresh" or "legacy" or "rebind" or "disable"))
            throw new ArgumentException("Unknown shortcut part");
        try
        {
            foreach (string phase in new[] {"fresh","legacy","rebind","disable"})
            {
                if (part != "all" && phase != part) continue;
                Portable.Data = Directory.CreateDirectory(Path.Combine(output,phase,"env","data")).FullName;
                const string legacy = """
                    <Preferences><Hotkeys>1</Hotkeys><CaptureKey>Ctrl+Shift+K</CaptureKey>
                    <PinKey/><DelayKey>Alt+D4</DelayKey><RestoreKey>Control+D9</RestoreKey>
                    <ClosePinsKey/><CopyKey>Ctrl+Alt+C</CopyKey><Delay>7</Delay>
                    <CaptureSetup><DelaySeconds>2.4</DelaySeconds></CaptureSetup></Preferences>
                    """;
                string xml = Path.Combine(Portable.Data,"settings.xml");
                if (phase=="legacy") File.WriteAllText(xml,legacy);
                if (phase=="disable") File.WriteAllText(xml,legacy.Replace("<Hotkeys>1","<Hotkeys>0"));
                var owner = new SaveWindow();
                var all = new List<LifecycleKey>();
                var events = new List<int>();
                var busy = new HashSet<ShortcutBinding>();
                ShortcutBinding KeyFor(string chord) => ShortcutBinding.Parse(chord)!.Value;
                LifecycleKey Active(string chord) => (LifecycleKey)owner.registered[KeyFor(chord)];
                bool Local(Key key, KeyModifiers modifiers=0) =>
                    owner.TryLocalShortcut(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=key,KeyModifiers=modifiers });
                owner.bindShortcut = (_,key,callback) =>
                {
                    if (busy.Contains(key)) throw new InvalidOperationException("Fake reserved chord");
                    var item = new LifecycleKey(key,callback);
                    all.Add(item);
                    return item;
                };
                // Allow just the real delay setup window, never a screen grab.
                owner.interceptShortcut = index => { events.Add(index); return true; };
                owner.canReactivate = true;
                if (phase == "fresh") busy.Add(KeyFor("F1"));
                try
                {
                    owner.SetupShortcut(owner:true,portal:false);
                    if (phase=="fresh")
                    {
                        var trayMenu = owner.BuildClassicTrayMenu();
                        var conflict = trayMenu.Items.OfType<NativeMenuItem>().Single(i=>i.Header?.Contains("已被占用")==true);
                        Check(owner.GlobalF1.IsChecked==true && owner.PauseFullscreen.IsChecked==false &&
                            owner.bindings.Count==5 && owner.bindings[KeyFor("F1")]==0 && owner.bindings[KeyFor("Alt+1")]==2 &&
                            owner.bindings[KeyFor("Ctrl+2")]==1 && owner.bindings[KeyFor("Ctrl+3")]==3 &&
                            owner.bindings[KeyFor("Alt+2")]==4 && !owner.bindings.ContainsValue(5),
                            "F01-01 empty resident profile enables the original five shortcuts and leaves copy unbound");
                        Check(conflict.IsVisible && conflict.Header!.Contains("F1") && owner.shortcutError!.Contains("自动重试") &&
                            owner.fullscreenTimer.IsEnabled && owner.GlobalF1.Content?.ToString()?.Contains("冲突")==true,
                            "F01-01 startup conflict visible in tray and editor, automatic retry scheduled");
                        Check(Local(Key.F1) && events.SequenceEqual([0]),"F01-01 conflicted capture has a single editor fallback");
                        busy.Clear();
                        owner.RefreshShortcut();
                        Check(owner.registered.Count==4,"F01-01 background retry respects the conflict interval");
                        owner.retryAt = 0;
                        owner.RefreshShortcut();
                        Active("F1").Fire();
                        Check(!conflict.IsVisible && owner.shortcutError==null && !owner.fullscreenTimer.IsEnabled &&
                            Local(Key.F1) && events.SequenceEqual([0,0]),
                            "F01-01 automatic recovery clears status and suppresses duplicate local dispatch");
                    }
                    else if (phase=="legacy")
                    {
                        Check(owner.GlobalF1.IsChecked==true && owner.registered.Count==4 &&
                            owner.bindings[KeyFor("Ctrl+9")]==3 && owner.bindings[KeyFor("Ctrl+Alt+C")]==5 &&
                            !Local(Key.F1) && !Local(Key.D1,KeyModifiers.Alt) && !Local(Key.D2,KeyModifiers.Control),
                            "F01-01 legacy D-digit aliases, empty slots and changed keys supersede old local defaults");
                        Active("Ctrl+Shift+K").Fire();
                        Active("Ctrl+Alt+C").Fire();
                        Check(events.SequenceEqual([0,5]),"F01-01 capture and capture-copy keep separate dispatch paths");
                        owner.interceptShortcut = index => { events.Add(index); return index!=2; };
                        Active("Alt+4").Fire();
                        owner.interceptShortcut = index => { events.Add(index); return true; };
                        for (int i=0; i<120 && !app.Windows.Any(w=>w.Title=="自定义截图" && w.IsVisible); i++) await Task.Delay(15);
                        var dialog = app.Windows.Single(w=>w.Title=="自定义截图" && w.IsVisible);
                        dialog.UpdateLayout();
                        var delay = dialog.GetVisualDescendants().OfType<TextBox>().Single(b=>b.Name=="captureDelay");
                        Active("Alt+4").Fire();
                        Check(owner.capturing && events.SequenceEqual([0,5,2]) &&
                            decimal.Parse(delay.Text!,CultureInfo.CurrentCulture)==2.4m &&
                            app.Windows.Count(w=>w.Title=="自定义截图" && w.IsVisible)==1,
                            "F01-01 rebound delay opens one setup using old fractional value; repeat cannot recapture dialog");
                        dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="cancelCustomCapture")
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        for (int i=0; i<120 && owner.capturing; i++) await Task.Delay(15);
                        Check(!owner.capturing && owner.CaptureDialog==null && File.ReadAllText(xml)==legacy &&
                            !File.Exists(Path.Combine(Portable.Data,"capture-setup.json")) &&
                            !File.Exists(Path.Combine(Portable.Data,ShortcutProfile.FileName)),
                            "F01-01 cancelled legacy delay leaves session idle and both source and new settings untouched");
                    }
                    else if (phase=="rebind")
                    {
                        var old = Active("F1");
                        string[] next = ["Ctrl+Shift+K","Ctrl+2","Alt+1","Ctrl+3","Alt+2","Ctrl+Alt+C"];
                        busy.Add(KeyFor(next[5]));
                        bool rejected=false;
                        try { owner.ApplyBindings(next); }
                        catch (IOException ex) { rejected=ex.Message.Contains(next[5]); }
                        var abandoned = all.Last();
                        abandoned.Fire();
                        old.Fire();
                        Check(rejected && abandoned.Released==1 && abandoned.Binding==KeyFor(next[0]) &&
                            old.Released==0 && events.SequenceEqual([0]) && !File.Exists(Path.Combine(Portable.Data,ShortcutProfile.FileName)),
                            "F01-01 later conflict releases staged chords, old key stays live and no draft reaches disk");
                        busy.Clear();
                        string path = Path.Combine(Portable.Data,ShortcutProfile.FileName);
                        Directory.CreateDirectory(path);
                        bool failed=false;
                        try { owner.ApplyBindings(next); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed=true; }
                        finally { Directory.Delete(path); }
                        Check(failed && Active("F1")==old && all.TakeLast(2).All(k=>k.Released==1) &&
                            !Directory.EnumerateFiles(Portable.Data,"*.tmp").Any(),
                            "F01-01 settings write failure rolls back new registrations and clears temporary file");
                        owner.ApplyBindings(next);
                        var first = Active(next[0]);
                        var second = Active(next[2]);
                        old.Fire();
                        first.Fire();
                        Check(events.SequenceEqual([0,0]) && old.Released==1 && !Local(Key.F1) &&
                            ShortcutProfile.Read(Portable.Data).SequenceEqual(next),
                            "F01-01 successful rebind persists and ignores the retired registration callback");
                        (next[0],next[2])=(next[2],next[0]);
                        int before = all.Count;
                        owner.ApplyBindings(next);
                        first.Fire(); second.Fire();
                        Check(all.Count==before && events.SequenceEqual([0,0,2,0]) && first.Released==0 && second.Released==0,
                            "F01-01 swap capture and delay without regrabbing or keeping stale actions");
                    }
                    else
                    {
                        Check(owner.GlobalF1.IsChecked==false && all.Count==0,
                            "F01-01 legacy disabled profile starts without reserving defaults");
                        owner.ApplyBindings(["F6","","Alt+6","","",""]);
                        Check(all.Count==0 && !Local(Key.F1) && Local(Key.F6) && !Local(Key.F6,KeyModifiers.Shift) &&
                            events.SequenceEqual([0]),"F01-01 disabled global edits retain only matching local fallback");
                        owner.GlobalF1.IsChecked=true;
                        var current = Active("F6");
                        owner.GlobalF1.IsChecked=false;
                        current.Fire();
                        Check(current.Released==1 && events.Count==1 && File.ReadAllText(Path.Combine(Portable.Data,"global-f1"))=="0",
                            "F01-01 disabling rejects queued presses and persists the off choice");
                    }
                }
                finally
                {
                    owner.pendingSelection?.Cancel();
                    owner.fullscreenTimer.Stop();
                    owner.ReleaseBindings();
                    owner.canReactivate = false;
                    owner.Close();
                }
            }
        }
        finally { Portable.Data=original; }
    }
}
#endif
