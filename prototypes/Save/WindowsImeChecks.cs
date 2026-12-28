using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

// Only run on a dedicated, unlocked desktop with Microsoft Pinyin in Chinese mode.
internal static class WindowsImeKeys
{
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern short GetKeyState(int key);
    [DllImport("user32")] private static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint info);

    internal static async Task Type(Window owner, TextBox field, string keys)
    {
        foreach (char key in keys)
        {
            if (!owner.IsActive || !field.IsFocused || owner.TryGetPlatformHandle()?.Handle != GetForegroundWindow() ||
                new[] { 16,17,18,91,92 }.Any(k=>GetAsyncKeyState(k)<0) || (GetKeyState(20)&1)!=0)
                throw new IOException("Foreground, focus or modifiers changed. Input stopped.");
            byte code=checked((byte)key);
            byte scan=(byte)MapVirtualKeyW(code,0);
            // Enter submits the question. The multiline IME fixture inserts
            // its line break with Shift+Enter, like the classic chat editor.
            bool shift = key == '\r' && field.AcceptsReturn;
            byte shiftScan=(byte)MapVirtualKeyW(16,0);
            if (shift) keybd_event(16,shiftScan,0,0);
            try
            {
                keybd_event(code,scan,0,0);
                keybd_event(code,scan,2,0);
            }
            finally { if (shift) keybd_event(16,shiftScan,2,0); }
            await Task.Delay(110);
        }
        await Task.Delay(320);
    }

    internal static async Task CheckText(Window owner, TextBox field, bool multiline)
    {
        owner.Activate();
        field.Focus();
        await Task.Delay(550);
        if (!owner.IsActive || owner.TryGetPlatformHandle()?.Handle != GetForegroundWindow())
            throw new IOException("Test window is not in the foreground. Use an unlocked, idle desktop.");
        await Type(owner,field,"NIHAO ");
        if (field.Text!="你好") throw new IOException("Pinyin did not commit 你好. Check the active input method.");
        await Type(owner,field,"CE\u001b");
        if (field.Text!="你好") throw new IOException("Escape did not dismiss composition");
        await Type(owner,field,multiline ? "\rZHONGGUO " : "ZHONGGUO ");
        if (field.Text?.ReplaceLineEndings("\n")!=(multiline ? "你好\n中国" : "你好中国"))
            throw new IOException("Pinyin commit after cancellation failed");
    }
}

public partial class QuestionWindow
{
    internal async Task CheckWindowsDraft(ushort port)
    {
        await WindowsImeKeys.CheckText(this,Draft,true);
        connection=ChatConnection.Create($"http://127.0.0.1:{port}/ime","fixture","");
        var sending=SubmitAsync();
        await WindowsImeKeys.Type(this,Draft,"NIHAO ");
        if (Draft.Text!="你好" || running==null) throw new IOException("Lost input during response");
        QueueDraft(null,new RoutedEventArgs());
        await sending.WaitAsync(TimeSpan.FromSeconds(15));
        if (history.Count!=2 || queue.Count!=0 || !pages[^1].EndsWith("reply2\n\n"))
            throw new IOException("Queued Pinyin question failed");
    }
}

public partial class SaveWindow
{
    internal async Task CheckWindowsIme(string output)
    {
        if (!OperatingSystem.IsWindows() ||
            !ushort.TryParse(Environment.GetEnvironmentVariable("FLYPIN_TEST_PINYIN_PORT"),out var port) || port==0)
            throw new IOException("Missing Windows IME fixture");
        Folder.Text=output;
        Stem.Clear();
        await WindowsImeKeys.CheckText(this,Stem,false);
        var result=WriteImage();
        if (Path.GetFileName(result)!="你好中国.png") throw new IOException("Filename changed");
        AskImage(null,new RoutedEventArgs());
        var window=questions ?? throw new IOException("No question window");
        try { await window.CheckWindowsDraft(port); }
        finally { window.Close(); }
    }
}
