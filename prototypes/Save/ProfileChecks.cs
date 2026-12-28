using Avalonia.Input.Platform;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyProfile(string folder)
    {
        if (Portable.Data != Environment.GetEnvironmentVariable("FLYPIN_TEST_PROFILE"))
            throw new IOException("Unexpected data directory: " + Portable.Data);
        if (ProfileNotice.IsVisible != (Portable.Notice != null) ||
            (ProfileNotice.IsVisible && (!ProfileNotice.IsEffectivelyVisible ||
             ProfileNotice.Bounds.Height <= 0 || ProfileNotice.Text?.Contains(Portable.Data) != true)))
            throw new IOException("Profile location is not visible");
        File.WriteAllLines(Path.Combine(folder, "profile.txt"),
            [Portable.Notice ?? "portable", history.LastFolder ?? "", history.LastFormat ?? ""]);
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_PROFILE_COMMAND") == "1")
        {
            if (!CopyCommand.IsVisible || Clipboard == null) throw new IOException("Missing shortcut control");
            await WaylandClicks.ClickControl(this, CopyCommand);
            var actual = await Clipboard.TryGetTextAsync();
            if (actual != CaptureCommand()) throw new IOException("Clipboard command did not round trip");
            File.WriteAllLines(Path.Combine(folder, "command.txt"), [actual, Environment.ProcessPath!]);
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_PROFILE_WRITE") == "1")
        {
            Folder.Text = folder;
            Stem.Text = "sample";
            Format.SelectedIndex = 1;
            WriteImage();
            WriteSwitch("pause-fullscreen", true, "全屏暂停");
        }
    }
}
