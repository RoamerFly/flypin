using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Report the address of this process's icon, never post a tray callback.
// All commands still come from the real Windows shell, mouse and keyboard.
internal sealed partial class WindowsTrayNotice
{
    internal static (nint Window, uint Id)? ReadTestAddress(TrayIcon icon) => Address(icon);
}

public partial class SaveWindow
{
    static SaveWindow()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FLYPIN_TRAY_OBSERVE") != "1") return;
        Window.WindowOpenedEvent.AddClassHandler<SaveWindow>((_, _) => RegionPicker.InputLog("editor-opened"),
            RoutingStrategies.Direct | RoutingStrategies.Bubble);
        bool ready = false;
        bool reported = false;
        string? last = null;
        string? lastBinding = null;
        bool handoff = Environment.GetEnvironmentVariable("FLYPIN_TEST_HANDOFF") == "1";
        bool focusTest = Environment.GetEnvironmentVariable("FLYPIN_TEST_SOURCE_FOCUS") == "1";
        bool questionTest = Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTION") == "1";
        string? lastHandoff = null;
        DispatcherTimer.Run(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow owner) return true;
            if (!ready)
            {
                ready = true;
                RegionPicker.InputLog("resident");
            }
            if (questionTest && owner.shortcut != null && owner.tray is { IsVisible: true })
            {
                questionTest = false;
                owner.ShowQuestions();
                owner.questions!.ObserveBrowserQueue();
            }
            if (!reported && owner.tray is { IsVisible: true } icon && WindowsTrayNotice.ReadTestAddress(icon) is { } slot)
            {
                reported = true;
                RegionPicker.InputLog($"tray {slot.Window} {slot.Id}");
            }
            if (owner.tray?.Menu is { } menu)
            {
                bool warning = menu.Items.OfType<NativeMenuItem>().Any(item => item.IsVisible && !item.IsEnabled &&
                    item.Header?.Contains("F1 已被占用，可从托盘操作", StringComparison.Ordinal) == true);
                string binding = $"F1 registered={owner.shortcut != null} warning={warning} " +
                    $"retry={owner.fullscreenTimer.IsEnabled} all={owner.registered.Count}/{owner.bindings.Count}";
                if (binding != lastBinding) RegionPicker.InputLog(binding);
                lastBinding = binding;
            }
            if (handoff)
            {
                var dialog = owner.launchNotice?.Dialog;
                bool notice = dialog is { IsVisible: true } && dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t => t.IsEffectivelyVisible && t.Text == "FlyPin 已在运行，可单击托盘图标截图。");
                bool delayed = owner.capturing && app.Windows.Any(w => w.IsVisible && w.IsEnabled &&
                    w.Title == "自定义截图" && w.GetVisualDescendants().OfType<Button>()
                        .Any(b => b.Name == "cancelCustomCapture" && b.IsEffectivelyEnabled));
                var state = $"handoff notice={notice} delay={delayed} pins={owner.pins.Count} " +
                    $"tray={TrayIcon.GetIcons(Application.Current!)?.Count(i => i.IsVisible)}";
                if (state != lastHandoff) RegionPicker.InputLog(state);
                lastHandoff = state;
            }
            var host = app.Windows.FirstOrDefault(w => (focusTest ? w.IsVisible : w.IsActive)
                && w.Title?.StartsWith("选择截图区域") == true);
            var picker = host?.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
            string? value = picker?.WindowsTrayState();
            if (focusTest && host != null && picker != null && value != null)
                value += picker.ObserveSourceFocus(host);
            if (value != null && value != last) RegionPicker.InputLog(value);
            last = value;
            return !owner.closed;
        }, TimeSpan.FromMilliseconds(60));
    }
}

public partial class QuestionWindow
{
    // Test-only initial document. No connection, prompt submission or network.
    // After setup observe real F1, keyboard, scroll, cancellation and queue state.
    internal void ObserveBrowserQueue()
    {
        if (connection != null || queue.Count != 0 || pending.Count != 0)
            throw new IOException("Question fixture needs a clean offline profile");
        Draft.Text = "draft";
        string answer = string.Join("\n", Enumerable.Range(1, 48).Select(i => $"Local transcript row {i}"));
        string text = "我\nBrowser fixture\n\n回答\n" + answer;
        Transcript.Begin("我", "Browser fixture", null);
        Transcript.Update(text, true);
        Transcript.ShowText(text, 0, true, true);
        string? prior = null;
        string Center(Control control)
        {
            var p = control.PointToScreen(new Point(control.Bounds.Width/2,control.Bounds.Height/2));
            return $"{p.X},{p.Y}";
        }
        DispatcherTimer.Run(() =>
        {
            if (closed) return false;
            if (!IsVisible || Draft.Bounds.Width <= 0 || Transcript.Bounds.Height <= 0) return true;
            bool valid = connection == null && pending.Count == 0 && queue.Count == pictureSequence &&
                queue.All(t => t.Capture && t.Images.Length == 1 &&
                    t.Images[0].Preview.PixelSize == new PixelSize(240,180));
            string draft = Draft.Text == "draft" ? "same" :
                Draft.Text?.Replace("z","") == "draft" && Draft.Text.Length == 6 ? "edited" : "other";
            string value = $"question passive={foreground?.Passive} selecting={selecting} " +
                $"queued={queue.Count} valid={valid} draft={draft} focused={Draft.IsFocused} " +
                $"box={Center(Draft)} view={Center(Transcript)} offset={(int)Transcript.Offset.Y} " +
                $"cancelled={Status.Text?.Contains("已取消截图") == true}";
            if (value != prior) RegionPicker.InputLog(value);
            prior = value;
            return true;
        }, TimeSpan.FromMilliseconds(50));
    }
}

internal sealed partial class RegionPicker
{
    private bool observingSourceFocus;

    // Passive pickers are measured and interactive without ever activating.
    // Only observe messages delivered to this test build's own picker HWND.
    internal string ObserveSourceFocus(Window host)
    {
        if (!observingSourceFocus)
        {
            observingSourceFocus = true;
            nint Observe(nint hwnd, uint message, nint wp, nint lp, ref bool handled)
            {
                if (message == 0x100 && wp == 0x75) InputLog("picker F6");
                if (message == 0x20A) InputLog($"picker wheel={unchecked((short)(wp >> 16))}");
                return 0;
            }
            Win32Properties.AddWndProcHookCallback(host, Observe);
            host.Closed += (_, _) => Win32Properties.RemoveWndProcHookCallback(host, Observe);
        }
        return $" passive={passive} active={host.IsActive} onRelease={toolbarOnRelease}";
    }

    internal string? WindowsTrayState()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return null;
        string details = $"layer={depth} text={toolbar.TextButtons} cursor={guides.NestedCaptureCursor}";
        if (!CanChooseAction || recalled is not { } rect ||
            Child is not { IsVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 } bar) return details;
        string BoundsOf(Rect box)
        {
            var a = this.PointToScreen(box.TopLeft);
            var b = this.PointToScreen(box.BottomRight);
            return $"{a.X},{a.Y},{b.X},{b.Y}";
        }
        string CenterOf(RegionAction action)
        {
            if (!toolButtons.TryGetValue(action, out var item) || item.Bounds.Width <= 0) return "-";
            var at = item.PointToScreen(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2));
            return $"{at.X},{at.Y}";
        }
        details += $" rect={rect.X},{rect.Y},{rect.Width},{rect.Height} bar={BoundsOf(bar.Bounds)}" +
            $" arrow={CenterOf(RegionAction.Arrow)} save={CenterOf(RegionAction.Save)}" +
            $" drawing={SelectedInkAction(RegionAction.Arrow)} marked={ink?.Marks is [{ Tool: PinTool.Arrow }]}";
        if (hoverCaption is { } tip && hoverTarget?.Tag is RegionAction.Save) details += $" tip={BoundsOf(tip.Box)}";
        return details;
    }
}
