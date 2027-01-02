using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed class RecordingOptions : Window
{
    private readonly CheckBox system = new() { Name = "systemAudio" };
    private readonly CheckBox mic = new() { Name = "microphone" };
    private readonly CheckBox cues = new() { Name = "inputCues", Content = "显示点击提示" };
    private readonly CheckBox quick = new() { Name = "quick", Content = "快速 MP4 · 优先硬件编码，停止后直接保存" };
    private readonly Button load = new() { Name = "loadCameras", Content = "选择摄像头…", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox camera = new() { Name = "cameraDevice", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox corner = new() { Name = "cameraCorner", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "画中画 · 右下角", "画中画 · 左下角", "画中画 · 右上角", "画中画 · 左上角" }, SelectedIndex = 0 };
    private readonly TextBlock hint = new() { Name="deviceNotice",TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button start = new() { Name = "start", Content = "开始录制", IsDefault = true, Width = 144, Height = 36 };
    private readonly Button refresh = new() { Name = "refreshDevices", Content = "刷新设备" };
    private readonly Button repair = new() { Name="repairDevices",Content="修复组件…" };
    private RecordingAvailability availability;
    internal RecordingAvailability Availability => availability;
    private readonly Func<Task<RecordingAudioDevice[]>> audioDevices;
    private readonly Func<Task<Dictionary<string,string>>> cameraDevices;
    private readonly ComboBox output = new() { Name="systemAudioDevice" };
    private readonly ComboBox input = new() { Name="microphoneDevice" };
    private const string BoardHelp = "仅在实时标注画布内显示点击和常用快捷键。普通输入、暂停期间及其他窗口不显示，可手动插入预设快捷键。";
    private const string DefaultHint="同时勾选可混录两路声音，MP4 保留音轨。";
    private string normalHint;
    private readonly bool cameraAllowed;
    private bool reading, cameraRequested, scanning, repairing;
    private string? audioProblem, cameraProblem;
    private Func<Task<RecordingHost.AudioIssue?>>? refreshAudio;
    private readonly string? restoredHint;
    private RecordingHost.AudioIssue? serviceProblem;

    internal void EnableAudioRefresh(Func<Task<RecordingHost.AudioIssue?>> probe)
    {
        refreshAudio = probe;
        UpdateDevices();
    }

    private sealed record Device(string Label,string? Id = null,bool Missing = false,string Suffix = "")
    {
        public override string ToString() => Label + Suffix;
    }

    internal int Source => (system.IsChecked == true && system.IsEnabled ? 1 : 0) +
        (mic.IsChecked == true && mic.IsEnabled ? 2 : 0);
    internal RecordingAudioSelection Audio { get; private set; } = new();
    internal string? Camera => (camera.SelectedItem as Device) is { Missing:false } active ? active.Id : null;
    internal int Corner => corner.SelectedIndex;
    internal bool Clicks => cues.IsChecked == true;
    internal bool SupportsCommands { get; }
    internal string? FastPath { get; private set; }
    internal Func<Task<string?>>? ChooseQuickPath { private get; set; }
    internal Func<Task>? PreparePattern { get; set; }

    // 1.0.1 AuroraWindow.OnLoad adds a Font.Height + 25 band outside
    // the requested client layout. Keep both recording forms on that grid.
    internal const int BannerHeight = 41;
    internal static Grid WithBanner(string title, Control content)
    {
        var banner = SaveWindow.ClassicTitleStrip(title);
        banner.Name = "recordingBanner";
        var body = new Border { Name = "recordingBody", Child = content };
        Grid.SetRow(body,1);
        return new Grid { RowDefinitions = new("Auto,*"), Children = { banner,body } };
    }

    internal RecordingOptions(RecordingAvailability availability, PixelRect region, string folder,
        bool pattern, bool fixture, bool canSample, bool canSystem, bool canMic, string? notice, RecordingAudioDevice[] devices,
        Func<Task<RecordingAudioDevice[]>>? audioQuery = null, Func<Task<Dictionary<string,string>>>? cameraQuery = null,
        bool boardCues = false, string? compactHint = null)
    {
        restoredHint = compactHint;
        this.availability = availability;
        audioDevices = audioQuery ?? (pattern || fixture || RecordingHost.Fixture ? () => Task.FromResult(devices) : RecordingAudioPicker.Query);
        cameraDevices = cameraQuery ?? (fixture ? () => Task.FromResult(new Dictionary<string,string> { ["fixture"]="测试视频" }) : ListCameras);
        Width = 455; Height = 365 + BannerHeight; CanResize = CanMaximize = CanMinimize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = "录制选项";
        ClassicCaptureFields.Apply(this);
        system.IsEnabled = canSystem;
        mic.IsEnabled = canMic;
        cues.IsEnabled = canSample || boardCues;
        SupportsCommands = canSample && DesktopCapture.RecordingClicks.SupportsShortcuts();
        if (SupportsCommands) cues.Content = "显示点击和快捷键提示";
        else if (boardCues)
        {
            cues.Content = "显示点击和快捷键提示（仅实时标注画布）";
            AutomationProperties.SetHelpText(cues, BoardHelp);
        }
        else if (!canSample && DesktopCapture.UsesPortal)
        {
            // Disabled controls cannot reliably show tooltips on Wayland.
            cues.Content = "共享屏幕不自动提示点击和按键，暂停后可手动添加";
            AutomationProperties.SetHelpText(cues,"不采集其他窗口的点击和按键。重新打开 FlyPin 暂停，点“提示…”或“标注”添加左右键和预设快捷键提示，继续录制时显示。");
        }
        ToolTip.SetTip(cues, boardCues ? BoardHelp : SupportsCommands
            ? "仅显示选区内点击，以及与选区相交的前台窗口中的常用快捷键和导航键。普通输入不显示，暂停时停用。"
            : canSample ? "仅显示选区内的点击。按键提示可在标注面板手动插入。"
            : "此录制源请在标注面板手动插入点击和按键提示。");

        normalHint = notice ?? DefaultHint;
        PopulateAudio(devices);
        system.IsCheckedChanged += (_,_) => UpdateDevices();
        mic.IsCheckedChanged += (_,_) => UpdateDevices();
        foreach (var choices in new[] { output,input,camera })
            choices.SelectionChanged += (_,_) => { if (!reading) UpdateDevices(); };
        load.IsEnabled = cameraAllowed = !pattern || fixture;
        if (!load.IsEnabled) load.Content = "此录制源不支持画中画";
        load.Click += async (_,_) => await LoadCameras();
        refresh.Click += async (_,_) => await RefreshDevices();
        ToolTip.SetTip(refresh,"重新读取录音设备和已打开的摄像头列表");
        repair.Click += async (_,_) =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: SaveWindow owner }) return;
            try { await RepairDevices(owner); }
            catch (Exception error) { if (IsVisible) Notice(error.Message); }
        };
        var cancel = new Button { Name="cancel",Content = "取消", IsCancel = true, Width = 104, Height = 36 };
        cancel.Click += (_,_) => Close(false);
        foreach (var choice in new[] { output,input,camera,corner })
        {
            ConfigureChoice(choice);
            choice.MaxDropDownHeight=280;
            choice.HorizontalAlignment=HorizontalAlignment.Stretch;
            choice.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            choice.VerticalAlignment=VerticalAlignment.Top;
            choice.VerticalContentAlignment=VerticalAlignment.Center;
            choice.Height = choice == camera ? 36 : choice == corner ? 35 : 34;
            choice.Bind(BackgroundProperty,choice.GetResourceObservable("FlyPinField"));
            choice.Bind(BorderBrushProperty,choice.GetResourceObservable("FlyPinEdge"));
            choice.Bind(ForegroundProperty,choice.GetResourceObservable("FlyPinLight"));
        }
        AutomationProperties.SetName(camera,"摄像头设备");
        AutomationProperties.SetName(corner,"画中画位置");
        foreach (var button in new[] { start,cancel,load,refresh,repair })
        {
            bool primary = button==start;
            bool small = button==refresh || button==repair;
            button.Height=small ? 25 : 36;
            button.VerticalAlignment=VerticalAlignment.Top;
            button.CornerRadius=new(small ? 7 : 11);
            button.MinHeight=0;
            button.Padding=small ? new(5,0) : new(8,1);
            button.HorizontalContentAlignment=HorizontalAlignment.Center;
            button.VerticalContentAlignment=VerticalAlignment.Center;
            button.Bind(BackgroundProperty,button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinPanel"));
            button.Bind(ForegroundProperty,button.GetResourceObservable(primary ? "FlyPinAccentText" : "FlyPinLight"));
            button.Bind(BorderBrushProperty,button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinEdge"));
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 19, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, start } };
        var info = new Grid { ColumnDefinitions = new("*,Auto,Auto"),ColumnSpacing=4,Children = { hint,repair,refresh } };
        Grid.SetColumn(repair,1);
        Grid.SetColumn(refresh,2);
        foreach (var check in new[] { quick,cues })
        {
            check.Height=36;
            check.VerticalAlignment=VerticalAlignment.Top;
            check.HorizontalAlignment=HorizontalAlignment.Stretch;
            check.Cursor=new Cursor(StandardCursorType.Hand);
            check.Template=new FuncControlTemplate<CheckBox>((box,_) =>
            {
                var tick=new Avalonia.Controls.Shapes.Path
                {
                    Data=Geometry.Parse("M 2,7 L 6,11 L 13,4"), StrokeThickness=2,Name="Tick"
                };
                tick.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,box.GetResourceObservable("FlyPinAccentText"));
                var square=new Border { CornerRadius=new(5),Width=17,Height=17,Margin=new(2,0,6,0),
                    BorderThickness=new(1),Child=tick,Name="Square" };
                square.Bind(BorderBrushProperty,box.GetResourceObservable("FlyPinEdge"));
                var text=new TextBlock {Text=box.Content?.ToString(),VerticalAlignment=VerticalAlignment.Center,
                    TextTrimming=TextTrimming.CharacterEllipsis};
                text.Bind(ForegroundProperty,box.GetResourceObservable(box.IsEnabled?"FlyPinLight":"FlyPinMuted"));
                IDisposable? fill=null;
                void Mark()
                {
                    tick.IsVisible=box.IsChecked==true;
                    fill?.Dispose();
                    fill=square.Bind(BackgroundProperty,box.GetResourceObservable(tick.IsVisible?"FlyPinMint":"FlyPinField"));
                }
                box.IsCheckedChanged += (_,_)=>Mark();
                Mark();
                Grid.SetColumn(text,1);
                return new Grid { ColumnDefinitions=new("25,*"),Background=Brushes.Transparent, Children={square,text} };
            });
        }
        var content = new Grid { Margin = new(18,10,22,22), RowDefinitions = new("43,42,29,46,43,42,52,36"),
            Children = { AudioRow("系统声音",system,output),AudioRow("麦克风",mic,input),info,
                new Grid { Children = { load, camera } },corner,cues,quick,actions } };
        for (int i=0;i<content.Children.Count;i++) Grid.SetRow(content.Children[i],i);
        Content = WithBanner("录制选项",content);
        RecordingToolbar.FitSharedControls(this);
        UpdateDevices();
        start.Click += async (_,_) =>
        {
            if (reading || !start.IsEnabled) return;
            reading = true;
            content.IsEnabled = false;
            try
            {
                FastPath = null;
                if (quick.IsChecked == true)
                {
                    FastPath = ChooseQuickPath != null ? RecordingDestination.Validate(await ChooseQuickPath(),true)
                        : await RecordingDestination.Choose(this, folder, true, default);
                    if (!IsVisible) return;
                    // 1.0.1 leaves the recording flow when Save As is cancelled.
                    if (FastPath == null) { Close(false); return; }
                    await Task.Run(() => RecordingDestination.CheckQuickFolder(FastPath));
                    if (!IsVisible) return;
                }
                // A device may have disappeared while the target path was
                // being chosen. Never substitute the default for a named ID.
                var selected = SoundSelection();
                if (selected.Output!=null || selected.Mic!=null)
                {
                    RecordingAudioDevice[] current;
                    try { current = await audioDevices(); }
                    catch (Exception error)
                    {
                        if (IsVisible) ReportAudioQueryFailure(error.Message);
                        return;
                    }
                    if (!IsVisible) return;
                    audioProblem = null;
                    if (!selected.Matches(current))
                    {
                        PopulateAudio(current);
                        UpdateDevices();
                        return;
                    }
                }
                if (Camera is string id)
                {
                    Dictionary<string,string> connected;
                    try { connected = await ReadCameraChoices(); }
                    catch (Exception error)
                    {
                        if (!IsVisible) return;
                        // Preserve the latest preflight result across unrelated
                        // changes, without treating a failed query as removal.
                        cameraProblem=error.Message;
                        UpdateDevices();
                        return;
                    }
                    if (!IsVisible) return;
                    if (!connected.ContainsKey(id))
                    {
                        PopulateCamera(connected,id);
                        UpdateDevices();
                        return;
                    }
                }
                Audio = selected;
                Close(true);
            }
            catch (Exception e) { Notice(e.Message); }
            finally { reading = false; content.IsEnabled = true; }
        };
    }

    // JadeSelect in 1.0.1 opens below the field and defers changes in the
    // open menu until Enter. Enter/Escape must not reach the dialog buttons.
    private static void ConfigureChoice(ComboBox choice)
    {
        choice.CornerRadius=new(12);
        choice.Cursor=new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetHelpText(choice,"空格或 Alt+下箭头展开；上下选择，Enter 确认，Esc 取消。");
        choice.TemplateApplied+=(_,e)=>
        {
            if (e.NameScope.Find("PART_Popup") is not Popup popup) return;
            popup.Placement=PlacementMode.BottomEdgeAlignedLeft;
            popup.VerticalOffset=3;
        };
        Control Label(object? value)
        {
            var label=new TextBlock { Text=value is Device d ? d.Label : value?.ToString(), VerticalAlignment=VerticalAlignment.Center,
                TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap };
            Control content=label;
            // Reserve the generated ordinal even when the shared name needs
            // ellipsis. A literal "(2)" in the hardware name is not an ordinal.
            if (value is Device { Suffix.Length: >0 } device)
            {
                var suffix=new TextBlock { Text=device.Suffix,VerticalAlignment=VerticalAlignment.Center };
                Grid.SetColumn(suffix,1);
                content=new Grid { ColumnDefinitions=new("*,Auto"),HorizontalAlignment=HorizontalAlignment.Left,
                    Children={label,suffix} };
                AutomationProperties.SetName(content,device.ToString());
            }
            ToolTip.SetTip(content,value?.ToString());
            return content;
        }
        choice.SelectionBoxItemTemplate=new FuncDataTemplate<object>((value,_)=>Label(value));
        choice.ItemTemplate=new FuncDataTemplate<object>((value,_)=>
        {
            var tick=new Avalonia.Controls.Shapes.Path { Data=Geometry.Parse("M 0,4 L 3,7 L 10,0"),StrokeThickness=2,
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center };
            tick.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,choice.GetResourceObservable("FlyPinMint"));
            Grid.SetColumn(tick,1);
            var row=new Grid { ColumnDefinitions=new("*,22"),Children={Label(value),tick},MinHeight=24 };
            void UpdateTick(object? sender,SelectionChangedEventArgs args) => tick.IsVisible=Equals(value,choice.SelectedItem);
            row.AttachedToVisualTree+=(_,_)=>{
                row.Width=Math.Max(50,choice.Bounds.Width-44);
                tick.IsVisible=Equals(value,choice.SelectedItem);
                choice.SelectionChanged+=UpdateTick;
            };
            row.DetachedFromVisualTree+=(_,_)=>choice.SelectionChanged-=UpdateTick;
            return row;
        });
        int preview=-1, previous=-1;
        choice.DropDownOpened+=(_,_)=>previous=preview=choice.SelectedIndex;
        choice.DropDownClosed+=(_,_)=>previous=preview=-1;
        choice.AddHandler(KeyDownEvent,(_,e)=>
        {
            if (!choice.IsEffectivelyEnabled || choice.ItemCount==0) return;
            bool plain=e.KeyModifiers==KeyModifiers.None;
            if (!choice.IsDropDownOpen && (plain && e.Key is Key.Space or Key.F4 or Key.Enter ||
                e.Key==Key.Down && e.KeyModifiers==KeyModifiers.Alt))
            {
                previous=preview=choice.SelectedIndex;
                choice.IsDropDownOpen=true;
            }
            else if (plain && e.Key is Key.Up or Key.Down)
            {
                int from=choice.IsDropDownOpen && preview>=0 ? preview : choice.SelectedIndex;
                int next=Math.Clamp(from+(e.Key==Key.Down?1:-1),0,choice.ItemCount-1);
                if (!choice.IsDropDownOpen) choice.SelectedIndex=next;
                else
                {
                    preview=next;
                    choice.ScrollIntoView(next);
                    choice.ContainerFromIndex(next)?.Focus(NavigationMethod.Directional);
                }
            }
            else if (plain && choice.IsDropDownOpen && e.Key is Key.Enter or Key.Space or Key.Escape)
            {
                int index=e.Key==Key.Escape ? previous : preview;
                if (index>=0 && index<choice.ItemCount) choice.SelectedIndex=index;
                choice.IsDropDownOpen=false;
                choice.Focus();
            }
            else return;
            e.Handled=true;
        },RoutingStrategies.Tunnel);
    }

    private static Grid AudioRow(string label, CheckBox toggle, ComboBox devices)
    {
        var caption = new TextBlock { Text=label,Name=toggle.Name+"Label",Height=34,VerticalAlignment=VerticalAlignment.Top,
            Padding=new(0,8,0,0), Cursor=new Cursor(StandardCursorType.Hand) };
        // A label click commits on release, like the 1.0.1 sound labels.
        // Dragging off a label must not enable recording from that source.
        IPointer? pressed = null;
        caption.PointerPressed += (_,e) =>
        {
            if (pressed!=null || !toggle.IsEffectivelyEnabled ||
                e.GetCurrentPoint(caption).Properties.PointerUpdateKind!=PointerUpdateKind.LeftButtonPressed) return;
            pressed=e.Pointer;
            e.Pointer.Capture(caption);
            e.Handled=true;
        };
        caption.PointerCaptureLost += (_,e) => { if (e.Pointer==pressed) pressed=null; };
        caption.PointerReleased += (_,e) =>
        {
            if (pressed!=e.Pointer || e.InitialPressMouseButton!=MouseButton.Left) return;
            pressed=null;
            var point=e.GetPosition(caption);
            e.Pointer.Capture(null);
            if (toggle.IsEffectivelyEnabled && point.X>=0 && point.X<caption.Bounds.Width &&
                point.Y>=0 && point.Y<caption.Bounds.Height)
                toggle.IsChecked=toggle.IsChecked!=true;
            e.Handled=true;
        };
        AutomationProperties.SetName(toggle,label);
        AutomationProperties.SetName(devices,label+"设备");
        toggle.Width=62;
        toggle.Height=32;
        toggle.Margin=new(0,2,0,0);
        toggle.VerticalAlignment=VerticalAlignment.Top;
        toggle.Cursor=new Cursor(StandardCursorType.Hand);
        toggle.Template=new FuncControlTemplate<CheckBox>((control,_) =>
        {
            var slide=new TranslateTransform();
            var thumb=new Border { Name="Thumb", Width=21,Height=21,CornerRadius=new(11),Background=Brushes.White,
                RenderTransform=slide,HorizontalAlignment=HorizontalAlignment.Left };
            var rail=new Border { Name="Rail", Width=54,Height=27,CornerRadius=new(14), Padding=new(3),
                HorizontalAlignment=HorizontalAlignment.Left,Margin=new(2,0,0,0),Child=thumb };
            var off=Brush.Parse("#45635C");
            void Render()
            {
                bool enabled=control.IsChecked==true;
                slide.X=enabled ? 27 : 0;
                rail.Background=enabled && Application.Current is { } app && app.TryGetResource("FlyPinMint",control.ActualThemeVariant,out var value) &&
                    value is IBrush brush ? brush : off;
                rail.Opacity=control.IsEnabled ? 1 : .5;
            }
            control.IsCheckedChanged += (_,_) => Render();
            control.ActualThemeVariantChanged += (_,_) => Render();
            rail.AttachedToVisualTree += (_,_) => Render();
            Render();
            if (DesktopTheme.Animations)
                slide.Transitions=new Transitions { new DoubleTransition
                    { Property=TranslateTransform.XProperty, Duration=TimeSpan.FromMilliseconds(160) } };
            return rail;
        });
        var row=new Grid { ColumnDefinitions=new("61,62,6,*"),Children={caption,toggle,devices} };
        Grid.SetColumn(toggle,1);
        Grid.SetColumn(devices,3);
        return row;
    }

    private RecordingAudioSelection SoundSelection() => new RecordingAudioSelection(
        (output.SelectedItem as Device)?.Id,(input.SelectedItem as Device)?.Id)
        .ForMode((Source&1)!=0 && !OperatingSystem.IsMacOS(),(Source&2)!=0);

    // A selected endpoint can vanish between accepting the dialog and the
    // worker's first inventory. Restore IDs, never device positions or a path.
    internal async Task RestoreAfterDeviceLoss(RecordingOptions previous, RecordingAudioDevice[] devices)
    {
        foreach (var (from,to) in new[]{(previous.output,output),(previous.input,input),(previous.camera,camera)})
        {
            if (previous.deviceLabels.TryGetValue(from,out var labels)) deviceLabels[to]=new(labels);
            if (previous.deviceSuffixes.TryGetValue(from,out var suffixes)) deviceSuffixes[to]=new(suffixes);
        }
        system.IsChecked=(previous.Source&1)!=0;
        mic.IsChecked=(previous.Source&2)!=0;
        cues.IsChecked=cues.IsEnabled && previous.Clicks;
        quick.IsChecked=previous.FastPath!=null; // Ask for a destination again on Start.
        PopulateAudio(devices,previous.Audio);
        corner.SelectedIndex=previous.Corner;
        if (previous.Camera is string id)
        {
            cameraRequested=true;
            try { PopulateCamera(await ReadCameraChoices(),id); }
            catch (Exception error)
            {
                cameraProblem=error.Message;
                PopulateCamera(new(),id);
            }
        }
        UpdateDevices();
    }

    private void PopulateAudio(RecordingAudioDevice[] devices, RecordingAudioSelection? restore=null)
    {
        foreach (var box in new[] { output,input })
        {
            bool speaker=box==output;
            bool shared=speaker && OperatingSystem.IsMacOS();
            string label=shared ? "由屏幕共享提供" : OperatingSystem.IsWindows() ? "Windows 默认设备" :
                speaker ? "跟随系统默认输出" : "默认麦克风";
            var list=devices.Where(d=>!shared && d is { Valid:true } && d.System==speaker)
                .DistinctBy(d=>d.Id).OrderBy(d=>d.Name).ThenBy(d=>d.Id,StringComparer.Ordinal)
                .Select(d=>(d.Id,d.Name));
            Populate(box,label,list,restore==null ? (box.SelectedItem as Device)?.Id : speaker ? restore.Output : restore.Mic);
        }
    }

    // Keep duplicate labels attached to the same device for this dialog,
    // including while an ID is absent. Never use a menu position as an ID.
    private readonly Dictionary<ComboBox,Dictionary<(string Id,string Name),string>> deviceLabels=new();
    private readonly Dictionary<ComboBox,Dictionary<string,string>> deviceSuffixes=new();

    private void Populate(ComboBox box,string first,IEnumerable<(string Id,string Name)> devices,string? wanted)
    {
        const string unavailable="原设备不可用，请重新选择";
        var all=devices.ToArray();
        var items=new List<Device> { new(first) };
        if (!deviceLabels.TryGetValue(box,out var labels)) deviceLabels[box]=labels=new();
        if (!deviceSuffixes.TryGetValue(box,out var suffixes)) deviceSuffixes[box]=suffixes=new();
        var used=new HashSet<string>(labels.Values,StringComparer.Ordinal) { first,unavailable };
        var duplicates=all.GroupBy(d=>d.Name).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        // Reserve old numbers before new arrivals can claim them. When two
        // groups merge, existing labels (even absent IDs) win, then the
        // selected ID. The menu itself stays in the provider's order.
        foreach (var device in all.OrderByDescending(d=>d.Id==wanted).ThenBy(d=>d.Id,StringComparer.Ordinal))
        {
            if (labels.ContainsKey(device) || !suffixes.TryGetValue(device.Id,out var suffix)) continue;
            if (used.Add(device.Name+suffix)) labels.Add(device,device.Name+suffix);
        }
        foreach (var device in all)
        {
            if (!labels.TryGetValue(device,out var label))
            {
                label=device.Name;
                if (suffixes.ContainsKey(device.Id) || duplicates.Contains(label) || !used.Add(label))
                {
                    int n=used.Contains(device.Name) && labels.ContainsValue(device.Name) ? 2 : 1;
                    do { label=$"{device.Name} ({n++})"; } while (!used.Add(label));
                }
                labels.Add(device,label);
            }
            string suffix=label[device.Name.Length..];
            if (suffix.Length!=0) suffixes[device.Id]=suffix;
            items.Add(new(device.Name,device.Id,Suffix:suffix));
        }
        int index=items.FindIndex(d=>d.Id==wanted);
        if (index<0)
        {
            index=items.Count;
            items.Add(new Device(unavailable,wanted,true));
        }
        box.ItemsSource=items;
        box.SelectedIndex=index;
    }

    private async Task RepairDevices(SaveWindow owner)
    {
        if (repairing || reading || !IsVisible || !repair.IsVisible) return;
        repairing=true;
        UpdateDevices();
        try
        {
            await owner.ShowRuntimeRepair(this);
            if (!IsVisible) return;
            var checkedComponents=await owner.CheckRecordingRepairAsync();
            if (!IsVisible || checkedComponents==availability) return;
            var before=availability;
            availability=checkedComponents;
            if (before.Audio!=availability.Audio)
            {
                bool ready=availability.Audio==null;
                if (OperatingSystem.IsWindows()) system.IsEnabled=mic.IsEnabled=ready;
                else if (OperatingSystem.IsMacOS()) mic.IsEnabled=ready && system.IsEnabled;
                normalHint=ready ? restoredHint ?? DefaultHint : OperatingSystem.IsWindows() ?
                    "录音组件缺失或损坏 · 可修复或静音录制" : "麦克风组件不可用 · 仍可录系统声";
                audioProblem=null;
            }
            if (before.Camera!=availability.Camera) cameraProblem=null;
        }
        finally
        {
            repairing=false;
            if (IsVisible) UpdateDevices();
        }
        // Refresh on this same window. PopulateAudio and PopulateCamera reselect
        // by endpoint ID, even when a repaired backend changes enumeration order.
        // No camera query until the user has explicitly requested its list.
        if (!IsVisible || availability.Missing!=null) return;
        await RefreshDevices();
        if (IsVisible && refresh.IsEnabled) refresh.Focus();
    }

    internal sealed record AudioFailure(int Sources, string Label, string Help, bool DeviceSpecific = false)
    {
        internal static AudioFailure? Permission(string? reply) => reply switch
        {
            "MIC_RESTRICTED" => new(2,"麦克风受限","系统限制了麦克风访问。可取消勾选麦克风后录制。"),
            "MIC_ACCESS_DENIED" => new(2,"麦克风未授权",OperatingSystem.IsMacOS()
                ? "请在系统设置的“隐私与安全性”中检查麦克风权限，或取消勾选麦克风。"
                : "请检查 Windows 麦克风隐私设置和桌面应用访问权限，或取消勾选麦克风。"),
            "MONITOR_ACCESS_DENIED" => new(1,"系统声音访问被拒绝","请检查播放设备的访问权限，或取消勾选系统声音。"),
            _ => null
        };

        internal static AudioFailure? AtStart(string reason, int sources) => reason switch
        {
            "NO_MICROPHONE" => new(2,"麦克风打开失败","请检查输入设备，选择其他麦克风或取消勾选麦克风。",true),
            "NO_MONITOR" => new(1,"系统声音打开失败","请检查播放设备，选择其他输出或取消勾选系统声音。",true),
            "NO_WINDOWS_AUDIO" => new(sources,"音源打开失败","请检查播放设备和麦克风，或关闭有问题的音源再试。",true),
            "NO_AUDIO_SERVICE" => new(sources,"音频服务不可用","请检查 PipeWire 或 PulseAudio，刷新设备或取消录音。"),
            _ => Permission(reason)
        };
    }

    private AudioFailure? openFailure;
    private RecordingAudioSelection failedSelection = new();
    internal void ReportAudioFailure(AudioFailure failure)
    {
        failedSelection = SoundSelection();
        openFailure = failure;
        UpdateDevices();
    }

    private void UpdateDevices()
    {
        bool busy=scanning || repairing;
        repair.IsVisible=availability.Missing!=null || availability.Audio!=null || availability.Camera!=null;
        repair.IsEnabled=!busy;
        // If a selected route disappears, the user can reconnect it or
        // explicitly turn it off. A refresh must not silently start a mute take.
        bool noSystem=serviceProblem is { Tool:not "pacat" }, noMic=serviceProblem!=null;
        if (noMic)
        {
            system.IsEnabled=!noSystem || system.IsChecked==true;
            mic.IsEnabled=mic.IsChecked==true;
        }
        bool unavailable=noSystem && system.IsChecked==true || noMic && mic.IsChecked==true;
        output.IsEnabled=!busy && !noSystem && (Source&1)!=0 && !OperatingSystem.IsMacOS();
        input.IsEnabled=!busy && !noMic && (Source&2)!=0;
        corner.IsEnabled=!busy && Camera!=null;
        if (busy)
        {
            start.IsEnabled=refresh.IsEnabled=load.IsEnabled=camera.IsEnabled=false;
            return;
        }
        load.IsEnabled=cameraAllowed;
        camera.IsEnabled=true;
        bool Missing(ComboBox box) => box.IsEnabled && box.SelectedItem is not Device { Missing:false };
        string? missingAudio=Missing(output) ? "系统声音设备" : Missing(input) ? "麦克风" : null;
        bool missingCamera=camera.IsVisible && Missing(camera);
        // A failed refresh cannot confirm a previous removal. Retain the
        // missing ID as a blocker until a successful scan or explicit choice.
        string? lost=audioProblem==null && missingAudio!=null ? missingAudio :
            cameraProblem==null && missingCamera ? "摄像头" : null;
        start.IsEnabled=!unavailable && missingAudio==null && !missingCamera && availability.Missing==null &&
            (Camera==null || availability.Camera==null);
        refresh.IsEnabled=availability.Missing==null && (refreshAudio!=null || system.IsEnabled || mic.IsEnabled || cameraRequested);
        var warnings=new List<string>();
        if (availability.Missing!=null) warnings.Add("录屏组件不可用，请修复组件。");
        if (Camera!=null && availability.Camera!=null && cameraProblem==null) warnings.Add("画中画组件不可用，请修复组件或关闭摄像头。");
        if (lost!=null) warnings.Add(lost+"已断开，请重新选择或刷新设备。");
        if (serviceProblem!=null) warnings.Add(serviceProblem.Notice +
            (unavailable ? "，请刷新设备或关闭不可用的音源。" : "，恢复后请刷新设备。"));
        if (audioProblem!=null) warnings.Add(audioProblem);
        if (cameraProblem!=null)
        {
            if (cameraProblem==CameraDevices.MissingStableIdException.Notice) warnings.Insert(0,cameraProblem);
            else warnings.Add(cameraProblem);
        }
        if (openFailure is { } failure)
        {
            // A device open error belongs to the rejected route. A refresh can
            // reorder or rename endpoints without changing that route.
            var current = SoundSelection();
            if ((Source & failure.Sources) != failure.Sources ||
                failure.DeviceSpecific && ((failure.Sources & 1) != 0 && current.Output != failedSelection.Output ||
                                           (failure.Sources & 2) != 0 && current.Mic != failedSelection.Mic))
                openFailure = null;
        }
        if (warnings.Count==0 && openFailure != null)
        {
            Notice(openFailure.Label);
            ToolTip.SetTip(hint, restoredHint == null ? openFailure.Help : restoredHint+" "+openFailure.Help);
        }
        else Notice(warnings.Count==0 ? normalHint : string.Join(" ",warnings));
    }

    internal void ReportAudioQueryFailure(string message)
    {
        audioProblem=message;
        UpdateDevices();
    }

    private void Notice(string value)
    {
        // Keep the recovery command visible beside device errors. The
        // repair and refresh buttons share this row with the message.
        if (restoredHint != null && value != restoredHint)
        {
            if (value.StartsWith(CameraDevices.MissingStableIdException.Notice,StringComparison.Ordinal))
            {
                hint.Text = "视频设备缺少稳定标识 · " + (restoredHint.Contains("F8") ? "F8 暂停" : "重开可暂停");
                ToolTip.SetTip(hint,restoredHint + " " + value);
                return;
            }
            var action = restoredHint.Contains("F8") ? "按 F8 暂停 · " : "重新打开 FlyPin 可暂停 · ";
            hint.Text = action + (value switch
            {
                "麦克风组件不可用 · 仍可录系统声" => "缺麦克风组件，可录系统声",
                "录音组件缺失或损坏 · 可修复或静音录制" => "录音组件异常，可静音录制",
                _ => value
            });
            ToolTip.SetTip(hint,restoredHint + " " + value);
            return;
        }
        hint.Text = value;
        ToolTip.SetTip(hint,value);
    }

    private static async Task<Dictionary<string,string>> ListCameras()
    {
#if FLYPIN_WAYLAND_CAMERA_OBSERVER
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CLOCK_CAMERA_UI")=="1" &&
            Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_NATIVE_PAUSED")=="1" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted")
            return new() { ["fixture"]="测试视频" };
#endif
        if (OperatingSystem.IsWindows())
            return await CameraDevices.WindowsList(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"));
        if (OperatingSystem.IsMacOS())
            return await CameraDevices.MacList(Path.Combine(AppContext.BaseDirectory,"env","recorder","FlyPin.Camera"));
        return CameraDevices.LinuxChoices().ToDictionary(id=>id,id=>Path.GetFileName(id).Replace("-video-index0",""));
    }

    private async Task<Dictionary<string,string>> ReadCameraChoices()
    {
        try
        {
            var found=await cameraDevices();
            cameraProblem=null;
            return found;
        }
        catch (CameraDevices.MissingStableIdException error)
        {
            // The scan succeeded with no stable IDs. Let both refresh and
            // preflight retain a previous selection as missing, not active.
            cameraProblem=error.Message;
            return [];
        }
    }

    private void PopulateCamera(Dictionary<string,string> found,string? wanted)
    {
        bool empty=found.Count==0 && wanted==null;
        camera.IsDropDownOpen=false;
        camera.IsVisible=!empty;
        load.IsVisible=empty;
        if (empty) load.Content=cameraProblem==null ? "未发现摄像头，点击重试" : "重新读取摄像头";
        Populate(camera,"关闭摄像头",found.Select(x=>(x.Key,x.Value)),wanted);
    }

    internal Task LoadCameras() => Scan(true);

    private Task RefreshDevices() => Scan(false);

    private async Task Scan(bool camerasOnly)
    {
        if (reading || repairing || !IsVisible || camerasOnly && (!load.IsVisible || !load.IsEnabled)) return;
        reading=scanning=true;
        if (camerasOnly) { cameraRequested=true; load.Content="正在读取设备…"; }
        UpdateDevices();
        try
        {
            if (!camerasOnly && refreshAudio!=null)
            {
                var issue=await refreshAudio();
                if (!IsVisible) return;
                serviceProblem=issue;
                audioProblem=null;
                system.IsEnabled=issue==null || issue.Tool=="pacat" || system.IsChecked==true;
                mic.IsEnabled=issue==null || mic.IsChecked==true;
                normalHint=restoredHint ?? DefaultHint;
            }
            if (!camerasOnly && (serviceProblem==null || serviceProblem.Tool=="pacat") && (system.IsEnabled || mic.IsEnabled) &&
                (!OperatingSystem.IsMacOS() || availability.Audio==null))
            {
                try
                {
                    var connected=await audioDevices();
                    if (!IsVisible) return;
                    PopulateAudio(connected);
                    audioProblem=null;
                }
                catch (Exception error)
                {
                    if (!IsVisible) return;
                    audioProblem=error.Message;
                }
            }
            // Audio and video are independent. A failed audio query must not
            // prevent reconnecting a camera or turn all endpoints into defaults.
            if (!cameraRequested) return;
            if (availability.Camera!=null) throw new IOException("画中画组件不可用，请先修复组件。");
            var wanted=(camera.SelectedItem as Device)?.Id;
            var found=await ReadCameraChoices();
            if (!IsVisible) return;
            PopulateCamera(found,wanted);
            if (camerasOnly && camera.IsVisible)
            {
                camera.IsEnabled=true;
                camera.Focus();
                camera.IsDropDownOpen=true;
            }
        }
        catch (Exception error)
        {
            if (!IsVisible) return;
            if (load.IsVisible) load.Content="重新读取摄像头";
            cameraProblem=error.Message;
        }
        finally
        {
            reading=scanning=false;
            if (IsVisible) UpdateDevices();
        }
    }
}
