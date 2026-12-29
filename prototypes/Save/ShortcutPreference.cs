using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private const string RetryShortcutLabel = "重新注册快捷键";
    private Dictionary<ShortcutBinding,int> bindings = new();
    private bool shortcutProfileRead;
    private Func<Window,ShortcutBinding,Action,GlobalShortcut> bindShortcut = GlobalShortcut.Bind;
#if CLASSIC_NATIVE
    private Func<int,bool>? interceptShortcut { get; set; }
    private Func<nint>? testFullscreenWindow;
#endif
    private readonly Dictionary<ShortcutBinding,GlobalShortcut> registered = new();
    private GlobalShortcut? shortcut => registered.GetValueOrDefault(new("F1",0));
    private readonly DispatcherTimer fullscreenTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private X11Fullscreen? x11Fullscreen;
    private string? shortcutError;
    private long retryAt;

    private bool ReadSwitch(string name, string label)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(Portable.Data, name));
            int value = stream.ReadByte();
            if (value is not ('0' or '1') || stream.ReadByte() != -1)
                throw new InvalidDataException("设置已损坏，本次未启用。");
            return value == '1';
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) { Report("未能读取" + label + "。" + error.Message); }
        return false;
    }

    private void WriteSwitch(string name, bool enabled, string label)
    {
        try
        {
            Directory.CreateDirectory(Portable.Data);
            var path = Path.Combine(Portable.Data, name);
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, enabled ? "1" : "0");
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception error) { Report(label + "已在本次生效，无法保存到下次启动。" + error.Message); }
    }

    // Only the primary editor owns the desktop shortcut. The saved choice
    // stays enabled while an external fullscreen application owns the key.
    internal void SetupShortcut(bool owner) => SetupShortcut(owner, DesktopCapture.UsesPortal);

    private void SetupShortcut(bool owner, bool portal)
    {
        GlobalF1.IsVisible = owner && !portal;
        if (owner && canReactivate && portal) SetupWaylandShortcuts();
        if (!GlobalF1.IsVisible) return;
        if (GlobalF1.ContextMenu is { } menu)
        {
            var retry = new MenuItem { Header = RetryShortcutLabel };
            retry.Click += (_, _) => Report(RetryShortcuts());
            menu.Items.Add(retry);
        }
        ReadShortcutProfile();
        PauseFullscreen.IsVisible = true;
        PauseFullscreen.IsChecked = PauseFullscreen.IsVisible && ReadSwitch("pause-fullscreen", "全屏暂停");
        GlobalF1.IsChecked = ReadSwitch("global-f1", "全局 F1");
        try
        {
            if (!File.Exists(Path.Combine(Portable.Data,"pause-fullscreen")))
                PauseFullscreen.IsChecked = HistorySettings.LegacyValue(Portable.Data,"PauseFullscreen")?.Trim() is "true" or "1";
            if (!File.Exists(Path.Combine(Portable.Data,"global-f1")) && bindings.Count > 0)
                GlobalF1.IsChecked = HistorySettings.LegacyValue(Portable.Data,"Hotkeys")?.Trim() switch
                {
                    null => canReactivate, // A fresh desktop profile. Detached checks must not grab shortcuts.
                    "true" or "1" => true,
                    _ => false
                };
        }
        catch (Exception error) { Report(error.Message); }
        fullscreenTimer.Tick += (_, _) => RefreshShortcut();
        Closed += (_, _) => { fullscreenTimer.Stop(); x11Fullscreen?.Dispose(); };
        RefreshShortcut();
        GlobalF1.IsCheckedChanged += ChangeShortcut;
        PauseFullscreen.IsCheckedChanged += (_, _) =>
        {
            retryAt = 0;
            RefreshShortcut();
            WriteSwitch("pause-fullscreen", PauseFullscreen.IsChecked == true, "全屏暂停");
        };
    }

    private bool ShouldPause
    {
        get
        {
            if (PauseFullscreen.IsChecked != true) return false;
#if CLASSIC_NATIVE
            if (OperatingSystem.IsWindows() && testFullscreenWindow != null)
                return ForegroundFullscreen.IsExternalFullscreen(testFullscreenWindow(),false);
#endif
            return OperatingSystem.IsLinux() ? (x11Fullscreen ??= new X11Fullscreen()).IsActive()
                : ForegroundFullscreen.IsActive();
        }
    }

    private void ReleaseBindings(bool keepRecordingPause = false)
    {
        if (!keepRecordingPause) recordingPause?.Release(shutdown:true);
        foreach (var item in registered.Values) ReleaseOrdinaryBinding(item);
        registered.Clear();
    }

    private RegionPicker.Layers CreateSelectionLayers()
    {
        void Register(Action? command) => pushLayer = command;
        // Portal shortcut labels come from the compositor and may not be a parseable key sequence.
        if (grantedKeys?.TryGetValue(WaylandShortcutIds[0], out var label) == true)
            return new(Register, null, () => true, label);
        var profile = bindings;
        if (profile.Count == 0)
        {
            // Detached windows can have a local capture key without owning global registrations.
            try { profile = ShortcutProfile.Parse(ShortcutProfile.Read(Portable.Data)); }
            catch (Exception) { return new(Register, null, () => false); }
        }
        foreach (var (key, action) in profile)
            if (action == 0) return new(Register, key, () => registered.ContainsKey(key));
        return new(Register, null, () => false);
    }

    private void ReadShortcutProfile()
    {
        shortcutProfileRead = true;
        try { bindings = ShortcutProfile.Parse(ShortcutProfile.Read(Portable.Data)); }
        catch (Exception error) { Report("快捷键读取失败，请重新设置。" + error.Message); }
    }

    // Do not dispatch an editor KeyDown twice when the same native hotkey
    // is already registered. Detached editors can still use the saved keys.
    private bool TryLocalShortcut(Avalonia.Input.KeyEventArgs e)
    {
        if (recordingPause != null && RecordingF8.Matches(e)) return true;
        if (closed || EditingShortcut) return false;
        if (!shortcutProfileRead && bindings.Count == 0) ReadShortcutProfile();
        foreach (var (key, index) in bindings)
        {
            if (!key.Matches(e)) continue;
            if (!registered.ContainsKey(key) && !ShouldPause) InvokeShortcut(index);
            return true;
        }
        return false;
    }

    private void InvokeShortcut(int index)
    {
        // Alt+1 while choosing a delay must not start a screenshot of the
        // setup dialog. F1 remains available for an intentional recapture.
        if (index == 2 && (capturing || CaptureDialog != null)) return;
#if CLASSIC_NATIVE
        if (interceptShortcut?.Invoke(index) == true) return;
#endif
        if (index is 0 or 2 or 5)
        {
            ActivateDesktop(index == 0 ? DesktopAction.Capture : index == 2 ? DesktopAction.Custom : DesktopAction.Copy);
            return;
        }
        if (capturing || CaptureDialog != null || !IsEnabled || OwnedWindows.Any(w => w.IsVisible) ||
            questions?.OwnedWindows.Any(w => w.IsVisible) == true) return;
        if (index == 1 && HasWaylandWindow)
        {
            if (!IsVisible) Show();
            RestoreWaylandWindow(this,paste:true);
        }
        else if (index == 1) PastePins(this,new RoutedEventArgs());
        else if (index == 3) RestoreLastPin();
        else if (index == 4) CloseAllPins();
    }

    private GlobalShortcut RegisterBinding(ShortcutBinding key)
    {
        // Re-enabling hotkeys or editing a profile while recording must not
        // request a second native grab for the recorder's pause key.
        if (key == RecordingF8 && recordingPause != null) return recordingPause.Native;
        GlobalShortcut? registration = null;
        registration = bindShortcut(this,key,() => {
            if (closed || registration == null) return;
            if (recordingPause is { } active && active.Native == registration)
            {
                active.Press();
                return;
            }
            if (registered.GetValueOrDefault(key) != registration || !bindings.TryGetValue(key,out int action)) return;
            if (EditingShortcut) return;
            if (ShouldPause) { RefreshShortcut(); return; }
            InvokeShortcut(action);
        });
        return registration;
    }

    // Reserve only new chords before committing. Old bindings remain live on
    // failed grabs and write errors. Chords swapped between actions are reused.
    private void ApplyBindings(string[] values)
    {
        var next = ShortcutProfile.Parse(values);
        if (waylandShortcutsReady)
        {
            // Only write local commands here. A new portal session must wait
            // until the user confirms and every other preference has committed.
            ShortcutProfile.Write(Portable.Data,values);
            bindings = next;
            shortcutProfileRead = true;
            return;
        }
        // Editing preferences while shortcuts are off must not grab other apps' keys.
        if (GlobalF1.IsChecked != true || ShouldPause)
        {
            ShortcutProfile.Write(Portable.Data,values);
            bindings = next;
            retryAt = 0;
            RefreshShortcut();
            return;
        }
        var staged = new Dictionary<ShortcutBinding,GlobalShortcut>();
        try
        {
            foreach (var key in next.Keys)
            {
                if (registered.ContainsKey(key) || !key.HasNativeCode && bindings.ContainsKey(key)) continue;
                try { staged.Add(key,RegisterBinding(key)); }
                catch (Exception error) { throw new IOException($"{key} 已被占用或当前桌面不支持，请更换快捷键。",error); }
            }
            ShortcutProfile.Write(Portable.Data,values);
            foreach (var key in registered.Keys.Except(next.Keys).ToArray())
            {
                ReleaseOrdinaryBinding(registered[key]);
                registered.Remove(key);
            }
            bindings = next;
            foreach (var item in staged) registered.Add(item.Key,item.Value);
            staged.Clear();
            retryAt = 0;
            RefreshShortcut();
        }
        finally { foreach (var item in staged.Values) ReleaseOrdinaryBinding(item); }
    }

    private string RetryShortcuts()
    {
        if (closed || !GlobalF1.IsVisible)
            return "请使用系统快捷键命令。";
        if (GlobalF1.IsChecked != true) return "全局快捷键已关闭。请在托盘取消勾选“禁用全局快捷键”。";
        if (bindings.Count == 0) return "尚未设置快捷键。请先设置并保存。";
        int previous = registered.Count;
        try
        {
            RefreshShortcut(true, out var paused);
            if (paused) return "全屏暂停中，退出全屏后自动恢复快捷键。";
            if (shortcutError != null) return shortcutError;
            return registered.Count == previous
                ? $"全部 {registered.Count} 个快捷键已注册。"
                : $"已恢复 {registered.Count - previous} 个快捷键，全部 {registered.Count} 个可用。";
        }
        catch (Exception error) { return "无法重新注册快捷键。" + error.Message; }
    }

    private bool RefreshShortcut() => RefreshShortcut(false, out _);

    private bool RefreshShortcut(bool retryNow, out bool shortcutsPaused)
    {
        shortcutsPaused = false;
        if (closed) return false;
        bool enabled = GlobalF1.IsChecked == true;
        bool watch = enabled && PauseFullscreen.IsChecked == true;
        shortcutsPaused = watch && ShouldPause;
        if (!watch)
        {
            x11Fullscreen?.Dispose();
            x11Fullscreen = null;
        }
        bool conflict = SyncBindings(enabled, shortcutsPaused, retryNow, RegisterBinding);
        var missing = conflict ? bindings.Keys.Except(registered.Keys).ToArray() : [];
        var unsupported = missing.Where(key => !key.HasNativeCode).ToArray();
        var occupied = missing.Except(unsupported).ToArray();
        if (watch || occupied.Length != 0)
        {
            if (!fullscreenTimer.IsEnabled) fullscreenTimer.Start();
        }
        else fullscreenTimer.Stop();
        string label = bindings.Count == 1 && bindings.GetValueOrDefault(new("F1",0),-1) == 0 ? "全局 F1" : "全局快捷键";
        GlobalF1.Content = label + (shortcutsPaused ? " · 暂停" : conflict ? " · 冲突" : "");
        string? error = conflict ?
            (unsupported.Length == 0 ? "" : string.Join("、",unsupported) + " 在当前系统上不可用，请更换按键。") +
            (occupied.Length == 0 ? "" : string.Join("、",occupied) + " 已被占用，将自动重试。") : null;
        if (shortcutError != error)
        {
            if (error != null || Message.Text == shortcutError) Report(error ?? "");
            shortcutError = error;
        }
        RefreshTrayShortcuts();
        if (workbench) RefreshWorkbenchKeys(shortcutsPaused);
        ToolTip.SetTip(GlobalF1,(error ?? (shortcutsPaused ? "退出全屏后自动恢复。" : "")) + $"右键可设置或重新注册快捷键。{DesktopKeys.Label}+, 打开设置。");
        return !conflict || registered.Count > 0;
    }

    private bool SyncBindings(bool enabled, bool paused, bool retryNow,
        Func<ShortcutBinding, GlobalShortcut> register)
    {
        if (!enabled || paused)
        {
            ReleaseBindings(keepRecordingPause:true);
            retryAt = 0;
            return false;
        }
        if (registered.Count != bindings.Count && (retryNow || Environment.TickCount64 >= retryAt))
        {
            foreach (var key in bindings.Keys)
            {
                if (registered.ContainsKey(key) || !key.HasNativeCode) continue;
                try { registered.Add(key, register(key)); }
                catch (Exception) { /* Retain unrelated keys and retry missing bindings only. */ }
            }
            retryAt = Environment.TickCount64 + 2000;
        }
        return registered.Count != bindings.Count;
    }

    private void ChangeShortcut(object? sender, RoutedEventArgs e)
    {
        // Even if every key is occupied, keep the explicit user preference.
        // The timer and the tray retry command can restore it once available.
        retryAt = 0;
        RefreshShortcut();
        if (shortcutError == null) Report("");
        WriteSwitch("global-f1", GlobalF1.IsChecked == true, "全局 F1");
    }
}
