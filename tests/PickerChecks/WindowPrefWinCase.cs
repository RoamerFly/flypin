#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckWindowPrefWin(IClassicDesktopStyleApplicationLifetime app)
    {
        string desktop = ProfileTestDesktop.Require();
        string root = Path.GetFullPath(Evidence.Root);
        string data = Path.Combine(root,"env","data");
        void RequireFixture()
        {
            if (ProfileTestDesktop.Require() != desktop || app.MainWindow != this || !workbench ||
                closed || capturing || source != null || tray != null || registered.Count != 0 || canReactivate ||
                Portable.Data != data || new[] { root, Path.Combine(root,"env"), data }.Any(path =>
                    !Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                throw new IOException("F10-22 requires an isolated workbench and private data directory");
        }
        RequireFixture();
        if (IsVisible || app.Windows.Any(w => w != this) || Directory.EnumerateFileSystemEntries(data).Any() ||
            DesktopWindowPrivacy.State().Enabled || DesktopWindowPrivacy.Preference.Read(data) ||
            DesktopWindowPrivacy.Initialize(data) != null)
            throw new IOException("F10-22 requires an empty profile and no prior window preference");
        if (!DesktopWindowPrivacy.Supported)
            throw new PlatformNotSupportedException("F10-22 window preference unavailable on this Windows version");

        // Only read the native properties of visible controls created here. The
        // settings dialog performs all changes through its regular Apply button.
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
        [DllImport("user32.dll",SetLastError=true)]
        static extern bool GetWindowDisplayAffinity(nint hwnd, out uint value);
        var children = new List<QuestionWindow>();
        void Inspect(string step, bool enabled, ClassicPreferences? dialog = null)
        {
            RequireFixture();
            if (DesktopWindowPrivacy.State().Enabled != enabled || DesktopWindowPrivacy.Preference.Read(data) != enabled)
                throw new IOException("F10-22 "+step+" preference disagrees with saved value");
            var windows = new List<Window> { this };
            windows.AddRange(children);
            if (dialog != null) windows.Add(dialog);
            if (app.Windows.Any(w => !windows.Contains(w))) throw new IOException("Unexpected test window");
            foreach (var window in windows)
            {
                if (!window.IsVisible || !app.Windows.Contains(window) ||
                    window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } ||
                    hwnd == 0 || GetWindowThreadProcessId(hwnd,out uint pid) == 0 || pid != Environment.ProcessId)
                    throw new IOException("F10-22 missing process-owned window at "+step);
                if (!GetWindowDisplayAffinity(hwnd,out uint actual))
                    throw new IOException($"F10-22 {step} {window.Title} property unavailable, error {Marshal.GetLastWin32Error()}");
                if (actual != (enabled ? CapturePrivacy.ExcludeFromCapture : 0u))
                    throw new IOException($"F10-22 {step} {window.Title} property {actual} while enabled={enabled}");
            }
            Evidence.Check(true,$"F10-22 {step}, {windows.Count} owned HWNDs, enabled={enabled}");
        }
        void OpenChild()
        {
            // The view-only constructor has no chat connection, instructions or capture session.
            var child = new QuestionWindow();
            children.Add(child);
            child.Show(this);
        }
        static void Click(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                throw new IOException("F10-22 unavailable settings control");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        async Task Edit(bool initial, bool apply)
        {
            RequireFixture();
            var prefs = new ClassicPreferences();
            new PreferenceEditor(this,prefs).OpenWindowPrefDraft();
            var result = ShowSettingsDialog(prefs,this);
            try
            {
                await InkUndoCase.Until(() => prefs.IsVisible,"F10-22 system page",limit.Token);
                var toggle = prefs.Rows.GetVisualDescendants().OfType<ToggleButton>().Single(b =>
                    AutomationProperties.GetName(b) == "录制隐形");
                if (toggle.IsChecked != initial) throw new IOException("F10-22 wrong initial switch state");
                toggle.IsChecked = !initial;
                Click(toggle);
                if (toggle.IsChecked != !initial) throw new IOException("F10-22 switch did not change");
                Inspect(apply ? "pending apply" : "pending cancel",initial,prefs);
                Click(apply ? prefs.ApplyButton : prefs.DismissButton);
                await InkUndoCase.Until(() => result.IsCompleted || !string.IsNullOrWhiteSpace(prefs.Feedback.Text),
                    "F10-22 settings response",limit.Token);
                if (!result.IsCompleted) throw new IOException("F10-22 apply refused: "+prefs.Feedback.Text);
                if (await result != apply) throw new IOException("F10-22 unexpected settings result");
            }
            finally { if (prefs.IsVisible) prefs.Close(false); }
        }

        Show();
        try
        {
            OpenChild();
            Inspect("empty profile",false);
            await Edit(false,false);
            Inspect("cancel",false);
            if (Directory.EnumerateFileSystemEntries(data).Any())
                throw new IOException("F10-22 cancel wrote a preference");
            await Edit(false,true);
            Inspect("apply to existing windows",true);
            OpenChild();
            Inspect("question opened after apply",true);
            await Edit(true,true);
            Inspect("turn off for all existing windows",false);
            OpenChild();
            Inspect("question opened after turn off",false);
            Evidence.Check(Directory.EnumerateFileSystemEntries(data).Single() ==
                Path.Combine(data,ProfilePreferences.DisplayPrivacyFile),"F10-22 only the window preference was saved");
        }
        finally
        {
            try
            {
                if (DesktopWindowPrivacy.State().Enabled)
                {
                    RequireFixture();
                    DesktopWindowPrivacy.Set(this,false);
                }
            }
            finally
            {
                foreach (var child in children) if (child.IsVisible) child.Close();
                if (IsVisible) Hide();
            }
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal void OpenWindowPrefDraft()
        {
            unavailable["menu"]=unavailable["documents"]=unavailable["login"]="isolated";
            var state = DesktopWindowPrivacy.State();
            unavailable["privacy"] = state.Unavailable;
            OpenDraft(new PreferenceDraft { Privacy=state.Enabled, Look=DesktopTheme.Appearance,
                Theme=DesktopTheme.Index, Quick=QuickOptions.Defaults with { Folder=Evidence.Root } },"系统");
        }
    }
}
#endif
