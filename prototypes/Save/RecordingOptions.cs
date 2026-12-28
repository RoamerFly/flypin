using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed class RecordingOptions : Window
{
    private readonly CheckBox system = new() { Name = "systemAudio", Content = "系统声音" };
    private readonly CheckBox mic = new() { Name = "microphone", Content = "麦克风" };
    private readonly CheckBox cues = new() { Name = "inputCues", Content = "显示点击提示" };
    private readonly CheckBox quick = new() { Name = "quick", Content = "快速 MP4 · 优先硬件编码，停止后直接保存" };
    private readonly Button load = new() { Name = "loadCameras", Content = "选择摄像头…", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox camera = new() { Name = "cameraDevice", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox corner = new() { Name = "cameraCorner", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "画中画 · 右下角", "画中画 · 左下角", "画中画 · 右上角", "画中画 · 左上角" }, SelectedIndex = 0 };
    private readonly TextBlock hint = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly bool fixture;
    private readonly RecordingAvailability availability;
    private string[] cameras = [];
    internal int Source => (system.IsChecked == true ? 1 : 0) + (mic.IsChecked == true ? 2 : 0);
    internal RecordingAudioSelection Audio { get; private set; } = new();
    internal string? Camera => camera.SelectedIndex > 0 ? cameras[camera.SelectedIndex-1] : null;
    internal int Corner => corner.SelectedIndex;
    internal bool Clicks => cues.IsChecked == true;
    internal bool SupportsCommands { get; }
    internal string? FastPath { get; private set; }
    internal Func<Task<string?>>? ChooseQuickPath { private get; set; }
    internal Func<Task>? PreparePattern { get; set; }

    internal RecordingOptions(RecordingAvailability availability, PixelRect region, string folder,
        bool pattern, bool fixture, bool canSample, bool canSystem, bool canMic, string? notice, RecordingAudioDevice[] devices)
    {
        this.availability = availability;
        this.fixture = fixture;
        Width = 455; Height = 365; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = "录制选项";
        system.IsEnabled = canSystem;
        mic.IsEnabled = canMic;
        cues.IsEnabled = canSample;
        SupportsCommands = canSample && DesktopCapture.RecordingClicks.SupportsShortcuts();
        if (SupportsCommands) cues.Content = "显示点击和快捷键提示";
        ToolTip.SetTip(cues, SupportsCommands
            ? "仅显示选区内点击，以及与选区相交的前台窗口中的常用快捷键和导航键。普通输入不显示，暂停时停用。"
            : canSample ? "仅显示选区内的点击。按键提示可在标注面板手动插入。"
            : "此录制源请在标注面板手动插入点击和按键提示。");
        var output = new RecordingAudioPicker.Choices(devices,true,null);
        var input = new RecordingAudioPicker.Choices(devices,false,null);
        output.Box.Name = "systemAudioDevice";
        input.Box.Name = "microphoneDevice";
        output.Box.IsEnabled = input.Box.IsEnabled = false;
        system.IsCheckedChanged += (_,_) => output.Box.IsEnabled = system.IsChecked == true && !OperatingSystem.IsMacOS();
        mic.IsCheckedChanged += (_,_) => input.Box.IsEnabled = mic.IsChecked == true;
        if (OperatingSystem.IsMacOS())
        {
            output.Box.ItemsSource = new[] { "由屏幕共享提供" };
            output.Box.SelectedIndex = 0;
        }
        load.IsEnabled = !pattern && region.Width >= 64 && region.Height >= 48;
        if (!load.IsEnabled) load.Content = "此选区或录制源不支持画中画";
        load.Click += async (_,_) => await LoadCameras();
        camera.SelectionChanged += (_,_) => corner.IsEnabled = camera.SelectedIndex > 0;
        Notice(notice ?? "同时勾选可混录两路声音，MP4 保留音轨。");
        var start = new Button { Name = "start", Content = "开始录制", IsDefault = true, Width = 144, Height = 36 };
        start.Classes.Add("accent");
        var cancel = new Button { Content = "取消", IsCancel = true, Width = 104, Height = 36 };
        cancel.Click += (_,_) => Close(false);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 19, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, start } };
        Grid Device(CheckBox enabled, ComboBox choices)
        {
            var row = new Grid { ColumnDefinitions = new("128,*"), Children = { enabled, choices } };
            Grid.SetColumn(choices,1);
            return row;
        }
        var content = new Grid { Margin = new(18,10,22,16), RowDefinitions = new("43,43,28,46,43,42,42,*,40"),
            Children = { Device(system,output.Box), Device(mic,input.Box), hint, new Grid { Children = { load, camera } },
                corner, cues, quick, new Border(), actions } };
        for (int i = 0; i < content.Children.Count; i++) Grid.SetRow(content.Children[i],i);
        Content = content;
        start.Click += async (_,_) =>
        {
            content.IsEnabled = false;
            try
            {
                Audio = new RecordingAudioSelection(output.Selected, input.Selected)
                    .ForMode(system.IsChecked == true && !OperatingSystem.IsMacOS(),mic.IsChecked == true);
                if (quick.IsChecked == true)
                {
                    FastPath = ChooseQuickPath != null ? RecordingDestination.Validate(await ChooseQuickPath(),true)
                        : await RecordingDestination.Choose(this, folder, true, default);
                    if (FastPath == null || !IsVisible) return;
                }
                Close(true);
            }
            catch (Exception e) { Notice(e.Message); }
            finally { content.IsEnabled = true; }
        };
    }

    private void Notice(string value)
    {
        hint.Text = value;
        ToolTip.SetTip(hint, value);
    }

    internal async Task LoadCameras()
    {
        if (!load.IsEnabled || !load.IsVisible) return;
        load.IsEnabled = false;
        load.Content = "正在读取摄像头…";
        try
        {
            if (availability.Camera != null) throw new IOException("画中画组件不可用，请先修复组件。");
            var namedDevices = OperatingSystem.IsWindows() && !fixture
                ? await CameraDevices.WindowsList(Path.Combine(AppContext.BaseDirectory, "env", "bin", "ffmpeg.exe"))
                : OperatingSystem.IsMacOS() && !fixture
                ? await CameraDevices.MacList(Path.Combine(AppContext.BaseDirectory, "env", "recorder", "FlyPin.Camera"))
                : null;
            if (!IsVisible) return;
            cameras = fixture ? ["fixture"] : namedDevices?.Keys.ToArray() ?? CameraDevices.List();
            if (cameras.Length == 0) { load.Content = "未发现摄像头，点击重试"; return; }
            var labels = new List<string> { "关闭画中画" };
            foreach (var id in cameras)
            {
                string label = fixture ? "测试视频" : namedDevices?[id] ?? Path.GetFileName(id).Replace("-video-index0","");
                if (namedDevices?.Values.Count(v => v == label) > 1) label += $" ({labels.Count})";
                labels.Add(label);
            }
            camera.ItemsSource = labels;
            camera.SelectedIndex = 0;
            load.IsVisible = false;
            camera.IsVisible = true;
            camera.Focus();
            camera.IsDropDownOpen = true;
        }
        catch (Exception e) { load.Content = "重新读取摄像头"; Notice(e.Message); }
        finally { load.IsEnabled = true; }
    }
}
