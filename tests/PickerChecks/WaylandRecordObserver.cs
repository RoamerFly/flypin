using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Read the real picker and dialog, including the grant confirmation that
// the offline options fixture intentionally skips. Never issue a command.
internal sealed partial class RegionPicker
{
    private static void ObserveRecording(Window window, RegionPicker? picker)
    {
        if (window is RecordingOptions dialog)
        {
            Log("options opened");
            dialog.Closed += (_,_) => Log("options closed");
            _ = ObserveRecordDialog(dialog);
            return;
        }
        if (picker == null)
        {
            Log($"other-window {window.GetType().Name} {window.Title}");
            if (window is RecordingInkBoard || window.Title=="FlyPin · 快速 MP4")
                _ = ObserveSharedInk(window);
            return;
        }
        if (picker.mediaPrompt != null)
        {
            void Grant(string phase)
            {
                if (picker.recalled is not PixelRect b) return;
                Log($"grant {phase} {picker.selectionSize.Width}x{picker.selectionSize.Height} " +
                    $"{b.X},{b.Y},{b.Width},{b.Height} custom={picker.custom} toolbar={picker.CanChooseAction}");
            }
            Grant("initial");
            window.AddHandler(PointerReleasedEvent, (_,_) => Grant("released"), RoutingStrategies.Bubble,true);
            window.AddHandler(KeyDownEvent, (_,e) => Grant(e.Key.ToString()), RoutingStrategies.Tunnel,true);
            return;
        }
        bool reported = false;
        picker.LayoutUpdated += (_,_) =>
        {
            if (reported || !picker.CanChooseAction || picker.recalled is not { Width:840, Height:330 } ||
                !picker.toolButtons.TryGetValue(RegionAction.Record,out var record) || !record.IsEffectivelyVisible ||
                record.Bounds.Width <= 0 || record.TranslatePoint(new Point(record.Bounds.Width/2,
                    record.Bounds.Height/2),picker) is not Point center) return;
            reported = true;
            var buttons = picker.toolButtons.Where(p => p.Value.IsEffectivelyVisible)
                .OrderBy(p => p.Value.TranslatePoint(default,picker)?.X).Select(p => p.Key);
            Log($"record-button {Math.Round(center.X)} {Math.Round(center.Y)} release={picker.toolbarOnRelease} " +
                $"enabled={record.IsEffectivelyEnabled} text={picker.toolbar.TextButtons} order={string.Join(',',buttons)}");
            record.AddHandler(Button.ClickEvent,(_,_) => Log("record clicked"),RoutingStrategies.Bubble,true);
        };
    }

    private static async Task ObserveSharedInk(Window window)
    {
        bool board = window is RecordingInkBoard;
        string name = board ? "board" : "bar";
        try
        {
            await Task.Delay(330);
            var controls = window.GetVisualDescendants().OfType<Control>().ToArray();
            if (!board)
            {
                var status = controls.OfType<TextBlock>().Single(c=>c.Name=="recordingStatus");
                var save = controls.OfType<Button>().Single(c=>c.Name=="save");
                for (int i=0;i<100 && window.IsVisible && (!save.IsEffectivelyEnabled ||
                    status.Text?.StartsWith("录制中")!=true);i++) await Task.Delay(110);
                if (!save.IsEffectivelyEnabled || !window.IsVisible || status.Text?.StartsWith("录制中")!=true)
                    throw new IOException("Worker not ready "+status.Text);
                await Task.Delay(180);
            }
            Point At(Control c,Point p) => c.TranslatePoint(p,window) ?? throw new IOException("Detached "+c.Name);
            foreach (var button in controls.OfType<Button>().Where(b=>b.IsEffectivelyVisible))
            {
                string? id = board ? AutomationProperties.GetAutomationId(button)
                    : button.Content as string=="标注" ? "draw" : button.Name;
                if (id==null || !(board ? id.StartsWith("ink") : id is "draw" or "save")) continue;
                var at = At(button,new Point(button.Bounds.Width/2,button.Bounds.Height/2));
                Log($"ink button {id} {Math.Round(at.X)} {Math.Round(at.Y)} {Math.Round(button.Bounds.Width)} " +
                    $"{Math.Round(button.Bounds.Height)} enabled={button.IsEffectivelyEnabled} active={button.Classes.Contains("accent")}");
                button.Click += (_,_) => Log($"ink clicked {id}");
            }
            if (board)
            {
                var surface = controls.OfType<Viewbox>().Select(v=>v.Child).OfType<Grid>()
                    .Single(g=>g.Children.Count==3 && g.Children[0] is Image && g.Children[1] is Image);
                var first = At(surface,default);
                var last = At(surface,new Point(surface.Bounds.Width,surface.Bounds.Height));
                Log(FormattableString.Invariant($"ink canvas {first.X} {first.Y} {last.X} {last.Y} {surface.Bounds.Width} {surface.Bounds.Height}"));
                window.AddHandler(KeyDownEvent,(_,e)=>Log($"ink key {e.Key}"),RoutingStrategies.Tunnel,true);
                window.PropertyChanged += (_,e) => {
                    if (e.Property==IsVisibleProperty && !window.IsVisible) Log("ink board hidden");
                };
            }
            using var image = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize,1),new Vector(96,96));
            image.Render(window);
            image.Save(Path.Combine(AppContext.BaseDirectory,$"ink-{name}.png"),new PngBitmapEncoderOptions());
            Log($"ink {name} ready");
        }
        catch (Exception e) { Log($"ink {name} error {e.Message}"); }
    }

    private static async Task ObserveRecordDialog(RecordingOptions dialog)
    {
        try
        {
            await Task.Delay(350);
            var fields = dialog.GetVisualDescendants().OfType<Control>().Where(c => c.Name != null).ToArray();
            T Field<T>(string name) where T:Control => fields.OfType<T>().Single(c => c.Name == name);
            var body = Field<Border>("recordingBody");
            var cancel = Field<Button>("cancel");
            var start = Field<Button>("start");
            cancel.Click += (_,_) => Log("options cancel clicked");
            start.Click += (_,_) => Log("options start clicked");
            string[] names = ["systemAudio","microphone","systemAudioDevice","microphoneDevice",
                "loadCameras","cameraCorner","inputCues","quick","cancel","start"];
            foreach (string name in names)
            {
                var c = Field<Control>(name);
                var at = c.TranslatePoint(default,body) ?? throw new IOException($"Detached {name}");
                Log($"field {name} {Math.Round(at.X)} {Math.Round(at.Y)} {Math.Round(c.Bounds.Width)} " +
                    $"{Math.Round(c.Bounds.Height)} visible={c.IsEffectivelyVisible}");
            }
            var point = cancel.TranslatePoint(new Point(cancel.Bounds.Width/2,cancel.Bounds.Height/2),dialog)
                ?? throw new IOException("Detached cancel");
            bool defaults = dialog.Source==0 && dialog.Camera==null && dialog.Corner==0 && !dialog.Clicks &&
                dialog.FastPath==null && !Field<ComboBox>("cameraDevice").IsVisible &&
                !Field<ComboBox>("cameraCorner").IsEnabled &&
                new[] { "systemAudio","microphone","inputCues","quick" }.All(n => Field<CheckBox>(n).IsChecked==false) &&
                new[] { "systemAudioDevice","microphoneDevice" }.All(n =>
                    Field<ComboBox>(n) is { IsEnabled:false,SelectedIndex:0 }) &&
                !string.IsNullOrWhiteSpace(Field<TextBlock>("deviceNotice").Text) &&
                Field<Button>("loadCameras").Content as string=="选择摄像头…" &&
                (Field<CheckBox>("quick").Content as string)?.StartsWith("快速 MP4")==true &&
                start is { IsEnabled:true,IsDefault:true,Content:"开始录制" } &&
                cancel is { IsEnabled:true,IsCancel:true,Content:"取消" };
            bool fixedDialog = dialog.Title=="录制选项" && !dialog.CanResize && !dialog.CanMaximize &&
                !dialog.CanMinimize && dialog.IsVisible && dialog.PlatformImpl?.GetType().Assembly.GetName().Name=="Avalonia.Wayland";
            using var image = new RenderTargetBitmap(PixelSize.FromSize(dialog.ClientSize,1),new Vector(96,96));
            image.Render(dialog);
            image.Save(Path.Combine(AppContext.BaseDirectory,"record-options.png"),new PngBitmapEncoderOptions());
            Log($"options ready {Math.Round(point.X)} {Math.Round(point.Y)} size={image.PixelSize.Width}x{image.PixelSize.Height} " +
                $"body={Math.Round(body.Bounds.Width)}x{Math.Round(body.Bounds.Height)} defaults={defaults} fixed={fixedDialog}");
        }
        catch (Exception ex) { Log($"options error {ex.Message}"); }
    }
}
