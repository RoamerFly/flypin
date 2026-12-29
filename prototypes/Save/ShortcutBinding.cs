using System.Text.Json;
using Avalonia.Input;
using FlyPin.Core;

namespace FlyPin.Desktop;

// Local editor commands accept the original Ctrl gesture on every desktop.
// System-wide shortcuts are independent and keep the user's exact modifier.
internal static class DesktopKeys
{
    internal static KeyModifiers Primary => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    internal static string Label => OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
    internal static bool Command(KeyEventArgs e, KeyModifiers extra = KeyModifiers.None) =>
        e.KeyModifiers == (KeyModifiers.Control | extra) || e.KeyModifiers == (Primary | extra);

    internal static void AddMacCommand(Avalonia.Controls.Window owner, Avalonia.Controls.Button button, Key key)
    {
        if (!OperatingSystem.IsMacOS()) return;
        owner.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != key || e.KeyModifiers != KeyModifiers.Meta ||
                !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible || SaveWindow.IsCompositionKey(e)) return;
            e.Handled = true;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        };
    }
}

// Modifiers use the Windows bit positions internally, translated at registration.
internal readonly record struct ShortcutBinding(string Key, uint Mods)
{
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private static readonly uint[] MacCodes = [
        0,11,8,2,14,3,5,4,34,38,40,37,46,45,31,35,12,15,1,17,32,9,13,7,16,6,
        29,18,19,20,21,23,22,26,28,25
    ];
    private static readonly uint[] Functions = [122,120,99,118,96,97,98,100,101,109,103,111,105,107,113,106,64,79,80,90];
    private static readonly uint[] MacPad = [82,83,84,85,86,87,88,89,91,92];
    // Carbon key code 0 is A. Keep unmapped Windows keys in the profile
    // without ever grabbing A (or X11 AnyKey) on a different desktop.
    internal const uint NoMacKey = uint.MaxValue;
    private static (uint Mac,uint X) NativeKeys(uint vk) => vk switch
    {
        >= 0x60 and <= 0x69 => (MacPad[vk-0x60], 0xffb0 + vk-0x60),
        >= 0x84 and <= 0x87 => (NoMacKey, 0xffd2 + vk-0x84),
        0x0a => (NoMacKey,0xff0a), 0x0c => (71,0xff0b), 0x13 => (NoMacKey,0xff13),
        0x14 => (57,0xffe5), 0x29 => (NoMacKey,0xff60), 0x2b => (NoMacKey,0xff62),
        0x2d => (114,0xff63), 0x2f => (114,0xff6a), 0x5d => (NoMacKey,0xff67),
        0x6a => (67,0xffaa), 0x6b => (69,0xffab), 0x6c => (95,0xffac),
        0x6d => (78,0xffad), 0x6e => (65,0xffae), 0x6f => (75,0xffaf),
        0x90 => (71,0xff7f), 0x91 => (NoMacKey,0xff14),
        0xa6 => (NoMacKey,0x1008ff26), 0xa7 => (NoMacKey,0x1008ff27),
        0xa8 => (NoMacKey,0x1008ff29), 0xa9 => (NoMacKey,0x1008ff28),
        0xaa => (NoMacKey,0x1008ff1b), 0xab => (NoMacKey,0x1008ff30),
        0xac => (NoMacKey,0x1008ff18), 0xad => (74,0x1008ff12),
        0xae => (73,0x1008ff11), 0xaf => (72,0x1008ff13),
        0xb0 => (NoMacKey,0x1008ff17), 0xb1 => (NoMacKey,0x1008ff16),
        0xb2 => (NoMacKey,0x1008ff15), 0xb3 => (NoMacKey,0x1008ff14),
        0xb4 => (NoMacKey,0x1008ff19), 0xb5 => (NoMacKey,0x1008ff32),
        0xba => (41,';'), 0xbb => (24,'='), 0xbc => (43,','), 0xbd => (27,'-'),
        0xbe => (47,'.'), 0xbf => (44,'/'), 0xc0 => (50,'\u0060'),
        0xdb => (33,'['), 0xdc => (42,'\\'), 0xdd => (30,']'), 0xde => (39,'\''),
        0xe2 => (10,'<'),
        _ => (NoMacKey,0)
    };
    private static readonly Dictionary<string,(uint Win,uint Mac,uint X)> Other = new() {
        ["SPACE"]=(32,49,0x20), ["PRINTSCREEN"]=(44,105,0xff61), ["HOME"]=(36,115,0xff50),
        ["END"]=(35,119,0xff57), ["PAGEUP"]=(33,116,0xff55), ["PAGEDOWN"]=(34,121,0xff56),
        ["UP"]=(38,126,0xff52), ["DOWN"]=(40,125,0xff54), ["LEFT"]=(37,123,0xff51),
        ["RIGHT"]=(39,124,0xff53), ["DELETE"]=(46,117,0xffff), ["BACK"]=(8,51,0xff08),
        ["TAB"]=(9,48,0xff09), ["ENTER"]=(13,36,0xff0d), ["ESCAPE"]=(27,53,0xff1b)
    };

    // Windows 1.0.1 saved System.Windows.Forms.Keys names in settings.xml.
    // Normalize alternate spellings before using a binding as a dictionary key.
    private static string WindowsName(string key) => key switch
    {
        "CAPITAL" => "CAPSLOCK", "HANGUELMODE" or "HANGULMODE" => "KANAMODE",
        "KANJIMODE" => "HANJAMODE", "IMEACEEPT" => "IMEACCEPT",
        "OEM1" => "OEMSEMICOLON", "OEM2" => "OEMQUESTION", "OEM3" => "OEMTILDE",
        "OEM4" => "OEMOPENBRACKETS", "OEM5" => "OEMPIPE", "OEM6" => "OEMCLOSEBRACKETS",
        "OEM7" => "OEMQUOTES", "OEM102" => "OEMBACKSLASH",
        _ => key
    };

    // Only WinForms' named main keys (8..254, excluding ShiftKey, ControlKey
    // and Menu). Never reinterpret a raw number as an Avalonia enum ordinal.
    private static uint WindowsCode(string key) => key switch
    {
        "LINEFEED" => 0x0A, "CLEAR" => 0x0C, "PAUSE" => 0x13, "CAPSLOCK" => 0x14,
        "KANAMODE" => 0x15, "JUNJAMODE" => 0x17, "FINALMODE" => 0x18, "HANJAMODE" => 0x19,
        "IMECONVERT" => 0x1C, "IMENONCONVERT" => 0x1D, "IMEACCEPT" => 0x1E, "IMEMODECHANGE" => 0x1F,
        "SELECT" => 0x29, "PRINT" => 0x2A, "EXECUTE" => 0x2B, "INSERT" => 0x2D, "HELP" => 0x2F,
        "LWIN" => 0x5B, "RWIN" => 0x5C, "APPS" => 0x5D, "SLEEP" => 0x5F,
        ['N','U','M','P','A','D',>= '0' and <= '9'] => (uint)(0x60 + key[^1] - '0'),
        "MULTIPLY" => 0x6A, "ADD" => 0x6B, "SEPARATOR" => 0x6C, "SUBTRACT" => 0x6D,
        "DECIMAL" => 0x6E, "DIVIDE" => 0x6F,
        "F21" => 0x84, "F22" => 0x85, "F23" => 0x86, "F24" => 0x87,
        "NUMLOCK" => 0x90, "SCROLL" => 0x91,
        "LSHIFTKEY" => 0xA0, "RSHIFTKEY" => 0xA1, "LCONTROLKEY" => 0xA2, "RCONTROLKEY" => 0xA3,
        "LMENU" => 0xA4, "RMENU" => 0xA5,
        "BROWSERBACK" => 0xA6, "BROWSERFORWARD" => 0xA7, "BROWSERREFRESH" => 0xA8, "BROWSERSTOP" => 0xA9,
        "BROWSERSEARCH" => 0xAA, "BROWSERFAVORITES" => 0xAB, "BROWSERHOME" => 0xAC,
        "VOLUMEMUTE" => 0xAD, "VOLUMEDOWN" => 0xAE, "VOLUMEUP" => 0xAF,
        "MEDIANEXTTRACK" => 0xB0, "MEDIAPREVIOUSTRACK" => 0xB1, "MEDIASTOP" => 0xB2,
        "MEDIAPLAYPAUSE" => 0xB3, "LAUNCHMAIL" => 0xB4, "SELECTMEDIA" => 0xB5,
        "LAUNCHAPPLICATION1" => 0xB6, "LAUNCHAPPLICATION2" => 0xB7,
        "OEMSEMICOLON" => 0xBA, "OEMPLUS" => 0xBB, "OEMCOMMA" => 0xBC, "OEMMINUS" => 0xBD,
        "OEMPERIOD" => 0xBE, "OEMQUESTION" => 0xBF, "OEMTILDE" => 0xC0,
        "OEMOPENBRACKETS" => 0xDB, "OEMPIPE" => 0xDC, "OEMCLOSEBRACKETS" => 0xDD,
        "OEMQUOTES" => 0xDE, "OEM8" => 0xDF, "OEMBACKSLASH" => 0xE2,
        "PROCESSKEY" => 0xE5, "PACKET" => 0xE7,
        "ATTN" => 0xF6, "CRSEL" => 0xF7, "EXSEL" => 0xF8, "ERASEEOF" => 0xF9, "PLAY" => 0xFA,
        "ZOOM" => 0xFB, "NONAME" => 0xFC, "PA1" => 0xFD, "OEMCLEAR" => 0xFE,
        _ => 0
    };

    internal (uint Win,uint Mac,uint X) Codes
    {
        get
        {
            if (Other.TryGetValue(Key,out var code)) return code;
            if (Key.Length == 1 && Letters.IndexOf(Key[0]) is int i && i >= 0)
                return (Key[0],MacCodes[i],char.ToLowerInvariant(Key[0]));
            if (Key.StartsWith('F') && int.TryParse(Key.AsSpan(1),out int n) && n >= 1 && n <= 20 && Key == $"F{n}")
                return ((uint)(111+n),Functions[n-1],(uint)(0xffbd+n));
            uint vk = WindowsCode(Key);
            if (vk != 0)
            {
                var (mac,x) = NativeKeys(vk);
                return (vk,mac,x);
            }
            throw new InvalidDataException("不支持的按键：" + Key);
        }
    }

    internal bool HasNativeCode => OperatingSystem.IsWindows() ||
        (OperatingSystem.IsMacOS() ? Codes.Mac != NoMacKey : Codes.X != 0);

    internal bool Matches(KeyEventArgs e)
    {
        var name = Key.Length == 1 && char.IsDigit(Key[0]) ? "D" + Key : Key;
        if (OperatingSystem.IsWindows())
            name = name switch
            {
                "LSHIFTKEY" => "LeftShift", "RSHIFTKEY" => "RightShift",
                "LCONTROLKEY" => "LeftCtrl", "RCONTROLKEY" => "RightCtrl",
                "LMENU" => "LeftAlt", "RMENU" => "RightAlt", "PROCESSKEY" => "ImeProcessed",
                _ => name
            };
        if (!Enum.TryParse<Avalonia.Input.Key>(name,true,out var key) || e.Key != key) return false;
        var modifiers = KeyModifiers.None;
        if ((Mods & 1) != 0) modifiers |= KeyModifiers.Alt;
        if ((Mods & 2) != 0) modifiers |= KeyModifiers.Control;
        if ((Mods & 4) != 0) modifiers |= KeyModifiers.Shift;
        if ((Mods & 8) != 0) modifiers |= KeyModifiers.Meta;
        return e.KeyModifiers == modifiers;
    }

    internal static ShortcutBinding? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        uint mods = 0;
        string? key = null;
        foreach (var part in text.ToUpperInvariant().Split('+',StringSplitOptions.TrimEntries))
        {
            uint bit = part switch { "CTRL" or "CONTROL" => 2u, "ALT" or "OPTION" => 1u,
                "SHIFT" => 4u, "WIN" or "CMD" or "META" => 8u, _ => 0u };
            if (bit != 0)
            {
                if ((mods & bit) != 0) throw new InvalidDataException("修饰键重复。");
                mods |= bit;
            }
            else
            {
                if (key != null || part == "") throw new InvalidDataException("每项只能填写一个主键。");
                // WinForms accepts D0–D9 in addition to bare top-row digits.
                key = part switch { ['D', >= '0' and <= '9'] => part[1..],
                    "SNAPSHOT" => "PRINTSCREEN", "RETURN" => "ENTER", "ESC" => "ESCAPE",
                    "PRIOR" => "PAGEUP", "NEXT" => "PAGEDOWN", _ => part };
            }
        }
        if (key == null) throw new InvalidDataException("快捷键缺少主键。");
        key = WindowsName(key);
        var binding = new ShortcutBinding(key,mods);
        _ = binding.Codes;
        return binding;
    }

    public override string ToString() => ((Mods & 2) != 0 ? "Ctrl+" : "") + ((Mods & 1) != 0 ? "Alt+" : "") +
        ((Mods & 4) != 0 ? "Shift+" : "") + ((Mods & 8) != 0 ? (OperatingSystem.IsMacOS() ? "Cmd+" : "Win+") : "") + Key;
}

internal static class ShortcutProfile
{
    internal static readonly string[] Labels = ["截图","贴出剪贴板内容","自定义 / 延时截图","恢复上次关闭的贴图","关闭全部贴图","截图并复制"];
    private static readonly string[] Fields = ["CaptureKey","PinKey","DelayKey","RestoreKey","ClosePinsKey","CopyKey"];
    internal static readonly string[] Defaults = ["F1","Ctrl+2","Alt+1","Ctrl+3","Alt+2",""];
    internal const string FileName = "shortcuts.json";

    internal static Dictionary<ShortcutBinding,int> Parse(string[] values)
    {
        if (values.Length != Fields.Length) throw new InvalidDataException("快捷键设置不完整。");
        var bindings = new Dictionary<ShortcutBinding,int>();
        for (int i = 0; i < values.Length; i++)
        {
            if (ShortcutBinding.Parse(values[i]) is not { } chord) continue;
            if (!bindings.TryAdd(chord,i))
                throw new InvalidDataException($"{chord} 同时用于“{Labels[bindings[chord]]}”和“{Labels[i]}”。");
        }
        return bindings;
    }

    internal static string[] Read(string data)
    {
        try
        {
            using var input = File.OpenRead(Path.Combine(data,FileName));
            if (input.Length > 4096) throw new InvalidDataException("快捷键文件过大。");
            return JsonSerializer.Deserialize<string[]>(input) ?? throw new InvalidDataException();
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        var prefs = LegacyPreferences.Load(data);
        return Fields.Select((key,i) => prefs.Value(key) ?? Defaults[i]).ToArray();
    }

    internal static void Write(string data,string[] values)
    {
        Directory.CreateDirectory(data);
        var path = Path.Combine(data,FileName);
        string temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(values));
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }
}
