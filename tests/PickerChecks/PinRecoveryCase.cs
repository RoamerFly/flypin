using Avalonia.Input;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckPinRecovery(string directory, CancellationToken stop)
    {
        var original = Portable.Data;
        if (original != Path.Combine(Path.GetFullPath(directory), "env", "data"))
            throw new IOException("A disposable DesktopCase profile is required.");
        var profile = Directory.CreateDirectory(Path.Combine(directory, "pin-" + Guid.NewGuid().ToString("N"))).FullName;
        Portable.Data = profile;
        SaveWindow? editor = null;
        try
        {
            editor = new SaveWindow();
            editor.Show(this);
            editor.EnablePinSession();
            string auto = Path.Combine(profile, "auto-pins");
            string queue = Path.Combine(profile, "closed-pins", "queue-v1.bin");
            var primary = new PinWindow("主贴图", editor.Report);
            var companion = new PinWindow("可见贴图", editor.Report);
            var hidden = new PinWindow("隐藏贴图", editor.Report);
            editor.AddPin(primary);
            editor.AddPin(companion);
            editor.AddPin(hidden);
            primary.ChangeGroups(["项目"]);
            hidden.ChangeGroups(["参考"]);
            hidden.GroupVisible(false, 2);
            await Task.Delay(30, stop);
            void Solo() => primary.RaiseEvent(new KeyEventArgs { Key = Key.V, RoutedEvent = InputElement.KeyDownEvent });
            Solo();
            if (!primary.IsVisible || companion.IsVisible || companion.GroupHidden || !hidden.GroupHidden)
                throw new IOException("Solo view changed saved group visibility");
            Solo();
            if (!companion.IsVisible || hidden.IsVisible) throw new IOException("Solo restore exposed a hidden group");
            Solo();

            // A directory at the queue file path fails on every platform without
            // changing permissions or holding a platform-specific file lock.
            Directory.CreateDirectory(queue);
            primary.CloseApproved();
            if (!primary.IsVisible || companion.IsVisible || editor.closedPins.Count != 0 ||
                Directory.GetFiles(auto, "*.json").Length != 3)
                throw new IOException("Failed queue write consumed the open pin");
            Directory.Move(queue, queue + ".blocked");
            primary.CloseApproved();
            if (!companion.IsVisible || hidden.IsVisible ||
                ClosedPinStore.Load(profile).Single().Text != "主贴图")
                throw new IOException("Closing the solo pin failed to restore prior visibility");
            companion.ExitSession();
            hidden.ExitSession();

            Directory.Move(auto, auto + ".saved");
            File.WriteAllText(auto, "blocked");
            editor.RestoreLastPin();
            if (editor.pins.Count != 0 || editor.closedPins.Count != 1 ||
                ClosedPinStore.Load(profile).Single().Text != "主贴图")
                throw new IOException("Failed open-copy write consumed the queue");
            File.Move(auto, auto + ".blocked");
            Directory.Move(auto + ".saved", auto);
            File.Move(queue, queue + ".saved");
            Directory.CreateDirectory(queue);
            editor.RestoreLastPin();
            if (editor.pins.Count != 0 || editor.closedPins.Count != 1 ||
                Directory.GetFiles(auto, "*.json").Length != 2)
                throw new IOException("Failed queue update left a duplicate open copy");
            Directory.Move(queue, queue + ".blocked-again");
            File.Move(queue + ".saved", queue);
            editor.RestorePins();
            editor.RestoreLastPin();
            if (editor.pins.Count != 3 || editor.pins.Count(p => p.IsVisible) != 2 ||
                !editor.pins.Single(p => p.Groups.Contains("参考")).GroupHidden ||
                !editor.pins.Single(p => p.Groups.Contains("项目")).IsVisible ||
                editor.closedPins.Count != 0 || File.Exists(queue))
                throw new IOException("Retry lost a group, visibility or queue ownership");
            editor.CloseAllPins();
            if (editor.pins.Count != 0 || ClosedPinStore.Load(profile).Count != 3)
                throw new IOException("Batch close failed to preserve all three pins");
            return "solo visibility, grouped close, both failed handoffs, retained queue, retry and batch close";
        }
        finally
        {
            if (editor != null)
            {
                foreach (var pin in editor.pins.ToArray()) pin.ExitSession(false);
                editor.Close();
            }
            Portable.Data = original;
        }
    }
}
