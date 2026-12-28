#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyNestedLayers(string output)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
            !Path.GetFullPath(Portable.Data).StartsWith(Path.GetFullPath(output)+Path.DirectorySeparatorChar) ||
            registered.Count != 0 || capturing) throw new IOException("Detached test host required");

        await RegionPicker.VerifyNestedDrag();
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_NESTED_DRAG") == "1") return;
        var values = (string[])ShortcutProfile.Defaults.Clone();
        values[0] = "";
        bindings = ShortcutProfile.Parse(values);
        using (var disabled = CreateSelectionLayers())
            Check(disabled.Label == null && !disabled.Matches(new() { Key = Key.F1 }),"F01-34 disabled capture has no implicit F1");

        values[0] = "Ctrl+Shift+A";
        bindings = ShortcutProfile.Parse(values);
        capturing = true;
        try
        {
            using var local = CreateSelectionLayers();
            await RegionPicker.VerifyNestedSession(app,local,null);
            Check(pushLayer == null,"F01-34 accepted selection detaches nested callback");
            // Emulate a registered hotkey callback, without acquiring a system shortcut.
            using var global = new RegionPicker.Layers(command => pushLayer = command,
                ShortcutBinding.Parse("Alt+4"), () => true);
            await RegionPicker.VerifyNestedSession(app,global,() => InvokeShortcut(0));
            Check(pushLayer == null && registered.Count == 0,"F01-34 cancelled session detached, no system shortcuts registered");
        }
        finally { capturing = false; }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task VerifyNestedDrag()
    {
        using var source = new Avalonia.Media.Imaging.RenderTargetBitmap(new(900,600),new Vector(96,96));
        using var layers = new Layers(_=>{});
        using var pointer = new Pointer(217,PointerType.Mouse,true);
        var picker = new RegionPicker(source,_=>throw new IOException("Premature delivery")) {
            Focusable=true, picked=_=>{}, regionAction=_=>{}, toolbarOnRelease=false
        };
        var host = new Window { Width=900, Height=600, Content=picker.Surface(), WindowDecorations=WindowDecorations.None };
        host.Show();
        try
        {
            await Task.Delay(80);
            host.UpdateLayout();
            RegionPicker current = picker;
            void Display(RegionPicker value)
            {
                current = value;
                host.Content = value.Surface();
                host.UpdateLayout();
            }
            void Nest(Point a, Point b)
            {
                var down = new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed);
                var move = new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other);
                picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,host,picker.TranslatePoint(a,host)!.Value,1,down,0,1));
                picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,host,picker.TranslatePoint(b,host)!.Value,2,move,0));
                if (pointer.Captured != picker || picker.anchor == null && picker.moving == null)
                    throw new IOException("Synthetic pointer did not begin dragging");
                layers.Push(picker,_=>{},Display);
                if (current.depth != 1 || pointer.Captured != null || picker.anchor != null || picker.moving != null)
                    throw new IOException("Could not freeze parent drag: " + picker.layerWarning);
                layers.Pop(Display);
            }
            Nest(new(80,100),new(480,360));
            Check(picker.recalled==new PixelRect(80,100,400,260) && picker.Child?.IsVisible==true,
                "F01-34 drag nested before release, parent selected without auto-output");
            Nest(new(200,200),new(240,230));
            Check(picker.recalled==new PixelRect(120,130,400,260) && picker.Child?.IsVisible==true,
                "F01-34 move nested before release, parent retained moved selection");
            Nest(new(520,390),new(600,425));
            Check(picker.recalled==new PixelRect(120,130,480,295) && picker.Child?.IsVisible==true,
                "F01-34 grip nested before release, parent retained resized selection");
        }
        finally { host.Close(); }
    }

    internal static async Task VerifyNestedSession(IClassicDesktopStyleApplicationLifetime app, Layers layers, Action? global)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var frame = new SKBitmap(900,600,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        int selections = 0, switched = 0, delivered = 0;
        var actions = new List<RegionAction>();
        PixelRect start = new(64,56,400,250);
        var task = Select(frame,new(0,0,900,600),switchScreen:_=>switched++,allowCombined:true,
            initial:start,revoked:stop.Token,layers:layers,primary:RegionAction.Pin,picked:_=>selections++,
            annotated:_=>delivered++,action:actions.Add);
        Window? window;
        while ((window = app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域")) == null)
            await Task.Delay(10,stop.Token);
        RegionPicker Active()
        {
            window.UpdateLayout();
            return window.GetVisualDescendants().OfType<RegionPicker>().Single();
        }
        void KeyEvent(Key key, KeyModifiers mods = KeyModifiers.None, bool release = false)
        {
            Active().RaiseEvent(new KeyEventArgs {
                RoutedEvent = release ? KeyUpEvent : KeyDownEvent, Key = key, KeyModifiers = mods
            });
        }
        var root = Active();
        if (global != null)
        {
            KeyEvent(Key.D4, KeyModifiers.Alt);
            Check(root.layerKeyLabel == "Alt+4" && Active() == root,"F01-34 globally registered combination leaves local picker alone");
            global();
            KeyEvent(Key.D4, release:true);
            Check(Active().depth == 1,"F01-34 simulated desktop action enters exactly one layer");
            stop.Cancel();
            Check(await task == null && actions.Count == 0 && selections == 0 && delivered == 0 &&
                !window.IsVisible && layers.Selected == null,"F01-34 revocation unwinds whole stack without publishing");
            return;
        }
        const KeyModifiers chord = KeyModifiers.Control | KeyModifiers.Shift;
        root.UseTool(PinTool.Cover);
        var ink = root.ink!;
        ink.Begin(new(120,120));
        ink.End(new(170,175));
        root.RefreshInk();
        KeyEvent(Key.F1);
        KeyEvent(Key.A,KeyModifiers.Shift);
        Check(root.layerKeyLabel=="Ctrl+Shift+A" && Active()==root && !task.IsCompleted,
            "F01-34 current label, former F1 and partial binding do not nest");
        KeyEvent(Key.A,chord);
        KeyEvent(Key.A,chord);
        KeyEvent(Key.A,release:true);
        var first = Active();
        Check(first.depth==1 && first.picked != null && switched==0,
            $"F01-34 local chord wins over monitor switching, key repeat ignored (depth {first.depth}, shape callback {first.picked != null}, switched {switched}, {root.layerWarning})");
        first.recalled = new(104,90,512,360);
        KeyEvent(Key.A,chord);
        KeyEvent(Key.A,release:true);
        Check(Active().depth==2,"F01-34 next press after keyup creates grandchild");
        KeyEvent(Key.Escape);
        Check(Active()==first && first.recalled==new PixelRect(104,90,512,360) && !task.IsCompleted,
            "F01-34 Escape returns one level and retains selection");
        window.Close();
        Check(window.IsVisible && Active()==root && root.recalled==start && root.inkMode &&
            ink.Tool==PinTool.Cover && ink.Marks.Length==1 && ink.CanUndo && root.Child?.IsVisible==true,
            "F01-34 window close restores original selection, tool, marks, undo and toolbar");
        KeyEvent(Key.A,chord);
        KeyEvent(Key.A,release:true);
        var child = Active();
        child.recalled = start;
        Check(child.ChooseAction(RegionAction.Cancel) && Active()==root && actions.Count==0,
            "F01-34 toolbar cancellation returns to parent without delivery");
        KeyEvent(Key.A,chord);
        KeyEvent(Key.A,release:true);
        PixelRect final = new(92,92,200,184);
        Active().recalled = final;
        KeyEvent(Key.Enter);
        Check(await task == final && actions.SequenceEqual([RegionAction.Pin]) && selections==1 && delivered==1 &&
            !window.IsVisible && layers.Selected?.GetPixel(145,140)==SKColors.Black && frame.GetPixel(145,140)==SKColors.Teal,
            "F01-34 Enter accepts child once with parent marks and inherited action, original unchanged");
    }
}
#endif
