using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Compiled only in the Xvfb question job. Open one offline fixture after the
// browser is ready. Capture, delivery, keyboard and scroll use production code.
public partial class SaveWindow
{
    static SaveWindow()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("FLYPIN_XVFB") != "1" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted") return;
        bool opened = false;
        string? last = null;
        DispatcherTimer.Run(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow owner) return true;
            if (!opened && owner.shortcut != null && owner.tray is { IsVisible: true } &&
                File.Exists(Path.Combine(AppContext.BaseDirectory, "open-question")))
            {
                opened = true;
                owner.ShowQuestions();
                owner.questions!.ObserveBrowserQueue();
            }
            if (!opened) return true;
            var picker = app.Windows.Where(w => w.IsVisible)
                .SelectMany(w => w.GetVisualDescendants().OfType<RegionPicker>()).FirstOrDefault();
            var current = picker?.QuestionSelectionState();
            if (last != current) RegionPicker.InputLog(current ?? "picker closed");
            last = current;
            return !owner.closed;
        }, TimeSpan.FromMilliseconds(40));
    }
}

internal sealed partial class RegionPicker
{
    internal static void InputLog(string line) =>
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "input-events.txt"), line + "\n");

    internal string QuestionSelectionState() =>
        $"picker passive={passive} ready={Bounds.Width > 0 && Bounds.Height > 0} " +
        $"bar={Child is { IsVisible: true } && CanChooseAction && !anchor.HasValue} " +
        $"rect={recalled?.X},{recalled?.Y},{recalled?.Width},{recalled?.Height}";
}
