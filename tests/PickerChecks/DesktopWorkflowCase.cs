using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        var outcomes = new List<string>();
        bool failed = false;
        var filter = Environment.GetEnvironmentVariable("FLYPIN_WORKFLOW_CASES")?.Split(',');
        async Task Run(string name, Func<string, CancellationToken, Task<string>> test)
        {
            if (filter != null && !filter.Contains(name)) return;
            try { outcomes.Add(name + " PASS " + await test(directory, stop)); }
            catch (Exception error)
            {
                outcomes.Add(name + " FAILED " + error);
                failed = true;
            }
            await File.WriteAllLinesAsync(Path.Combine(directory, "cases.txt"), outcomes, stop);
        }
        await Run("privacy", CheckWindowPreference);
        await Run("chat", CheckChatWorkflow);
        await Run("ink", CheckInkWorkflow);
        await Run("video", CheckVideoWorkflow);
        await Run("zoom", CheckOutputZoom);
        if (failed || outcomes.Count == 0) throw new IOException(string.Join(Environment.NewLine, outcomes));
        return string.Join(Environment.NewLine, outcomes);
    }

    private async Task<string> CheckOutputZoom(string directory, CancellationToken stop)
    {
        var sample = new SkiaSharp.SKBitmap(1500, 120);
        sample.Erase(SkiaSharp.SKColors.Teal);
        SetSource(sample);
        await pendingPreview.WaitAsync(stop);
        UpdateLayout();
        var bytes = encoded ?? throw new IOException("No export");
        var original = OutputSize();
        ActualPixels.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (previewZoom != 1 || Math.Abs(previewTransform.Matrix.M11 * FitScale() - 1) > .001)
            throw new IOException("1:1 scaling");
        ChangePreviewZoom(1, new Point(PreviewArea.Bounds.Width * .75, PreviewArea.Bounds.Height / 2));
        if (previewPan.X >= 0 || previewZoom <= 1) throw new IOException("Missing zoom anchor");
        previewPan = new Vector(100000, -50000);
        LayoutPreview();
        if (previewPan.X >= 1500 || previewPan.Y != 0) throw new IOException("Pan went outside the image");
        ToggleCrop(null, new RoutedEventArgs());
        if (previewZoom != null || !CropLayer.IsVisible || ZoomBar.IsEnabled)
            throw new IOException("Crop did not return to fit");
        CancelCrop();
        if (!ZoomBar.IsEnabled || original != OutputSize() || bytes != encoded || !Save.IsEnabled)
            throw new IOException("Zoom changed export");
        return "1:1, cursor anchor, constrained pan, crop reset, unchanged output";
    }

    private async Task<string> CheckWindowPreference(string directory, CancellationToken stop)
    {
        [DllImport("user32", SetLastError = true)]
        static extern bool GetWindowDisplayAffinity(nint window, out uint value);
        static void Match(Window window, uint expected)
        {
            nint handle = window.TryGetPlatformHandle()!.Handle;
            if (!GetWindowDisplayAffinity(handle, out uint actual) || actual != expected)
                throw new IOException($"{window.Title} returned {actual} expected {expected}, error {Marshal.GetLastWin32Error()}");
        }
        var data = Portable.Data;
        var profile = Directory.CreateDirectory(Path.Combine(directory, "profile-privacy")).FullName;
        Window? preferences = null;
        QuestionWindow? chat = null;
        PinWindow? pin = null;
        try
        {
            Portable.Data = profile;
            if (!DesktopWindowPrivacy.Supported || DesktopWindowPrivacy.Preference.Read(profile))
                throw new IOException("Expected a supported Windows desktop and an off default");
            File.WriteAllText(Path.Combine(profile, "settings.xml"),
                "<Preferences><HideFromCapture>true</HideFromCapture></Preferences>");
            if (!DesktopWindowPrivacy.Preference.Read(profile)) throw new IOException("Lost previous selection");
            DesktopWindowPrivacy.Preference.Write(profile, false);
            if (DesktopWindowPrivacy.Initialize(profile) != null) throw new IOException("Could not initialize");
            ShowPreferences();
            await Task.Delay(130, stop);
            preferences = OwnedWindows.OfType<Window>().Single(w => w.Title == "FlyPin 设置");
            var check = preferences.GetVisualDescendants().OfType<CheckBox>()
                .Single(b => b.Content as string == "录制隐形");
            if (!check.IsEnabled || check.IsChecked != false) throw new IOException("Unexpected initial setting");
            void Set(bool value)
            {
                check.IsChecked = value;
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (check.IsChecked != value || DesktopWindowPrivacy.Preference.Read(profile) != value)
                    throw new IOException("Setting was not saved");
            }
            Set(true);
            using var xml = new MemoryStream(SettingsExport.Create(profile));
            var imported = ProfilePreferences.PrepareSettings(xml);
            if (imported[ProfilePreferences.DisplayPrivacyFile].Single() != '1')
                throw new IOException("Window preference round trip failed");
            chat = new QuestionWindow(this);
            chat.Show(preferences);
            pin = new PinWindow(new WriteableBitmap(new PixelSize(60, 40), new Vector(96,96),
                Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul), _ => {});
            pin.Show();
            await Task.Delay(90, stop);
            foreach (var window in new Window[] { this, preferences, chat, pin }) Match(window, 0x11);
            Set(false);
            foreach (var window in new Window[] { this, preferences, chat, pin }) Match(window, 0);
            return "fresh off, XML inheritance and override, settings export, main, preferences, new chat and pin HWNDs on/off";
        }
        finally
        {
            if (CapturePrivacy.Enabled) CapturePrivacy.Enabled = false;
            pin?.ExitSession(false);
            chat?.Close();
            preferences?.Close();
            Portable.Data = data;
        }
    }
}
