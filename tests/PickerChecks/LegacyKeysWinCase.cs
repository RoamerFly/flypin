#if CLASSIC_NATIVE
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using FlyPin.Core;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class LegacyKeyReceiver(Action deliver) : GlobalShortcut
    {
        internal void Fire() => deliver();
        public override void Dispose() { }
    }

    internal async Task CheckLegacyKeysWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string original = Portable.Data;
        if (app.MainWindow != this || !workbench || IsVisible || tray != null || registered.Count != 0 ||
            canReactivate || source != null || original != Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(original).Any())
            throw new IOException("Legacy shortcut checks require a clean private profile");
        string[] all = ["names","aliases","profile"];
        var groups = Environment.GetEnvironmentVariable("FLYPIN_LEGACY_KEYS_WIN")?.Split(',') ?? all;
        if (groups.Except(all).Any() || groups.Distinct().Count() != groups.Length)
            throw new ArgumentException("Unknown or duplicate FLYPIN_LEGACY_KEYS_WIN case");
        static ShortcutBinding Parse(string name) => ShortcutBinding.Parse(name) ?? throw new IOException(name);
        static KeyEventArgs Local(Key key, KeyModifiers modifiers) => new()
            { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };

        if (groups.Contains("names"))
        {
            // WinForms Keys values admitted by 5aa87bb Preferences.KeyValue,
            // excluding the already supported common keys and aliases.
            int checkedKeys = 0;
            void Series(uint first, string names)
            {
                foreach (var name in names.Split(' '))
                {
                    var binding = Parse("Ctrl+Alt+"+name);
                    if (binding.Codes.Win != first++ || binding.Mods != 3 || Parse(binding.ToString()) != binding)
                        throw new IOException("Incorrect Windows VK for "+name);
                    string local = name switch
                    {
                        "LShiftKey" => "LeftShift", "RShiftKey" => "RightShift",
                        "LControlKey" => "LeftCtrl", "RControlKey" => "RightCtrl",
                        "LMenu" => "LeftAlt", "RMenu" => "RightAlt", "ProcessKey" => "ImeProcessed",
                        _ => name
                    };
                    // Avalonia has no Packet key. VK_PACKET has no synthetic local fallback.
                    if (name != "Packet" && !binding.Matches(Local(Enum.Parse<Key>(local,true),KeyModifiers.Control|KeyModifiers.Alt)))
                        throw new IOException("Incorrect local shortcut "+name);
                    checkedKeys++;
                }
            }
            Series(0x0A,"LineFeed"); Series(0x0C,"Clear"); Series(0x13,"Pause CapsLock KanaMode");
            Series(0x17,"JunjaMode FinalMode HanjaMode"); Series(0x1C,"IMEConvert IMENonconvert IMEAccept IMEModeChange");
            Series(0x29,"Select Print Execute"); Series(0x2D,"Insert"); Series(0x2F,"Help");
            Series(0x5B,"LWin RWin Apps"); Series(0x5F,"Sleep");
            Series(0x60,"NumPad0 NumPad1 NumPad2 NumPad3 NumPad4 NumPad5 NumPad6 NumPad7 NumPad8 NumPad9");
            Series(0x6A,"Multiply Add Separator Subtract Decimal Divide"); Series(0x84,"F21 F22 F23 F24");
            Series(0x90,"NumLock Scroll"); Series(0xA0,"LShiftKey RShiftKey LControlKey RControlKey LMenu RMenu");
            Series(0xA6,"BrowserBack BrowserForward BrowserRefresh BrowserStop BrowserSearch BrowserFavorites BrowserHome");
            Series(0xAD,"VolumeMute VolumeDown VolumeUp MediaNextTrack MediaPreviousTrack MediaStop MediaPlayPause");
            Series(0xB4,"LaunchMail SelectMedia LaunchApplication1 LaunchApplication2");
            Series(0xBA,"OemSemicolon Oemplus Oemcomma OemMinus OemPeriod OemQuestion Oemtilde");
            Series(0xDB,"OemOpenBrackets OemPipe OemCloseBrackets OemQuotes Oem8");
            Series(0xE2,"OemBackslash"); Series(0xE5,"ProcessKey"); Series(0xE7,"Packet");
            Series(0xF6,"Attn Crsel Exsel EraseEof Play Zoom NoName Pa1 OemClear");
            Check(Parse("B").Codes.Win == 0x42 && Parse("7").Codes.Win == 0x37 &&
                Parse("Shift+D7").Matches(Local(Key.D7,KeyModifiers.Shift)) &&
                !Parse("NumPad7").Matches(Local(Key.D7,0)) && !Parse("Packet").Matches(Local(Key.None,0)),
                $"F10 Windows {checkedKeys} additional named VKs, local equivalents where available, explicit bare and Shift-only keys");
        }
        if (groups.Contains("aliases"))
        {
            (string alias,string name)[] aliases =
            [
                ("Capital","CapsLock"), ("HanguelMode","KanaMode"), ("HangulMode","KanaMode"),
                ("KanjiMode","HanjaMode"), ("IMEAceept","IMEAccept"),
                ("Oem1","OemSemicolon"), ("Oem2","OemQuestion"), ("Oem3","OemTilde"),
                ("Oem4","OemOpenBrackets"), ("Oem5","OemPipe"), ("Oem6","OemCloseBrackets"),
                ("Oem7","OemQuotes"), ("Oem102","OemBackslash")
            ];
            foreach (var (alias,name) in aliases)
            {
                string a = "Ctrl+"+alias, b = "control+"+name;
                if (Parse(a) != Parse(b)) throw new IOException("Alias mismatch "+a);
                try { ShortcutProfile.Parse([a,"","","","",b]); throw new IOException("Duplicate accepted "+a); }
                catch (InvalidDataException e) when (e.Message.Contains(ShortcutProfile.Labels[0]) &&
                                                     e.Message.Contains(ShortcutProfile.Labels[5])) { }
            }
            foreach (string key in new[] { "ShiftKey","ControlKey","Menu","F25","NumPad10","65","Mouse","None" })
            {
                try { Parse("Ctrl+"+key); throw new IOException("Invalid main key accepted "+key); }
                catch (InvalidDataException) { }
            }
            Check(ShortcutProfile.Parse(["D1","NumPad1","Add","Oemplus","Print","PrintScreen"]).Count == 6,
                $"F10 Windows {aliases.Length} WinForms aliases reject duplicate slots while preserving distinct VKs");
        }
        if (!groups.Contains("profile")) return;
        string legacy = Directory.CreateDirectory(Path.Combine(Root,"旧版 1.0.1","env","data")).FullName;
        string path = Path.Combine(legacy,"settings.xml");
        const string xml = """
            <Preferences><Hotkeys>true</Hotkeys><CaptureKey>Ctrl+Insert</CaptureKey><PinKey>Alt+NumPad2</PinKey>
            <DelayKey>F24</DelayKey><RestoreKey>Ctrl+Oem102</RestoreKey><ClosePinsKey>B</ClosePinsKey>
            <CopyKey>Shift+D7</CopyKey></Preferences>
            """;
        string[] expected = ["Ctrl+Insert","Alt+NumPad2","F24","Ctrl+Oem102","B","Shift+D7"];
        File.WriteAllText(path,xml);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transfer = new ProfileTransfer(original);
        using (var draft = transfer.Begin())
        {
            await StageProfile(draft,legacy,original,true,false,false,limit.Token);
            draft.Queue();
        }
        transfer.Activate();
        Check(!transfer.Pending && ShortcutProfile.Read(original).SequenceEqual(expected) &&
            File.ReadAllText(Path.Combine(original,"global-f1")) == "1",
            "F10 Windows six-slot XML migration preserved explicit key names and enabled flag");
        try
        {
            foreach (string profile in new[] { legacy, original })
            {
                Portable.Data = profile;
                var calls = new List<int>();
                var owner = new SaveWindow();
                owner.bindShortcut = (_,_,deliver) => new LegacyKeyReceiver(deliver);
                owner.interceptShortcut = action => { calls.Add(action); return true; };
                owner.canReactivate = true;
                try
                {
                    owner.SetupShortcut(owner:true,portal:false);
                    if (owner.registered.Count != 6 || owner.GlobalF1.IsChecked != true)
                        throw new IOException("Lost bindings on profile load "+profile);
                    (Key key, KeyModifiers mods)[] local =
                    [
                        (Key.Insert,KeyModifiers.Control), (Key.NumPad2,KeyModifiers.Alt), (Key.F24,0),
                        (Key.OemBackslash,KeyModifiers.Control), (Key.B,0), (Key.D7,KeyModifiers.Shift)
                    ];
                    for (int i=0; i<6; i++)
                    {
                        var binding = Parse(expected[i]);
                        if (owner.bindings[binding] != i || !owner.TryLocalShortcut(Local(local[i].key,local[i].mods)) ||
                            calls.Count != i) throw new IOException("Incorrect or repeated local handoff "+expected[i]);
                        ((LegacyKeyReceiver)owner.registered[binding]).Fire();
                    }
                    Check(calls.SequenceEqual(Enumerable.Range(0,6)), "F10 Windows "+
                        (profile == legacy ? "direct legacy XML" : "migrated desktop profile")+" six mapped commands exactly once");
                    if (profile == original)
                    {
                        string[] next = ["Z","9","Shift+J","F21","NumPad1","Ctrl+Oem1"];
                        owner.ApplyBindings(next);
                        Check(ShortcutProfile.Read(original).SequenceEqual(next) && owner.registered.Count == 6 &&
                            owner.bindings[Parse("Ctrl+OemSemicolon")] == 5,
                            "F10 Windows explicit rebinding persisted letters, numbers, F21, keypad and OEM alias");
                    }
                }
                finally
                {
                    owner.fullscreenTimer.Stop();
                    owner.ReleaseBindings();
                    owner.canReactivate = false;
                    owner.Close();
                }
            }
            Check(File.ReadAllText(path) == xml && Directory.EnumerateFileSystemEntries(legacy).SequenceEqual([path]),
                "F10 legacy XML source unchanged and no new desktop settings in the source directory");
        }
        finally { Portable.Data = original; }
    }
}
#endif
