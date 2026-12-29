using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal static class RecordingAudioPicker
{
    // Query only when opening recording options. The desktop editor has no dependency
    // on NAudio, and a failed query leaves the default route available.
    internal static async Task<RecordingAudioDevice[]> Query()
    {
        var info = new ProcessStartInfo(RecordingToolbar.Backend)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "--audio-devices" }
        };
        try
        {
            using var process = Process.Start(info);
            if (process == null) throw new IOException("录音设备查询未启动。");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                var read = process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                var json = await read;
                if (process.ExitCode != 0) throw new IOException("录音设备查询失败。");
                var found = JsonSerializer.Deserialize<RecordingAudioDevice[]>(json)
                    ?? throw new IOException("未收到录音设备列表。");
                return found.Where(d => d is { Valid: true }).DistinctBy(d => (d.System, d.Id)).ToArray();
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or
            OperationCanceledException or InvalidOperationException or JsonException)
        {
            // An unavailable scanner is not evidence that every named endpoint
            // was disconnected. Keep the last successful list until a retry.
            throw new IOException("未能读取录音设备，请刷新设备或选择默认设备。",error);
        }
    }

    internal sealed class Choices
    {
        internal ComboBox Box { get; }
        private readonly RecordingAudioDevice[] available;
        internal bool HasDevices => available.Length > 0;
        internal bool CanApply => Box.SelectedIndex >= 0 && Box.SelectedIndex <= available.Length;
        internal string? Selected => Box.SelectedIndex == 0 ? null : available[Box.SelectedIndex - 1].Id;

        internal Choices(IEnumerable<RecordingAudioDevice> all, bool output, string? current)
        {
            available = all.Where(d => d.System == output).OrderBy(d => d.Name).ThenBy(d => d.Id, StringComparer.Ordinal).ToArray();
            var names = new List<string> { output ? "跟随系统默认输出" : "默认麦克风" };
            for (int i = 0; i < available.Length; i++)
            {
                var device = available[i];
                names.Add(available.Count(d => d.Name == device.Name) > 1 ? $"{device.Name} ({i + 1})" : device.Name);
            }
            int selected = current == null ? 0 : Array.FindIndex(available, d => d.Id == current) + 1;
            if (current != null && selected == 0)
            {
                // Never silently turn a vanished microphone into the default microphone.
                selected = names.Count;
                names.Add("原设备不可用，请重新选择");
            }
            Box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = names,
                SelectedIndex = selected, MaxDropDownHeight = 280 };
        }
    }

    internal static async Task<RecordingAudioSelection?> Choose(SaveWindow editor, Window bar,
        RecordingAudioSelection current, bool output, bool mic)
    {
        var devices = await Query();
        if (!bar.IsVisible) return null;
        var speaker = output ? new Choices(devices, true, current.Output) : null;
        var microphone = mic ? new Choices(devices, false, current.Mic) : null;
        var panel = new StackPanel { Margin = new(22), Spacing = 10 };
        var apply = new Button { Content = "使用所选设备", IsDefault = true };
        var cancel = new Button { Content = "取消", IsCancel = true };
        void Update() => apply.IsEnabled = speaker?.CanApply != false && microphone?.CanApply != false;
        void Add(string title, Choices? choices)
        {
            if (choices == null) return;
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
            panel.Children.Add(choices.Box);
            choices.Box.SelectionChanged += (_, _) => Update();
            if (!choices.HasDevices) panel.Children.Add(new TextBlock {
                Text = "未找到可选设备。可保留默认设置，或连接设备后重新打开。",
                TextWrapping = TextWrapping.Wrap });
        }
        Add("系统声音 · 播放设备", speaker);
        Add("麦克风 · 输入设备", microphone);
        panel.Children.Add(new TextBlock { Text = "仅对本次录制生效。指定设备断开时不会自动换用其他设备。"
            + (OperatingSystem.IsMacOS() ? "系统声音由屏幕共享提供。" : ""), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10, Children = { cancel, apply } });
        var dialog = new Window { Title = "录屏声音设备 · F1 截图并复制", Topmost = bar.Topmost,
            Width = 426, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel };
        Update();
        apply.Click += (_, _) => { if (apply.IsEnabled) dialog.Close(true); };
        cancel.Click += (_, _) => dialog.Close(false);
        if (!await editor.ShowSettingsDialog(dialog, bar)) return null;
        return new RecordingAudioSelection(speaker?.Selected, microphone?.Selected);
    }
}
