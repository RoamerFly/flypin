#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPinCardCopy(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            pins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Card copy requires a fresh isolated profile and detached workbench");
        string[] all=["text","color"];
        var runs=Environment.GetEnvironmentVariable("FLYPIN_PIN_CARD_COPY")?.Split(',') ?? all;
        if (runs.Except(all).Any() || runs.Distinct().Count()!=runs.Length)
            throw new ArgumentException("Unknown or duplicate card copy case");

        pinSession=new PinSessionSettings(false,false);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(11));
        async Task Card(string input,string expected,params string[] formats)
        {
            var pin=new PinWindow(input,Report);
            try
            {
                AddPin(pin);
                await InkUndoCase.Until(()=>pin.IsVisible && app.Windows.Contains(pin) && pin.Bounds.Width>0,
                    "Card window unavailable",limit.Token);
                pin.CheckCardCommands(expected,formats);
            }
            finally { pin.ExitSession(false); }
        }

        foreach (var run in runs)
        {
            if (run=="text")
            {
                const string mixed="\tFlyPin 图文 123  \r\n\r\n第二行  A/B\t保留\n尾行  \t";
                const string invalid="  rgba(256, 7, 0, 1) \r\n";
                await Card(mixed,mixed);
                await Card(invalid,invalid);
                Check(true,"F04-30 Ctrl+C and original-text menu preserve whitespace, tabs, CRLF, LF and invalid color text");
                continue;
            }

            // Independent fixed vectors for 5aa87bb PinColor.cs:92-111.
            // Round alpha to a byte first: 0.5 -> 128 -> 0.502. Only the
            // outer spaces are removed from the original, never its case.
            await Card(" \tRgBa(36, 138, 121, 0.5) \r\n","RgBa(36, 138, 121, 0.5)",
                "#248A7980","rgba(36, 138, 121, 0.502)","170°, 74%, 54%","hsl(170, 59%, 34%)",
                "74%, 0%, 12%, 46%","0.141, 0.541, 0.475, 0.502");
            await Card("#f80A","#f80A",
                "#FF8800AA","rgba(255, 136, 0, 0.667)","32°, 100%, 100%","hsl(32, 100%, 50%)",
                "0%, 47%, 100%, 0%","1, 0.533, 0, 0.667");
            await Card("hsl(270, 100%, 50%)","hsl(270, 100%, 50%)",
                "#8000FF","rgb(128, 0, 255)","270°, 100%, 100%","hsl(270, 100%, 50%)",
                "50%, 100%, 0%, 0%","0.502, 0, 1, 1");
            await Card("#000","#000",
                "#000000","rgb(0, 0, 0)","0°, 0%, 0%","hsl(0, 0%, 0%)",
                "0%, 0%, 0%, 100%","0, 0, 0, 1");
            Check(true,"F04-30 Ctrl+C and all seven color outputs for mixed-case RGBA, short alpha hex, HSL and black");
        }
    }
}

internal sealed partial class PinWindow
{
    internal void CheckCardCommands(string expected,string[] formats)
    {
        var text=new List<string>();
        int images=0;
        textCopyFixture=text.Add;
        photo=photo with { Copy=(_,_)=>{ images++; return Task.CompletedTask; } };
        string[] labels=["原始值","HEX","RGB","HSV","HSL","CMYK","归一化 RGBA"];
        var commands=((Border)Content!).ContextMenu!.Items.OfType<MenuItem>();
        bool color=formats.Length!=0;
        var parent=commands.Single(item=>item.Header as string==(color?"复制色值":"复制原文"));
        MenuItem[] items=color?parent.Items.OfType<MenuItem>().ToArray():[parent];
        string[] values=[expected,..formats];
        if (items.Length!=values.Length || color && items.Length!=labels.Length ||
            items[0].InputGesture is not { Key:Key.C,KeyModifiers:KeyModifiers.Control })
            throw new IOException("Unexpected card menu or Ctrl+C binding");
        void Delivered(int count,string value,string command)
        {
            if (text.Count!=count || images!=0 || text[^1]!=value)
                throw new IOException($"{command}: expected [{value}], received [{text.LastOrDefault()}], text={text.Count}, image={images}");
        }
        TransformPress(Key.C,KeyModifiers.Control);
        Delivered(1,expected,"Ctrl+C");
        for (int i=0;i<items.Length;i++)
        {
            string name=color?labels[i]+"　"+values[i]:"复制原文";
            var item=items[i];
            if (item.Header as string!=name || !item.IsVisible || !item.IsEnabled)
                throw new IOException($"Expected available [{name}], found [{item.Header}]");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Delivered(i+2,values[i],name);
        }
        if (color) Check(true,"F04-30 "+string.Join(" | ",text.Skip(1)));
    }
}
#endif
