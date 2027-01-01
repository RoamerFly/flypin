using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Input;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static bool RecordingHeaderMatches(Window window,string title,int width,int height)
    {
        window.UpdateLayout();
        var borders = window.GetVisualDescendants().OfType<Border>().ToArray();
        var banner = borders.SingleOrDefault(b=>b.Name=="recordingBanner");
        var body = borders.SingleOrDefault(b=>b.Name=="recordingBody");
        return banner is { IsEffectivelyVisible:true } && body is { IsEffectivelyVisible:true } &&
            banner.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text==title && t.IsEffectivelyVisible && t.Bounds.Height>0) &&
            Math.Abs(banner.Bounds.Width-width)<1.6 && Math.Abs(banner.Bounds.Height-41)<1.6 &&
            Math.Abs(body.Bounds.Top-41)<1.6 && Math.Abs(body.Bounds.Height-height)<1.6;
    }

    private static async Task<RecordingOptions> ChooseRecordingFixture(IClassicDesktopStyleApplicationLifetime desktop,
        Task running, int mode, int camera, int corner, CancellationToken token)
    {
        while (!running.IsCompleted)
        {
            await Task.Delay(50,token);
            var options = desktop.Windows.OfType<RecordingOptions>().SingleOrDefault(w => w.IsVisible);
            if (options == null) continue;
            if (Math.Abs(options.Width-455)>1 || Math.Abs(options.Height-406)>1 || !RecordingHeaderMatches(options,"录制选项",455,365) || options.Source != 0 || options.Camera != null)
                throw new IOException($"Unexpected recording option dimensions {options.Width} {options.Height} or defaults {options.Source} {options.Camera}");
            T Field<T>(string id) where T : Control => options.GetVisualDescendants().OfType<T>().Single(x => x.Name == id);
            var system = Field<CheckBox>("systemAudio");
            var mic = Field<CheckBox>("microphone");
            if (Field<ComboBox>("systemAudioDevice").IsEnabled || Field<ComboBox>("microphoneDevice").IsEnabled)
                throw new IOException("Sound selectors should start disabled");
            system.IsChecked = (mode & 1) != 0;
            mic.IsChecked = (mode & 2) != 0;
            if (options.Source != mode || Field<ComboBox>("microphoneDevice").IsEnabled != ((mode & 2) != 0))
                throw new IOException("Audio mode mismatch");
            if (camera > 0)
            {
                await options.LoadCameras();
                var device = Field<ComboBox>("cameraDevice");
                if (device.SelectedIndex != 0 || device.ItemCount <= camera ||
                    camera == 2 && device.Items[1]?.ToString() == device.Items[2]?.ToString())
                    throw new IOException("Camera defaults or duplicate names");
                device.SelectedIndex = camera;
                device.IsDropDownOpen = false;
                Field<ComboBox>("cameraCorner").SelectedIndex = corner;
            }
            return options;
        }
        await running;
        throw new IOException("Recording options never opened");
    }

    private static async Task CheckRecordingEditor(IClassicDesktopStyleApplicationLifetime desktop, Task running,
        string folder, CancellationToken token, bool extended = false)
    {
        while (!running.IsCompleted)
        {
            await Task.Delay(60, token);
            var edit = desktop.Windows.OfType<VideoExportDialog>().SingleOrDefault(w => w.IsVisible);
            if (edit == null) continue;
            if (Directory.GetFiles(folder,"FlyPin_*.mp4").Any() || edit.Title != "剪辑录屏" ||
                Math.Abs(edit.Width-680)>1 || Math.Abs(edit.Height-541)>1 || !RecordingHeaderMatches(edit,"剪辑录屏",680,500))
                throw new IOException("Stop must open classic editor before publishing a movie");
            var actions = edit.GetVisualDescendants().OfType<Button>().ToArray();
            var speed = edit.GetVisualDescendants().OfType<ComboBox>().Single();
            if (speed.ItemCount != 6 || speed.SelectedIndex != 2 || !actions.Any(b => b.Content as string == "放弃录制"))
                throw new IOException("Editing options changed");
            while (!edit.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null))
            {
                string? message = edit.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                    .FirstOrDefault(t => t?.StartsWith("未能读取预览") == true);
                if (message != null) throw new IOException(message);
                await Task.Delay(60,token);
            }
            if (extended)
            {
                static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Button Find(string text) => actions.Single(b => b.Content as string == text);
                Click(Find("放弃录制"));
                Window? question;
                while ((question = edit.OwnedWindows.SingleOrDefault(w => w.IsVisible)) == null)
                    await Task.Delay(40,token);
                Click(question.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "否" && b.IsCancel));
                while (!edit.IsEnabled) await Task.Delay(25,token);
                if (!edit.IsVisible) throw new IOException("Cancel discard lost the draft");
                var cursor = edit.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "playhead");
                void KeyPress(Key key) => cursor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,Key = key });
                KeyPress(Key.PageDown);
                Click(Find("设为起点"));
                KeyPress(Key.End);
                KeyPress(Key.PageUp);
                Click(Find("设为终点"));
                speed.SelectedIndex = 4;
                foreach (var box in edit.GetVisualDescendants().OfType<CheckBox>()) box.IsChecked = true;
            }
            await edit.Export(Path.Combine(folder,$"FlyPin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4")).WaitAsync(token);
            if (edit.LastExport == null || !File.Exists(edit.LastExport))
                throw new IOException("Export failed. " + string.Join(" ",edit.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text)));
            return;
        }
        await running;
        throw new IOException("Stopped recording did not reach editor");
    }
}
