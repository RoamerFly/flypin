using System.Text.Json;
using Avalonia.Input;
using FlyPin.Core;

namespace FlyPin.Desktop;

// Modifiers use the Windows bit positions internally, translated at registration.
internal readonly record struct ShortcutBinding(string Key, uint Mods)
{
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private static readonly uint[] MacCodes = [
        0,11,8,2,14,3,5,4,34,38,40,37,46,45,31,35,12,15,1,17,32,9,13,7,16,6,
        29,18,19,20,21,23,22,26,28,25
    ];
    private static readonly uint[] Functions = [122,120,99,118,96,97,98,100,101,109,103,111,105,107,113,106,64,79,80,90];
    private static readonly Dictionary<string,(uint Win,uint Mac,uint X)> Other = new() {
        ["SPACE"]=(32,49,0x20), ["PRINTSCREEN"]=(44,105,0xff61), ["HOME"]=(36,115,0xff50),
        ["END"]=(35,119,0xff57), ["PAGEUP"]=(33,116,0xff55), ["PAGEDOWN"]=(34,121,0xff56),
        ["UP"]=(38,126,0xff52), ["DOWN"]=(40,125,0xff54), ["LEFT"]=(37,123,0xff51),
        ["RIGHT"]=(39,124,0xff53), ["DELETE"]=(46,117,0xffff), ["BACK"]=(8,51,0xff08),
        ["TAB"]=(9,48,0xff09), ["ENTER"]=(13,36,0xff0d), ["ESCAPE"]=(27,53,0xff1b)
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
            throw new InvalidDataException("不支持的按键：" + Key);
        }
    }

    internal bool Matches(KeyEventArgs e)
    {
        var name = Key.Length == 1 && char.IsDigit(Key[0]) ? "D" + Key : Key;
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
        var binding = new ShortcutBinding(key,mods);
        _ = binding.Codes;
        if ((mods & 11) == 0 && key.Length == 1)
            throw new InvalidDataException("字母或数字需要配合 Ctrl、Alt 或系统键。");
        if (mods == 0 && key == "F8") throw new InvalidDataException("F8 用于录屏暂停，请更换快捷键。");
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
