using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Diagnostics;

namespace FlyPin.Desktop;

public partial class SaveWindow : Window
{
    private static readonly string[] Extensions = [".png", ".jpg", ".bmp", ".tif", ".gif", ".pdf"];
    private ImageSaveHistory history = ImageSaveHistory.Load();
    private SKBitmap? source;
    private Bitmap? preview;
    private int rotation;
    private bool? scrollAxis;
    private bool adjusting;

    internal static bool IsCompositionKey(Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape) ||
            e.Source is not Visual source) return false;
        var input=source as TextBox ?? source.FindAncestorOfType<TextBox>();
        return input!=null && (WindowsImeSession.Active(input) || input.GetVisualDescendants().OfType<TextPresenter>()
            .Any(p=>!string.IsNullOrEmpty(p.PreeditText)));
    }

    internal static void ConfigureEditor(TextBox field)
    {
        WindowsImeSession.Watch(field);
        // Some Wayland keyboards also deliver Escape as an ASCII text event.
        // Leave KeyDown and IME composition cancellation to the focused control.
        field.AddHandler(Avalonia.Input.InputElement.TextInputEvent, (_, e) =>
        {
            if (e.Text == "\u001b") e.Handled = true;
        }, RoutingStrategies.Tunnel);

        // With a selection, End can collapse to its start before an IME commit.
        field.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) =>
        {
            // The IME receives native messages first. A routed key that reaches
            // an empty presenter must not insert a newline or close the dialog.
            if (e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape &&
                WindowsImeSession.Active(field)) { e.Handled = true; return; }
            if (field.AcceptsReturn || e.Key != Avalonia.Input.Key.End || e.KeyModifiers != Avalonia.Input.KeyModifiers.None ||
                field.SelectionStart == field.SelectionEnd) return;
            int end = field.Text?.Length ?? 0;
            field.SelectionStart = field.SelectionEnd = field.CaretIndex = end;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        // Let the focused IME and TextBox see Enter first. While a candidate
        // is still pending, don't bubble that key up to a default button.
        field.KeyDown += (_, e) =>
        {
            if (IsCompositionKey(e)) e.Handled = true;
        };

        ConfigureTextMenu(field);
    }

    public SaveWindow()
    {
        InitializeComponent();
        ConfigurePreviewZoom();
        BeforeEncoding.Click += async (_, _) => await ShowBeforeEncoding();
        AfterEncoding.Click += (_, _) => ShowAfterEncoding();
        if (Portable.Notice is { } notice)
        {
            ProfileNotice.Text = notice + "  ·  " + Portable.Data;
            ToolTip.SetTip(ProfileNotice, ProfileNotice.Text);
            ProfileNotice.IsVisible = true;
        }
        ConfigureEditor(Folder);
        ConfigureEditor(Stem);
        RefreshRecordingAvailability();
        if (DesktopCapture.UsesPortal)
        {
            Record.Content = "窗口录屏";
            ToolTip.SetTip(Record, "选择共享窗口后框选录制区域，默认不录声音和摄像头  Ctrl+Shift+R");
        }
        if (!DesktopCapture.UsesPortal && (Screens.Primary ?? Screens.All.FirstOrDefault()) is { } primary)
        {
            var available = primary.WorkingArea.Intersect(primary.Bounds);
            double factor = OperatingSystem.IsMacOS() ? 1 : primary.Scaling;
            if (available.Width > 0 && available.Height > 0)
            {
                Width = Math.Clamp(available.Width / factor - 16, MinWidth, Width);
                Height = Math.Clamp(available.Height / factor - 48, MinHeight, Height);
            }
        }
        SizeChanged += (_, e) => ArrangeRecordingActions(e.NewSize.Width);
        var lastFolder = ResolvePlace(history.LastFolder);
        Folder.Text = Path.IsPathFullyQualified(lastFolder) ? lastFolder :
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        Format.ItemsSource = new[] { "PNG", "JPEG", "BMP", "TIFF", "GIF", "PDF" };
        Format.SelectedIndex = Math.Max(0, Array.IndexOf(Extensions, NormalizeExtension(history.LastFormat)));
        RefreshPlaces();
        Folder.TextChanged += (_, _) =>
        {
            ToolTip.SetTip(Folder, Folder.Text);
            if (!FolderComparer.Equals(missingPlace, CurrentFolder)) ClearMissingPlace();
            UpdateFavorite();
        };
        if (Path.IsPathFullyQualified(lastFolder))
            Opened += CheckInitialFolder;
        void CheckInitialFolder(object? sender, EventArgs e)
        {
            Opened -= CheckInitialFolder;
            CheckSavedFolder(CurrentFolder);
        }
        JpegOptions.IsVisible = Format.SelectedIndex == 1;
        Format.SelectionChanged += (_, _) => {
            JpegOptions.IsVisible = Format.SelectedIndex == 1;
            UpdatePreview();
        };
        JpegQuality.ValueChanged += (_, _) => { if (Format.SelectedIndex == 1) UpdatePreview(); };
        Units.SelectionChanged += (_, _) => SwitchUnits();
        Locked.IsCheckedChanged += (_, _) => SizeChangedByUser(true);
        PixelsWide.ValueChanged += (_, _) => SizeChangedByUser(true);
        PixelsHigh.ValueChanged += (_, _) => SizeChangedByUser(false);
        CopyCommand.IsVisible = WindowSharing.IsVisible = DesktopCapture.UsesPortal;
        Closing += (_, e) => {
            if (pinEditor != null) { e.Cancel = true; pinEditor.Activate(); return; }
            if (savingImage)
            {
                e.Cancel = true;
                closeAfterWrite = true;
                Report("正在写入图片，保存成功后关闭。");
                return;
            }
            if (pendingArchives > 0)
            {
                e.Cancel = true;
                closeAfterArchives = true;
                Report("正在留存截图，处理完成后关闭。");
                return;
            }
            if (pendingSelection is { } selection)
            {
                // Give the portal a chance to process Request.Close before the
                // last window exits. Only the selection phase is interruptible.
                e.Cancel = true;
                exitAfterSelection = true;
                selection.Cancel();
                return;
            }
            if (TryCloseToTray(e) || KeepDocumentHost(e)) return;
            choosingLive?.Cancel();
            questions?.Close();
            ReleaseBindings();
            foreach (var pin in pins.ToArray()) pin.ExitSession();
        };
        AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) => {
            if (IsCompositionKey(e)) return;
            if (e.Key == Avalonia.Input.Key.F1 && TryCopySaveFailure())
            {
                e.Handled = true;
                return;
            }
            if (CropLayer.IsVisible && e.Key is Avalonia.Input.Key.Escape or Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                if (classicImageSave && e.Key == Avalonia.Input.Key.Enter) ApplyClassicCropOrCancel();
                else CancelCrop();
                return;
            }
            if (e.Key!=Avalonia.Input.Key.Escape || choosingLive==null || DesktopCapture.UsesPortal) return;
            e.Handled=true;
            choosingLive.Cancel();
        }, RoutingStrategies.Tunnel);
        KeyDown += (_, e) => {
            if (selectionOcr != null && e.Key == Avalonia.Input.Key.Escape && !CropLayer.IsVisible)
            {
                selectionOcr.Cancel();
                Report("已取消识字，截图已保留。");
                e.Handled = true;
                return;
            }
            // Workbench.ProcessCmdKey leaves editing commands with the note.
            // In particular, Ctrl+S / Ctrl+P must not export or print a sheet.
            if (workbench && workbenchNote?.IsKeyboardFocusWithin == true && e.Key != Avalonia.Input.Key.F1) return;
            if (HandleInkShortcut(e) || HandleOutputShortcut(e)) return;
            if (pinExport)
            {
                if (e.Key == Avalonia.Input.Key.Escape) { Close(); e.Handled = true; }
                return;
            }
            if (e.Key == Avalonia.Input.Key.O &&
                (e.KeyModifiers == (Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift) ||
                 e.KeyModifiers == (Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Shift)))
            {
                e.Handled = true;
                OpenImagePins(this, e);
                return;
            }
            if (workbench && e.Key == Avalonia.Input.Key.E && e.KeyModifiers == (Avalonia.Input.KeyModifiers.Shift |
                (OperatingSystem.IsMacOS() ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control)))
            {
                e.Handled = true;
                RecoverRecording(this, e);
                return;
            }
            if (e.Key == Avalonia.Input.Key.P && e.KeyModifiers == (Avalonia.Input.KeyModifiers.Shift |
                (OperatingSystem.IsMacOS() ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control)))
            {
                e.Handled = true;
                PrintPreviewImage(this, e);
                return;
            }
            if (e.Key == Avalonia.Input.Key.J &&
                (e.KeyModifiers == (Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift) ||
                 e.KeyModifiers == (Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Shift)))
            {
                e.Handled = true;
                ChooseRecording(this, e);
                return;
            }
            if (e.Key == Avalonia.Input.Key.I && DesktopKeys.Command(e, Avalonia.Input.KeyModifiers.Alt))
            {
                e.Handled = true;
                OpenProfileImport();
                return;
            }
            if (e.KeyModifiers is Avalonia.Input.KeyModifiers.Control or Avalonia.Input.KeyModifiers.Meta &&
                e.Key is Avalonia.Input.Key.J or Avalonia.Input.Key.P)
            {
                e.Handled = true;
                if (e.Key == Avalonia.Input.Key.J) JoinImages(this, e);
                else PrintImage(this, e);
                return;
            }
            if (PortableLaunch.Managed && e.Key == Avalonia.Input.Key.U && DesktopKeys.Command(e, Avalonia.Input.KeyModifiers.Alt))
            {
                e.Handled = true;
                ShowUpdateSettings();
                return;
            }
            if (PortableLaunch.Managed && (e.Key == Avalonia.Input.Key.U || e.Key == Avalonia.Input.Key.B) &&
                DesktopKeys.Command(e, Avalonia.Input.KeyModifiers.Shift))
            {
                e.Handled = true;
                CheckPortableUpdate(e.Key == Avalonia.Input.Key.B);
                return;
            }
            if (IsQuickSave(e))
            {
                e.Handled = true;
                QuickEditor(this,e);
                return;
            }
            if (LocalWindowCast.Supported && e.Key==Avalonia.Input.Key.L && DesktopKeys.Command(e, Avalonia.Input.KeyModifiers.Shift))
            {
                e.Handled=true;
                StartLive();
                return;
            }
            if (e.Key==Avalonia.Input.Key.H && e.KeyModifiers is Avalonia.Input.KeyModifiers.Control or Avalonia.Input.KeyModifiers.Meta)
            {
                e.Handled = true;
                ShowReviewHistory();
                return;
            }
            if (e.Key==Avalonia.Input.Key.G && (e.KeyModifiers & (Avalonia.Input.KeyModifiers.Control|Avalonia.Input.KeyModifiers.Meta))!=0)
            {
                e.Handled=true;
                ShowGroups();
                return;
            }
            if (e.Key == Avalonia.Input.Key.OemComma && DesktopKeys.Command(e) &&
                (GlobalF1.IsVisible || waylandShortcutsReady))
            {
                e.Handled = true;
                if (waylandShortcutsReady) ShowPreferences();
                else EditBindings(this,e);
                return;
            }
            if (TryLocalShortcut(e)) e.Handled = true;
        };
        Closed += (_, _) =>
        {
            closed = true;
            ResetBoard();
            ResetWorkbenchReview();
            selectionOcr?.Cancel();
            opening?.Cancel();
            rendering?.Cancel();
            folderPicker?.Cancel();
            ClearEncodingViews();
            encoded = null;
            Preview.Source = null;
            preview?.Dispose();
            source?.Dispose();
            uncropped?.Dispose();
            suspended?.Crop?.Dispose();
            suspended = null;
            preview = null;
            source = uncropped = null;
        };
    }

    private string? lastRecording;

    private void RecordingSaved(string path, string? encoder = null)
    {
        Report("已保存   " + Path.GetFileName(path) + (encoder == null ? "" : "   ·   " + encoder));
        lastRecording = path;
        EditLastRecording.IsVisible = true;
    }

    private void ChooseRecording(object? sender, RoutedEventArgs e) => OpenVideoEditor(null);
    private void EditSavedRecording(object? sender, RoutedEventArgs e) => OpenVideoEditor(lastRecording);

    private async void OpenVideoEditor(string? path)
    {
        if (closed || pinExport || loadingImage || savingImage || capturing || CaptureDialog != null || !IsEnabled) return;
        RefreshRecordingAvailability();
        try { await EditVideoAsync(path); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Report(error.Message); }
    }

    internal void Report(string message)
    {
        if (failedSave is { } error)
        {
            Title = error.Title;
            failedSave = null;
        }
        if (lastRecording != null)
        {
            EditLastRecording.IsVisible = false;
            lastRecording = null;
        }
        if (quickLocation != null) { quickLocation = null; ToolTip.SetTip(Message,null); }
        DesktopTheme.Status(Message, message.StartsWith("已保存"));
        Message.Text = message;
    }

    private async void ChooseImage(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = "打开图片或截图记录", FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.png","*.jpg","*.jpeg","*.webp","*.bmp","*.gif","*.tif","*.tiff","*.flypin"] }]
            });
            string? path;
            try { path = files.FirstOrDefault()?.TryGetLocalPath(); }
            finally { foreach (var file in files) file.Dispose(); }
            if (!closed && path != null) await OpenImageAsync(path);
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private async void ChooseFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var previous = CurrentFolder;
            var path = await PickFolder("选择保存目录");
            if (!closed && path != null && FolderComparer.Equals(CurrentFolder, previous)) Folder.Text = path;
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private static readonly StringComparer FolderComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private string CurrentFolder => Path.TrimEndingDirectorySeparator((Folder.Text ?? "").Trim());

    // Older portable profiles store paths relative to the executable, sometimes
    // using Windows separators. Resolve env/data against the active profile only.
    internal static string ResolvePlace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (Path.IsPathFullyQualified(value)) return Path.TrimEndingDirectorySeparator(value);
        var parts = value.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "env" || parts[1] != "data" ||
            value.StartsWith('/') || value.StartsWith('\\') ||
            parts.Any(part => part is "." or ".." || part.Contains(':'))) return value;
        return parts.Skip(2).Aggregate(Portable.Data, (folder, segment) => Path.Combine(folder, segment));
    }

    internal static string StoredPlace(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(folder);
        var root = Path.TrimEndingDirectorySeparator(Portable.Data);
        if (FolderComparer.Equals(path, root)) return "env/data";
        if (path.Length <= root.Length || !FolderComparer.Equals(path[..root.Length], root) ||
            !Path.EndsInDirectorySeparator(path[..(root.Length + 1)])) return folder;
        string relative = "env/data/" + path[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        // Keep native paths with literal backslashes, colons or ambiguous components intact.
        return FolderComparer.Equals(ResolvePlace(relative), path) ? relative : folder;
    }

    private static bool SameFolder(string? path, string current) =>
        !string.IsNullOrWhiteSpace(path) && FolderComparer.Equals(ResolvePlace(path), current);

    private void UpdateFavorite() =>
        Favorite.Content = history.Favorites.Any(path => SameFolder(path, CurrentFolder)) ? "取消收藏" : "收藏";

    private void RefreshPlaces()
    {
        var places = new List<(string Path, string Label, string Category)>();
        var seen = new HashSet<string>(FolderComparer);
        var favorites = history.Favorites.ToHashSet(FolderComparer);
        foreach (var stored in history.Favorites.Concat(history.Recent).Append(history.LastFolder))
        {
            var path = ResolvePlace(stored);
            if (path.Length == 0 || !seen.Add(path)) continue;
            var label = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            places.Add((path, label.Length == 0 ? path : label, favorites.Contains(stored) ? "收藏" : "最近"));
        }
        var duplicates = places.GroupBy(p => p.Label, FolderComparer)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(FolderComparer);
        var entries = new List<ComboBoxItem>();
        foreach (var (path, label, category) in places)
        {
            var item = new ComboBoxItem { Content = $"{category} · {(duplicates.Contains(label) ? path : label)}", Tag = path };
            ToolTip.SetTip(item, path);
            entries.Add(item);
        }
        Recent.ItemsSource = entries;
        UpdatePlaceButtons();
        UpdateFavorite();
    }

    private async void ToggleFavorite(object? sender, RoutedEventArgs e) => await ToggleFavoriteAsync();

    private async Task ToggleFavoriteAsync()
    {
        var path = CurrentFolder;
        bool removed = history.Favorites.Any(p => SameFolder(p, path));
        bool usable = removed || await FolderAvailable(path);
        if (closed || !FolderComparer.Equals(path, CurrentFolder) ||
            removed != history.Favorites.Any(p => SameFolder(p, path))) return;
        if (!usable)
        {
            Report("请先选择可用的完整目录。");
            return;
        }
        try
        {
            history.Update(next => {
                next.Favorites.RemoveAll(p => SameFolder(p, path));
                if (!removed) next.Favorites.Insert(0, StoredPlace(path));
            });
        }
        catch (Exception ex)
        {
            Report("收藏更新失败。" + ex.Message);
            return;
        }
        ForgetRelink();
        RefreshPlaces();
        if (!HasPlace(path)) ClearMissingPlace();
        Report(removed ? "已取消收藏" : "已收藏当前目录");
    }

    private async void UseDesktop(object? sender, RoutedEventArgs e)
    {
        var previous = CurrentFolder;
        var path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolderOption.DoNotVerify);
        bool available = await FolderAvailable(path);
        if (closed || !FolderComparer.Equals(previous, CurrentFolder)) return;
        if (available) Folder.Text = path;
        else Report("未找到桌面目录，请点击更改选择保存路径。");
    }

    private void SelectRecent(object? sender, SelectionChangedEventArgs e)
    {
        if (Recent.SelectedItem is not ComboBoxItem { Tag: string path }) return;
        Folder.Text = path;
        Recent.SelectedIndex = -1;
        ClearMissingPlace();
        CheckSavedFolder(CurrentFolder);
    }

    private bool canReactivate;
    internal Action? PauseSharedScreen { get; set; }
    internal Action? RecallRecordingControls { get; set; }

    internal void ListenForActivation(DesktopActivation channel)
    {
        channel.Listen(action => Avalonia.Threading.Dispatcher.UIThread.Post(async () => {
            if (action == DesktopAction.UnsupportedDocument) RejectDocuments();
            else if (PauseSharedScreen is { } pause) pause();
            else if (action == DesktopAction.Open && RecallRecordingControls is { } recall) recall();
            else if (action == DesktopAction.Open) RepeatLaunch();
            else
            {
                if (action == DesktopAction.Custom) await DismissLaunchNotice();
                ActivateDesktop(action);
            }
        }), (files, pin) => Avalonia.Threading.Dispatcher.UIThread.Post(async () => {
            await DismissLaunchNotice();
            OpenDocuments(files, pin);
        }));
        canReactivate = true;
        if (DesktopCapture.UsesPortal)
        {
            Record.Content = "屏幕录制";
            ToolTip.SetTip(Record, "选择窗口或显示器。拖选区域或按 Enter 录制全部，默认不录声音和摄像头。");
        }
    }

    internal void ActivateDesktop(DesktopAction action)
    {
        if (closed) return;
        if ((action is DesktopAction.Capture or DesktopAction.Copy) && TryForegroundSnapshot()) return;
        if (action is DesktopAction.Pin or DesktopAction.Restore or DesktopAction.ClosePins)
        {
            InvokeShortcut(action == DesktopAction.Pin ? 1 : action == DesktopAction.Restore ? 3 : 4);
            return;
        }
        if (action is DesktopAction.Custom or DesktopAction.Copy && CaptureDialog == null &&
            (!IsEnabled || OwnedWindows.Any(w => w.IsVisible) || questions?.OwnedWindows.Any(w => w.IsVisible) == true))
            return;
        ActivateEditor(action != DesktopAction.Open, delayed: action == DesktopAction.Custom, copyOnly: action == DesktopAction.Copy);
    }

    private Action? pushLayer;
    private Action? captureDialog;
    internal Action? CaptureDialog
    {
        get => pinEditor?.CaptureDialog ?? settingsCaptures.LastOrDefault().Snapshot ?? captureDialog;
        set => captureDialog = value;
    }
    private bool capturing, closed, exitAfterSelection;
    private CancellationTokenSource? pendingSelection;

    private static string CaptureCommand(DesktopAction action = DesktopAction.Capture)
    {
        var command = Environment.ProcessPath ?? throw new IOException("无法读取程序路径。");
        var mount = Environment.GetEnvironmentVariable("APPDIR");
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(mount) &&
            Path.IsPathFullyQualified(mount) && Path.GetFullPath(mount) != "/" &&
            command.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount)) + "/", StringComparison.Ordinal))
        {
            // The mounted executable disappears on exit. Only use APPIMAGE
            // when this process actually belongs to the indicated AppDir.
            var file = Environment.GetEnvironmentVariable("APPIMAGE");
            if (string.IsNullOrEmpty(file) || !Path.IsPathFullyQualified(file) || !File.Exists(file))
                throw new IOException("找不到 AppImage 文件，请重新启动后复制截图命令。");
            command = file;
        }
        static string Quote(string path)
        {
            if (path.Any(char.IsControl)) throw new IOException("程序路径包含控制字符，无法复制快捷键命令。");
            if (OperatingSystem.IsWindows()) return "\"" + path + "\"";
            return "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("$", "\\$").Replace("`", "\\`") + "\"";
        }
        string launch = Quote(command);
        if (Path.GetFileNameWithoutExtension(command) == "dotnet")
            launch += " " + Quote(typeof(Program).Assembly.Location);
        return launch + (action switch {
            DesktopAction.Custom => " --capture-custom",
            DesktopAction.Copy => " --capture-copy",
            DesktopAction.Pin => " --pin-clipboard",
            DesktopAction.Restore => " --restore-pin",
            DesktopAction.ClosePins => " --close-pins",
            _ => " --capture"
        });
    }

    private async Task CopyCommandAsync(DesktopAction action = DesktopAction.Capture)
    {
        var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
        await clipboard.SetTextAsync(CaptureCommand(action));
        Report("已复制命令，请粘贴到系统自定义快捷键设置。");
    }

    private async void CopyCaptureCommand(object? sender, RoutedEventArgs e)
    {
        var action = (sender as MenuItem)?.Tag switch {
            "Custom" => DesktopAction.Custom,
            "Copy" => DesktopAction.Copy,
            "Pin" => DesktopAction.Pin,
            "Restore" => DesktopAction.Restore,
            "ClosePins" => DesktopAction.ClosePins,
            _ => DesktopAction.Capture
        };
        try { await CopyCommandAsync(action); }
        catch (Exception ex) { Report(ex.Message); }
    }

    private QuestionWindow? questions;

    private void RecognizeText(object? sender, RoutedEventArgs e)
    {
        if (source == null) { Report("请先截图或打开一张图片。"); return; }
        if (workbench) { OpenClassicText(); return; }
        try
        {
            if (!flipX && !flipY) new OcrWindow(SKImage.FromBitmap(source),rotation) { Archive = currentArchive }.Show(this);
            else
            {
                using var image = CurrentPixels();
                new OcrWindow(SKImage.FromBitmap(image!),0) { Archive = currentArchive }.Show(this);
            }
        }
        catch (Exception error) { Report(error.Message); }
    }

    private void AskImage(object? sender, RoutedEventArgs e)
    {
        if (questions == null)
        {
            ShowQuestions();
        }
        else if (HasWaylandWindow)
        {
            RestoreWaylandWindow(questions);
            return;
        }
        if (questions == null) return;
        questions.RestoreForeground();
    }

    private void DelayScreen(object? sender, RoutedEventArgs e) => ActivateDesktop(DesktopAction.Custom);
    private void CopyScreen(object? sender, RoutedEventArgs e) => ActivateDesktop(DesktopAction.Copy);

    private void CaptureScreen(object? sender, RoutedEventArgs e) => ActivateEditor(true);

    private async void RecordRegion(object? sender, RoutedEventArgs e)
    {
        if (capturing || closed) return;
        try
        {
            var original = source;
            var location = CurrentReviewAnchor();
            if (!await CanOpenRecording() || closed || capturing) return;
            if (original != source || location != CurrentReviewAnchor())
                throw new IOException("修复期间原截图或位置已变化，请重新选择录屏区域。");
            if (!workbench || DesktopCapture.UsesPortal || CurrentReviewAnchor() is not { Shape: null } anchor)
            {
                await Capture(record: true,portalWorkbench:workbench && DesktopCapture.UsesPortal && original != null);
                return;
            }
            var displays = DesktopCapture.Displays(Screens,false).Areas;
            var target = ResolveRecordingAnchor(anchor, displays);
            // The monitor projection can lose the original desktop coordinates and
            // window identity. Keep both until the user confirms recording options.
            await Capture(fixture:target.Display, select:size => target.Region(size), record:true,
                recordingAnchor:anchor);
        }
        catch (OperationCanceledException) { Report("录屏选区已取消。"); }
        catch (Exception ex) { Report(ex.Message); }
    }

    private void ScrollVertical(object? sender, RoutedEventArgs e) => ActivateEditor(true, false);
    private void ScrollHorizontal(object? sender, RoutedEventArgs e) => ActivateEditor(true, true);

    internal async void ActivateEditor(bool capture, bool? horizontal = null, bool delayed = false, bool copyOnly = false)
    {
        if (closed) return;
        if (capture && horizontal == null && CaptureDialog is { } snapshot)
        {
            snapshot();
            return;
        }
        if (capture && horizontal == null && !delayed && !copyOnly && scrollController is { } controller)
        {
            controller.Recall();
            return;
        }
        if (pinEditor != null || quickBusy || pinExport) return;
        if (capturing)
        {
            if (capture && !delayed && !copyOnly && horizontal == null) pushLayer?.Invoke();
            return;
        }
        if (capture && !delayed && !copyOnly && horizontal == null && questions is { IsVisible: true })
        {
            questions.CaptureNext();
            return;
        }
        if (!capture && HasWaylandWindow && IsVisible)
        {
            RestoreWaylandWindow(this);
            return;
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!capture) { Show(); Activate(); return; }
        try { await Capture(horizontal: horizontal, delayed: delayed, copyOnly: copyOnly); }
        catch (OperationCanceledException) { Report("截图已超时，请重试。"); }
        catch (Exception ex) { ShowDesktopError(ex.Message); }
    }

    internal async Task Capture(PixelRect? fixture = null, Func<PixelSize, PixelRect?>? select = null,
        TimeSpan? limit = null, bool? horizontal = null, bool record = false, Action<SKBitmap>? attachment = null,
        CancellationToken cancel = default, ReviewCapture? review = null, bool delayed = false, bool copyOnly = false,
        Action<RegionAction>? completed = null, ReviewAnchor? recordingAnchor = null,
        ReviewAnchor? portalScroll = null, bool portalWorkbench = false)
    {
        if (capturing || closed) return;
        selectionOcr?.Cancel();
        using var selection = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        pendingSelection = selection;
        bool restore = IsVisible;
        var recordingSource = portalWorkbench && record && DesktopCapture.UsesPortal ? source : null;
        var recordingLocation = recordingSource != null ? CurrentReviewAnchor() : null;
        var previousFocus = restore ? FocusManager?.GetFocusedElement() : null;
        bool workbenchCapture = workbench && !pinExport && !record && horizontal == null &&
            review == null && fixture == null && select == null;
        // Workbench.NoOverlay(keepChat:true) hid the board even when F1
        // came from the page behind both FlyPin windows. Keep that page
        // as the passive command owner and the return target on cancellation.
        bool questionCapture = restore && workbenchCapture &&
            !delayed && !copyOnly && attachment != null && questions is { IsVisible: true };
        bool keepSource = questionCapture && !IsActive;
        var sourceFocus = (!restore || keepSource) && workbenchCapture && !delayed &&
            (attachment == null || questions is { IsVisible: true })
            ? WindowsSelectionFocus.Remember() : null;
        using var macFocus = OperatingSystem.IsMacOS() && (!restore || keepSource) && workbenchCapture && !delayed &&
            (attachment == null || questions is { IsVisible:true, IsActive:false })
            ? MacPointer.SelectionFocus.Remember(attachment == null ? null : questions) : null;
        SKBitmap? refreshedFrame = null;
        SelectionDelivery? delivery = null;
        capturing = true;
        try
        {
            DelayedCapture.Request? request = null;
            bool trayCapture = restore && workbenchCapture && (attachment == null || questionCapture);
            if (delayed)
            {
                request = await DelayedCapture.Choose(this, selection.Token);
                if (request == null || closed) return;
                // In 1.0.1 cancelling setup keeps the workbench open. Once
                // setup is accepted NoOverlay hides it even if the timer stops.
                if (trayCapture)
                {
                    restore = !await CanReturnToTray();
                    trayCapture = false;
                }
                Hide();
                if (!await DelayedCapture.Wait(request.Plan.Seconds, selection.Token) || closed) return;
            }
            var (displays, current) = DesktopCapture.Displays(Screens,out var pointer);
            // A new Wayland authorization can return the old raster size
            // even if the outputs changed while its dialog was open.
            var fixedLayout = review?.Fixed != null && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
                ? RecordingControlsWin.LayoutOf(this) : null;
            void VerifyRetakeLayout()
            {
                if (fixedLayout == null) return;
                ReviewCapture.RequireOriginalLayout(fixedLayout,RecordingControlsWin.LayoutOf(this));
                // On X11 RandR can change before Avalonia refreshes Screens.
                if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal &&
                    !DesktopCapture.Displays(Screens,false).Areas.SequenceEqual(displays))
                    throw new ReviewAnchor.LayoutChangedException();
            }
            var plan = request?.Plan is { Placement: > 0 } custom ? custom : null;
            var sourceArea = plan?.Source(displays,current,ReviewAnchor.CurrentBackend);
            bool multiple = displays.Length > 1 && fixture == null && select == null;
            bool allowCombined = multiple && !record && horizontal == null &&
                (!OperatingSystem.IsMacOS() || MacPointer.CombinedFrame(displays) != null);
            // On macOS CombinedFrame already requires a shared Space and
            // matching backing scales. Keep directed captures on their target.
            bool combined = allowCombined && (!OperatingSystem.IsMacOS() || request == null && !copyOnly) &&
                !DesktopCapture.UsesPortal && review == null && attachment == null &&
                (sourceArea == null || !displays.Contains(sourceArea.Value));
            // Workbench.NoOverlay in 1.0.1 leaves the draft in the tray.
            // An explicit Edit action reopens it. Keep the fallback window
            // available where the desktop has no working tray.
            if (trayCapture && await CanReturnToTray()) restore = false;
            if (closed || selection.IsCancellationRequested) return;
            if (IsVisible) Hide();
            while (!closed)
            {
                await Task.Delay(request != null ? 100 : 400, selection.Token);
                if (closed) return;
                var display = sourceArea is PixelRect screen && displays.Contains(screen) ? screen : displays[current];
                var area = review?.Fixed?.Resolve(displays) ?? fixture ?? sourceArea ?? (combined ? DesktopCapture.Combined(displays) : display);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(selection.Token);
                timeout.CancelAfter(limit ?? TimeSpan.FromSeconds(90));
                bool shade = !record && horizontal.HasValue && await UseScrollMask(timeout.Token);
                bool automatic = DesktopCapture.UsesPortal && (record || shade || (horizontal.HasValue && WindowSharing.IsChecked == true));
                await using var cast = automatic ? await WindowCast.Open(timeout.Token, allowMonitor: record && canReactivate || shade,
                    requestWheel: !record && !shade && horizontal.HasValue && allowSharedWheel, scroll: !record && horizontal.HasValue) : null;
                if (automatic && cast == null) { Report("已取消窗口共享。"); return; }
                if (review != null) await review.CheckWindow(displays, false, timeout.Token, fixedLayout, this);
                VerifyRetakeLayout();
                bool ordinary = !record && horizontal == null && !copyOnly && review == null
                    && request?.Direct != true && select == null && fixture == null;
                WindowCast.StillGrant? frozenCursor = null;
                bool still = ordinary && DesktopCapture.UsesPortal && cast == null && plan == null &&
                    attachment == null && Screens.All.Count == 1 && Screens.All[0].Bounds == area &&
                    WindowCast.WantsStillPointer(allowStillPointer);
                var pinLayout = ordinary && DesktopCapture.UsesPortal ? PortalPinOrigin.Layout(Screens) : null;
                using var frame = still ? await WindowCast.CaptureStill(timeout.Token, value => frozenCursor = value)
                    : cast == null ? await CaptureFrame(area, fixture.HasValue, timeout.Token)
                    : await cast.Read(true, timeout.Token);
                if (frame == null || closed || selection.IsCancellationRequested) return;
                VerifyRetakeLayout();
                if (review != null) await review.CheckWindow(displays, true, timeout.Token, fixedLayout);
                using var picker = CancellationTokenSource.CreateLinkedTokenSource(selection.Token, cast?.Revoked ?? default);
                int? change = null;
                var size = new PixelSize(frame.Width, frame.Height);
                if (shade) area = display = SharedScrollArea(cast, size);
                var space = !record && (attachment == null || select == null) && review == null && cast == null && fixture == null
                    ? new RegionSpace(ReviewAnchor.ImageArea(area,size), size, displays, ReviewAnchor.CurrentBackend) : null;
                var initial = plan?.Initial(area,size,pointer,ReviewAnchor.CurrentBackend);
                var remembered = space != null && select == null && plan == null
                    ? await Task.Run(() => RegionHistory.Load(Portable.Data, space), picker.Token) : null;
                if (closed || picker.IsCancellationRequested) return;
                CaptureShape? shape = review?.Fixed?.Shape is string encoded ? CaptureShape.Decode(encoded) : null;
                using var layers = !record && horizontal == null && request?.Direct != true && review == null
                    ? CreateSelectionLayers() : null;
                bool quick = false;
                PinMark[] annotations = [];
                RegionAction? selectedAction = null;
                LivePinTarget? snapWindow = null;
                refreshedFrame?.Dispose();
                refreshedFrame = null;
                // A changed image size or a switch to a window share requires
                // a fresh selection. Equal sizes still require explicit consent.
                bool confirmScroll = horizontal.HasValue && DesktopCapture.UsesPortal && cast == null &&
                    portalScroll is { Backend:"portal", Shape:null, NeedsWindow:false, ActiveWindow:null } &&
                    portalScroll.Frame == size && portalScroll == CurrentReviewAnchor() &&
                    portalScroll.Selection.Width >= 2 && portalScroll.Selection.Height >= 2;
                using var copyTarget = ordinary && DesktopCapture.UsesPortal && attachment==null
                    ? new GnomeFullscreen.CopyTarget() : null;
                var region = request?.Direct == true ? initial :
                    recordingSource != null && cast != null ? await ConfirmWaylandRecording(
                        frame,display,cast,recordingSource,recordingLocation,picker.Token) :
                    confirmScroll ? await MediaRegionConfirmation.Confirm(frame,size,portalScroll!.Selection,display,picker.Token,shade) :
                    review?.Fixed is { } anchor ? DesktopCapture.UsesPortal
                        ? await RegionPicker.ConfirmPortal(frame,display,anchor,picker.Token)
                        : anchor.Region(size) :
                    select == null ? await RegionPicker.Select(frame, display,
                    multiple && cast == null && plan == null ? step => change = step : null, allowCombined, combined, picker.Token, remembered,
                    !record && horizontal == null && review == null ? value => shape = value : null,
                    !record && horizontal == null && cast == null ? area : null, initial,plan?.LockRatio == true,layers,
                    layers != null && attachment == null ? () => quick = true : null,
                    action: ordinary ? value => selectedAction = value : null,
                    annotated: ordinary ? value => annotations = value : null,
                    primary: attachment != null ? RegionAction.Ask : RegionAction.Copy,
                    // A portal grant is an image, not a screen rectangle. Only
                    // reselect on a single unchanged, full-size output.
                    refreshed: ordinary && cast == null && (!DesktopCapture.UsesPortal ||
                        plan == null && attachment == null && Screens.All.Count == 1 &&
                        Screens.All[0].Bounds == area && area.Size == size) ?
                        value => { refreshedFrame?.Dispose(); refreshedFrame = value; } : null,
                    liveTarget: (ordinary || review != null) && cast == null && !DesktopCapture.UsesPortal && attachment == null
                        ? value => snapWindow = value : null, relocation: review?.Relocation, sourceFocus: sourceFocus,
                    bindRegion: () => selectedAction is RegionAction.Record or RegionAction.Edit ||
                        review is { Relocation: null }, macFocus: macFocus, frozenCursor: frozenCursor,
                    copyTarget: copyTarget, scrollMonitor:shade,
                    portalDesktop: pinLayout is { Length: > 1 } && cast==null && plan==null &&
                        attachment==null && review==null && fixture==null && ScreenshotPortal.Granted(frame)
                        ? new PortalPinOrigin(pinLayout,size) : null)
                    : select(new PixelSize(frame.Width, frame.Height));
                if (closed || selection.IsCancellationRequested) return;
                if (cast?.Revoked.IsCancellationRequested == true) throw new IOException("窗口共享已结束。");
                if (snapWindow != null && OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
                    snapWindow.BindX11Scale(area,RecordingControlsWin.LayoutOf(this));
                if (region != null && fixedLayout != null)
                    ReviewCapture.RequireOriginalLayout(fixedLayout,RecordingControlsWin.LayoutOf(this));
                if ((change != null || region != null) && !DesktopCapture.UsesPortal &&
                    !DesktopCapture.Displays(Screens).Areas.SequenceEqual(displays))
                    throw new IOException("显示器布局已变化，请重新截图。");
                if (change is int step)
                {
                    if (step == 0) combined = !combined;
                    else
                    {
                        current = (current + step + displays.Length) % displays.Length;
                        combined = false;
                    }
                    continue;
                }
                if (!exitAfterSelection && !quick && selectedAction is null or RegionAction.Copy)
                {
                    sourceFocus?.Restore();
                    macFocus?.Restore();
                }
                if (region is PixelRect mediaBox && selectedAction is RegionAction media &&
                    RegionToolbarSettings.RequiresMedia(media))
                {
                    // In 1.0.1 Ask changes the Enter action only. An explicit
                    // long capture or recording uses the normal media flow,
                    // never the attachment callback or the chat transport.
                    if (!ordinary || shape != null || layers?.Selected != null || cast != null ||
                        review != null || record || horizontal != null)
                        throw new IOException("请在单个屏幕的首层截图中选择矩形选区。");
                    var firstFrame = refreshedFrame ?? frame;
                    var currentRecording = !DesktopCapture.UsesPortal && media == RegionAction.Record && snapWindow != null
                        ? new WindowsRecordingSelection(new ReviewAnchor(area,size,mediaBox,ReviewAnchor.CurrentBackend) { ActiveWindow = snapWindow },displays)
                        : null;
                    if (combined)
                    {
                        PixelRect Pixels(PixelRect m) => OperatingSystem.IsMacOS()
                            ? MacPointer.DisplayPixels(area,size,m)
                            : new PixelRect(m.X-area.X,m.Y-area.Y,m.Width,m.Height);
                        var monitor = displays.FirstOrDefault(m => Pixels(m).Intersect(mediaBox) == mediaBox);
                        // Long capture can read across adjacent outputs on a physical
                        // 1:1 desktop. A recorder still needs a single native output.
                        if (monitor.Width == 0 && media is RegionAction.Scroll or RegionAction.ScrollHorizontal &&
                            area.Size == size && area == DesktopCapture.Combined(displays) &&
                            ScrollToolbar.CoveredDesktop(SelectionBounds(area,size,mediaBox),displays))
                            monitor = area;
                        if (monitor.Width == 0)
                            throw new IOException(media == RegionAction.Record ? "录屏选区需要位于同一屏幕。" :
                                OperatingSystem.IsMacOS() ? "请在单个屏幕上重新框选长截图区域。" :
                                "长截图选区包含屏幕间空隙或无法映射，请重新框选。");
                        var sourcePixels = Pixels(monitor);
                        var local = new PixelRect(mediaBox.X - sourcePixels.X, mediaBox.Y - sourcePixels.Y, mediaBox.Width, mediaBox.Height);
                        using var screenFrame = new SKBitmap();
                        if (!firstFrame.ExtractSubset(screenFrame, SKRectI.Create(sourcePixels.X,sourcePixels.Y,
                            sourcePixels.Width,sourcePixels.Height))) throw new IOException("无法读取选区所在屏幕。");
                        PixelRect nativeBox=default;
                        using var native=OperatingSystem.IsMacOS()
                            ? MacPointer.NativeSelection(firstFrame,area,displays,mediaBox,out _,out nativeBox) : null;
                        await CaptureMediaSelection(media, native ?? screenFrame, monitor, native==null ? local : nativeBox, monitor, displays,
                            new RegionSpace(monitor,native==null ? sourcePixels.Size : monitor.Size,displays,ReviewAnchor.CurrentBackend), selection.Token,currentRecording);
                    }
                    else await CaptureMediaSelection(media, firstFrame, area, mediaBox, display, displays, space, selection.Token,currentRecording);
                    if (!closed && !selection.IsCancellationRequested) completed?.Invoke(media);
                    return;
                }
                pendingSelection = null;
                if (region is PixelRect r && !closed)
                {
                    var selectedFrame = layers?.Selected ?? refreshedFrame ?? frame;
                    if (ordinary && selectedAction == null && !quick)
                        selectedAction = attachment == null ? RegionAction.Copy : RegionAction.Ask;
                    if ((review == null || horizontal.HasValue) && (attachment == null || ordinary))
                    {
                        if (plan != null && space != null && space.Local(space.Entry(r)) == null)
                            throw new IOException("选区包含屏幕之间的空隙，请重新定位。");
                        PixelRect nativeArea=default,nativeBox=default;
                        using var native=OperatingSystem.IsMacOS() && combined && layers?.Selected==null &&
                            shape==null && annotations.Length==0 && horizontal==null && !record
                            ? MacPointer.NativeSelection(selectedFrame,area,displays,r,out nativeArea,out nativeBox) : null;
                        if (OperatingSystem.IsMacOS() && combined && selectedAction == RegionAction.Edit && snapWindow != null)
                            snapWindow = snapWindow.MacSelection(area,new(selectedFrame.Width,selectedFrame.Height),nativeArea,nativeBox);
                        // R reopens on the full picker, even when the delivered
                        // image uses the original pixel density of one monitor.
                        await UseSelection(native ?? selectedFrame, native==null ? area : nativeArea,
                            native==null ? r : nativeBox, horizontal, record, cast, space: space,
                            shape: shape, request: request, copyOnly: copyOnly || selectedAction == RegionAction.Copy,
                            nested: layers?.Selected != null, quick: quick || selectedAction == RegionAction.QuickSave,
                            directAction: selectedAction, marks: annotations, deliver: result => delivery = result,
                            historyPage: layers?.HistoryPage, snapWindow:snapWindow, recordingAnchor:recordingAnchor,
                            copyTarget:copyTarget, pinLayout:pinLayout, pickerRegion:r);
                        if (!closed && !selection.IsCancellationRequested && selectedAction is { } chosen)
                            completed?.Invoke(chosen);
                    }
                    else
                    {
                        using var part = new SKBitmap();
                        if (r.Width < 1 || r.Height < 1 || !selectedFrame.ExtractSubset(part, new SKRectI(r.X, r.Y, r.Right, r.Bottom)))
                            throw new IOException("选区无效。");
                        if (review != null) await Task.Run(() => review.Capture(part, area, size, r, shape: shape, liveTarget: snapWindow), selection.Token);
                        else
                        {
                            using var rendered = RenderSelectedPixels(part, shape, annotations);
                            attachment!(rendered);
                        }
                    }
                }
                return;
            }
        }
        catch (OperationCanceledException) when (selection.IsCancellationRequested) { }
        finally
        {
            refreshedFrame?.Dispose();
            pendingSelection = null;
            capturing = false;
            using (delivery)
            {
                if (exitAfterSelection && !closed) Close();
                else if (!closed)
                {
                    if (restore && !IsVisible)
                    {
                        // Without a usable tray, keep the board reachable
                        // without activating it above the page or the chat.
                        bool passive = keepSource || ForegroundFullscreen.KeepFocus();
                        ShowActivated = !passive;
                        try
                        {
                            Show();
                            if (!passive) { Activate(); previousFocus?.Focus(); }
                        }
                        finally { ShowActivated = true; }
                    }
                    if (!selection.IsCancellationRequested && delivery != null)
                    {
                        if (attachment != null && delivery.Action == RegionAction.Ask) attachment(delivery.Image);
                        else await DeliverSelection(delivery);
                    }
                }
            }
        }
    }

    private async Task UseSelection(SKBitmap frame, PixelRect area, PixelRect r, bool? horizontal, bool record, WindowCast? cast, bool windowsPattern = false,
        RegionSpace? space = null, CaptureShape? shape = null, DelayedCapture.Request? request = null, bool copyOnly = false, bool nested = false, bool quick = false,
        RegionAction? directAction = null, PinMark[]? marks = null, Action<SelectionDelivery>? deliver = null,
        RegionPicker.HistoryPageInfo? historyPage = null, LivePinTarget? snapWindow = null,
        ReviewAnchor? recordingAnchor = null, WindowsRecordingSelection? currentRecording = null,
        GnomeFullscreen.CopyTarget? copyTarget = null, PixelRect[]? pinLayout = null, PixelRect? pickerRegion = null)
    {
        if (record)
        {
#if CLASSIC_NATIVE
            testRepairSelection?.Invoke(frame, area, r);
#endif
            string folder = CurrentFolder;
            string? encoder = null;
            var path = await RecordingToolbar.Run(this, area, r,
                Screens.ScreenFromPoint(area.Position)?.Scaling ?? 1, folder, cast, frame, windowsPattern,
                label => encoder = label, recordingAnchor, currentRecording);
            if (path == null) Report("已取消录屏。");
            else RecordingSaved(path, encoder);
            return;
        }
        using var part = new SKBitmap();
        if (r.Width < 1 || r.Height < 1 || !frame.ExtractSubset(part, new SKRectI(r.X, r.Y, r.Right, r.Bottom)))
            throw new IOException("选区无效。");
        var archive = NewArchiveTicket();
        SKBitmap captured;
        ReviewAnchor? anchor = null;
        if (horizontal is bool across)
        {
            var size = new PixelSize(frame.Width, frame.Height);
            if (cast is { HideRecordingControls:true } && SharedScrollArea(cast,size)!=area)
                throw new IOException("共享显示器已变化，请重新选择。");
            var session = new ScrollSession(part, across);
            // ExtractSubset shares storage with the original desktop buffer.
            part.Dispose();
            frame.Dispose();
            var result = await ScrollToolbar.Run(session, area, r, size,
                Screens.ScreenFromPoint(area.Position)?.Scaling ?? 1, across, cast, archive, value => horizontal = value);
            if (result == null) return;
            captured = result;
            archive?.Save(ArchiveTrigger.Long, captured);
        }
        else
        {
            captured = RenderSelectedPixels(part, shape, marks ?? []);
            var frameSize = new PixelSize(frame.Width, frame.Height);
            if (!nested) anchor = new ReviewAnchor(ReviewAnchor.ImageArea(area,frameSize),frameSize,r,
                ReviewAnchor.CurrentBackend,shape?.Encode())
            {
                ActiveWindow = shape == null && historyPage == null && directAction == RegionAction.Edit
                    ? snapWindow : null
            };
        }
        string? warning = request?.Remembered == false ? "未能记住自定义截图设置。" : null;
        if (historyPage != null) anchor = historyPage.Anchor;
        PinMark[] layers = horizontal == null && shape == null && anchor?.Shape == null &&
            marks is { Length: > 0 } && marks.All(m => m.Valid(r.Size)) ? marks : [];
        if (historyPage?.Edited != false)
        {
            // Never retain outside-of-mask pixels or the entire desktop. Selecting
            // an unchanged history page does not create a second archive.
            try { await Task.Run(() => LegacyReview.Archive(Portable.Data, layers.Length == 0 ? captured : part,
                anchor, CancellationToken.None, layers, historyPage?.Note)); }
            catch (Exception error) { warning += "自动保存或清理历史失败。" + error.Message; }
        }
        if (!nested && historyPage == null && space != null)
        {
            try { await Task.Run(() => RegionHistory.Remember(Portable.Data, space.Entry(pickerRegion ?? r))); }
            catch (Exception error) { warning += "选区记忆失败。" + error.Message; }
        }
        if (closed) { captured.Dispose(); return; }
        if (quick)
        {
            using (captured)
            {
                archive?.Save(ArchiveTrigger.Save, captured);
                await QuickWrite(this,captured,new(captured.Width,captured.Height,0,"",92,false,true));
            }
            return;
        }
        if (copyOnly || request?.Direct == true)
        {
            using (captured)
            using (var png = ChatImage.EncodePng(captured,captured.Width,captured.Height))
            {
                var payload=png.ToArray();
                if (directAction!=RegionAction.Copy || copyTarget==null || !await copyTarget.Publish(payload))
                    await PublishSelection(payload);
                archive?.Save(ArchiveTrigger.Copy, captured);
            }
            Report("已复制截图。" + warning);
            return;
        }
        if (directAction is RegionAction action && deliver != null)
        {
            // Keep a separate document until the caller has released the selection.
            // Copy, print and export must never replace a workbench draft.
            try
            {
                var position = historyPage?.Bounds ?? SelectionBounds(area, new PixelSize(frame.Width, frame.Height), r);
                var raw = layers.Length == 0 ? null : part.Copy() ?? throw new IOException("无法复制标注原图。");
                var origin = pinLayout != null && action is RegionAction.Pin or RegionAction.Annotate
                    ? new PortalPinOrigin(nested || historyPage!=null ? [] : pinLayout,new(frame.Width,frame.Height))
                    : null;
                deliver(new SelectionDelivery(action, captured, raw, layers, position, archive, anchor, historyPage?.Note, warning, origin));
            }
            catch { captured.Dispose(); throw; }
            if (warning != null) Report(warning);
            return;
        }
        if (horizontal is bool scrollAcross)
        {
            FinishLongCapture(captured,scrollAcross,archive,warning);
            return;
        }
        SetSource(captured, horizontal, anchor);
        currentArchive = archive;
        if (directAction is null or RegionAction.Edit) archive?.Save(ArchiveTrigger.Edit, captured);
        Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        if (warning != null) Report(warning);
    }

    // Small synchronous fixtures only. Interactive loads decode off the UI thread.
    internal void LoadImage(string path) => SetSource(DesktopCapture.ReadImage(path));
    // A slow file can occupy one slot while the latest selection uses the other.
    // Native decode cannot be interrupted, so never start an unbounded backlog.
    private readonly SemaphoreSlim decodeSlots = new(2, 2);
    private CancellationTokenSource? opening;
    private bool loadingImage => opening != null;

    internal Task OpenImageAsync(string path) =>
        string.Equals(Path.GetExtension(path), ".flypin", StringComparison.OrdinalIgnoreCase)
            ? OpenReview(path, false) : DecodeImageAsync(path, DesktopCapture.ReadImage);

    private async Task DecodeImageAsync(string path, Func<string, SKBitmap> decode)
    {
        if (closed) return;
        opening?.Cancel();
        using var request = new CancellationTokenSource();
        opening = request;
        var token = request.Token;
        CancelCrop();
        Save.IsEnabled = false;
        Report("正在打开图片…");
        try
        {
            await decodeSlots.WaitAsync(token);
            try
            {
                var loaded = await Task.Run(() => decode(path), token);
                if (closed || token.IsCancellationRequested) { loaded.Dispose(); return; }
                opening = null;
                SetSource(loaded);
            }
            finally { decodeSlots.Release(); }
        }
        catch when (token.IsCancellationRequested) { }
        finally
        {
            if (opening == request)
            {
                opening = null;
                if (!closed) Save.IsEnabled = encoded != null;
            }
        }
    }

    private void SetSource(SKBitmap bitmap, bool? horizontal = null, ReviewAnchor? anchor = null)
    {
        ResetBoard();
        ResetWorkbenchReview();
        selectionOcr?.Cancel();
        currentArchive = null;
        opening?.Cancel();
        opening = null;
        CancelCrop();
        ResetEditorInk();
        uncropped?.Dispose();
        uncropped = null;
        suspended?.Crop?.Dispose();
        suspended = null;
        source?.Dispose();
        Preview.Source = null;
        preview?.Dispose();
        preview = null;
        previewZoom = null;
        previewPan = default;
        // Edits replace the source. Let Skia share its pixels with read-only images.
        bitmap.SetImmutable();
        source = bitmap;
        if (workbenchNote != null) workbenchNote.Text = "";
        editorAnchor = anchor;
        scrollAxis = horizontal;
        Info.Text = $"原图   {source.Width} × {source.Height} px";
        Hint.IsVisible = false;
        rotation = 0;
        flipX = flipY = false;
        RefreshViewTools();
        SetSize(source.Width, source.Height);
        if (workbench) ResetWorkbenchLayout();
    }

    private int OriginalWidth => rotation % 2 == 0 ? source!.Width : source!.Height;
    private int OriginalHeight => rotation % 2 == 0 ? source!.Height : source!.Width;

    private static void CheckSize(int width, int height)
    {
        if (width < 1 || height < 1 || Math.Max(width, height) > 32768 || (long)width * height > 32000000)
            throw new ArgumentException("请将尺寸控制在 3200 万像素以内，单边不超过 32768 像素。");
    }

    private sealed record ImageExport(string Folder, string Path, string Extension, byte[] Bytes);
    private bool savingImage, closeAfterWrite;

    private static string NormalizeExtension(string? extension) => extension?.ToLowerInvariant() switch
    {
        ".jpeg" => ".jpg",
        ".tiff" => ".tif",
        var value => value ?? ""
    };

    private ImageExport PrepareImage()
    {
        if (!Save.IsEnabled || encoded == null) throw new InvalidOperationException("请先检查图片尺寸。");
        var folder = CurrentFolder;
        if (!Path.IsPathFullyQualified(folder)) throw new IOException("请选择可用的完整目录。");
        string name = (Stem.Text ?? "").Trim();
        if (editableBytes != null)
        {
            if (name.EndsWith(".flypin",StringComparison.OrdinalIgnoreCase)) name = name[..^7];
            ValidateStem(name);
            return new ImageExport(folder,Path.Combine(folder,name+".flypin"),".flypin",editableBytes);
        }
        var extension = Extensions[Format.SelectedIndex];
        // Strip only a known suffix. Path helpers can discard a directory before validation.
        var suffix = Extensions.Append(".jpeg").Append(".tiff").FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        if (suffix != null) name = name[..^suffix.Length];
        ValidateStem(name);
        return new ImageExport(folder, Path.Combine(folder, name + extension), extension, encoded);
    }

    private static void ValidateStem(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new IOException("请填写文件名。");
        // Keep exported files usable when the folder is copied to a Windows machine.
        if (name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c)) ||
            System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new IOException("文件名无效，请避开系统保留名称、路径和特殊字符。");
    }

    private sealed record PartialExport(string Path, string? Identity);
    private readonly Queue<PartialExport> interruptedWrites = new();

    // Resolve the open file rather than guessing a mount from a path prefix.
    // Mount IDs change on reconnect. Compare the source, type and root instead.
    private static string? PartialIdentity(FileStream file)
    {
        if (OperatingSystem.IsWindows()) return WindowsPartial.Identity(file);
        if (!OperatingSystem.IsLinux()) return "";
        try
        {
            var fd = file.SafeFileHandle.DangerousGetHandle();
            var entry = File.ReadLines($"/proc/self/fdinfo/{fd}")
                .FirstOrDefault(line => line.StartsWith("mnt_id:", StringComparison.Ordinal));
            if (entry == null) return null;
            var prefix = entry[7..].Trim() + " ";
            foreach (var line in File.ReadLines("/proc/self/mountinfo"))
            {
                if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var fields = line.Split(' ');
                int divider = Array.IndexOf(fields, "-", 6);
                if (divider < 6 || divider + 2 >= fields.Length) return null;
                return $"{fields[3]} {fields[4]} {fields[divider + 1]} {fields[divider + 2]}";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static bool RemovePartial(PartialExport partial, byte[] bytes)
    {
        if (partial.Identity == null) return true; // Unknown source, leave untouched.
        try
        {
            if (File.GetAttributes(partial.Path).HasFlag(FileAttributes.ReparsePoint)) return true;
            using var file = OperatingSystem.IsWindows() ? WindowsPartial.Open(partial.Path)
                : new FileStream(partial.Path, FileMode.Open, FileAccess.Read, FileShare.Delete);
            if (PartialIdentity(file) != partial.Identity) return false;
            long length = file.Length;
            if (length > bytes.Length) return true;
            var buffer = new byte[65536];
            int offset = 0;
            while (offset < length)
            {
                int read = file.Read(buffer);
                if (read == 0 || read > length - offset ||
                    !buffer.AsSpan(0, read).SequenceEqual(bytes.AsSpan(offset, read))) return true;
                offset += read;
            }
            if (file.Length != length) return true;
            if (OperatingSystem.IsWindows()) return WindowsPartial.DeleteOnClose(file);
            File.Delete(partial.Path);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void CleanInterruptedWrites(ImageExport export)
    {
        lock (interruptedWrites)
        for (int i = interruptedWrites.Count; i > 0; i--)
        {
            var partial = interruptedWrites.Dequeue();
            if (!FolderComparer.Equals(Path.GetDirectoryName(partial.Path), export.Folder) ||
                !RemovePartial(partial, export.Bytes)) interruptedWrites.Enqueue(partial);
        }
    }

    private void WriteFile(ImageExport export, ExistingImage? replace = null)
    {
        var (folder, path, _, bytes) = export;
        if (replace == null && File.Exists(path)) throw new IOException("同名文件已存在，请修改文件名。");
        string temp = Path.Combine(folder, $".flypin-{Guid.NewGuid():N}.tmp");
        PartialExport? partial = null;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                partial = new PartialExport(temp, PartialIdentity(file));
#if CLASSIC_NATIVE
                if (failAfterFirstChunk)
                {
                    failAfterFirstChunk = false;
                    file.Write(bytes,0,bytes.Length / 2);
                    throw new IOException("Test volume full",OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
                }
#endif
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            if (replace == null) File.Move(temp, path);
            else ReplaceConfirmed(temp, path, replace);
        }
        catch
        {
            if (partial != null && !RemovePartial(partial, bytes))
            {
                lock (interruptedWrites)
                {
                    if (interruptedWrites.Count == 8) interruptedWrites.Dequeue();
                    interruptedWrites.Enqueue(partial);
                }
            }
            throw;
        }
        CleanInterruptedWrites(export);
    }

    private void RememberExport(ImageExport export)
    {
        if (FolderComparer.Equals(CurrentFolder, export.Folder))
        {
            placeVersion++;
            ClearMissingPlace();
        }
        try
        {
            history.Remember(StoredPlace(export.Folder), editableBytes == null ? export.Extension : history.LastFormat, p => SameFolder(p, export.Folder));
            ForgetRelink();
            RefreshPlaces();
            Report("已保存   " + Path.GetFileName(export.Path));
        }
        catch (Exception) { Report("图片已保存，目录记录写入失败。"); }
    }

    private IOException MissingDestination(string folder)
    {
        if (FolderComparer.Equals(CurrentFolder, folder) && HasPlace(folder))
        {
            ShowMissingPlace();
            return new IOException(MissingNotice);
        }
        return new IOException("请选择可用的完整目录。");
    }

    // Synchronous fixture entry point. Interactive exports use SaveImageAsync.
    private string WriteImage()
    {
        var export = PrepareImage();
        if (!Directory.Exists(export.Folder)) throw MissingDestination(export.Folder);
        WriteFile(export);
        RememberExport(export);
        return export.Path;
    }

    private async void SaveImage(object? sender, RoutedEventArgs e)
    {
        if (workbench) ExportWorkbench();
        else if (classicImageSave) await SaveLatestPreview();
        else await SaveImageAsync();
    }

    private bool waitingToSave;

    private bool ValidSaveInputs(bool committed = false)
    {
        // An unfinished edit can leave the previous Value in the spinner.
        // Do not export those old pixels if the displayed text is invalid.
        bool Valid(NumericUpDown field, string label)
        {
            if (int.TryParse(field.Text, out var value) && value >= field.Minimum &&
                value <= field.Maximum && (!committed || value == field.Value)) return true;
            Report($"请填写有效的{label}（{field.Minimum}–{field.Maximum} 的整数）。");
            field.Focus();
            return false;
        }
        return Valid(PixelsWide,"输出宽度") && Valid(PixelsHigh,"输出高度") &&
            (Format.SelectedIndex != 1 || Valid(JpegQuality,"JPEG 质量"));
    }

    private async Task SaveLatestPreview()
    {
        if (closed || savingImage || waitingToSave || CropLayer.IsVisible || !ValidSaveInputs()) return;
        waitingToSave = true;
        try
        {
            Stem.Focus();
            while (!closed && !savingImage && !CropLayer.IsVisible)
            {
                var request = pendingPreview;
                if (!request.IsCompleted)
                {
                    await request;
                    // Cancellation can complete inline before UpdatePreview
                    // installs its replacement. Observe the finished UI edit.
                    await Task.Yield();
                }
                // A change during the debounce or encoder run supersedes it.
                if (request != pendingPreview) continue;
                if (!closed && !CropLayer.IsVisible && Save.IsEnabled && encoded != null && ValidSaveInputs(true))
                    await SaveImageAsync();
                break;
            }
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
        finally { waitingToSave = false; }
    }

    private async Task SaveImageAsync(Func<string,bool>? probe = null)
    {
        if (savingImage || closed) return;
        savingImage = true;
        Save.Content = "保存中…";
        bool saved = false;
        try
        {
            var export = PrepareImage();
            string? requestedStem = Stem.Text;
            if (classicImageSave) Save.IsEnabled = false;
            ArchiveCurrent(ArchiveTrigger.Save);
            if (classicImageSave && probe == null && !FolderComparer.Equals(missingPlace, export.Folder))
            {
                if (!await EnsureRequestedSaveFolder(export.Folder) || closed) return;
            }
            else
            {
                bool available = await FolderAvailable(export.Folder, probe: probe);
                if (closed) return;
                if (!available) throw MissingDestination(export.Folder);
            }
            try
            {
                var existing = await Task.Run(() => InspectExisting(export.Path));
                if (closed) return;
                if (existing != null)
                {
                    var choice = await ConfirmSave(export.Path, existing);
                    if (closed || choice == SaveChoice.Cancel)
                    {
                        if (!closed) Report("已取消保存，原文件未更改。");
                        return;
                    }
                    if (choice == SaveChoice.Copy)
                    {
                        export = await Task.Run(() => CopyDestination(export));
                        existing = null;
                    }
                }
                // Folder probes and overwrite confirmation may yield while
                // the user changes the image. The old bytes (or permission to
                // replace an existing file) cannot be reused for another edit.
                if (closed) return;
                if (classicImageSave && (!ReferenceEquals(export.Bytes,editableBytes ?? encoded) ||
                    !FolderComparer.Equals(export.Folder,CurrentFolder) || requestedStem!=Stem.Text))
                {
                    Report("图片或输出设置已更改，请确认后重新保存。");
                    return;
                }
                await Task.Run(() => WriteFile(export, existing));
            }
            catch (IOException)
            {
                if (!await FolderAvailable(export.Folder, 500)) throw MissingDestination(export.Folder);
                throw;
            }
            RememberExport(export);
            if (pinExport) exportedPath = export.Path;
            saved = true;
        }
        catch (IOException error) when (OperatingSystem.IsWindows() ? (error.HResult & 0xffff) is 39 or 112 : error.HResult == 28)
        {
            if (!closed) ReportSaveFailure("保存位置空间不足，请更换目录或腾出空间后重试。");
        }
        catch (UnauthorizedAccessException)
        {
            if (!closed) ReportSaveFailure("当前目录或文件不可写，请更换保存位置后重试。");
        }
        catch (Exception ex) { if (!closed) ReportSaveFailure(ex.Message); }
        finally
        {
            savingImage = false;
            bool exit = (closeAfterWrite || pinExport) && saved;
            closeAfterWrite = false;
            if (!closed) Save.Content = classicImageSave ? "保存图片" : "保存";
            if (!closed && classicImageSave && !exit)
                Save.IsEnabled = !loadingImage && !CropLayer.IsVisible && (encoded != null || !pendingPreview.IsCompleted);
            if (exit && !closed) Close();
        }
    }

    internal async Task VerifyPortalRecovery(bool realPortal)
    {
        if (!DesktopCapture.UsesPortal || !CopyCommand.IsVisible || GlobalF1.IsVisible)
            throw new IOException("Expected portal shortcut UI");
        Rotate(null, new RoutedEventArgs());
        await pendingPreview;
        var previous = encoded;
        var name = Stem.Text;
        void AssertRestored()
        {
            if (closed || capturing || !IsVisible || previous == null || encoded != previous ||
                rotation != 1 || Stem.Text != name || !Save.IsEnabled)
                throw new IOException("Portal request lost editor state");
        }
        if (realPortal)
        {
            try
            {
                await Capture(select: _ => null, limit: TimeSpan.FromSeconds(3));
                Console.WriteLine("Portal returned before client timeout");
            }
            catch (OperationCanceledException) { Console.WriteLine("Portal timed out in editor"); }
            AssertRestored();
            Console.WriteLine("PASS native portal editor recovery");
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_RETAKE_PORTAL") == "1")
        {
            await CheckPortalRetake();
            AssertRestored();
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTION_PORTAL") == "1")
        {
            await VerifyQuestionPortal();
            AssertRestored();
        }
        await Capture(select: _ => throw new IOException("Declined request returned pixels"));
        AssertRestored();
        try
        {
            await Capture(select: _ => null);
            throw new InvalidOperationException("Invalid URI was accepted");
        }
        catch (IOException ex) when (ex.Message.Contains("授权")) { }
        AssertRestored();
        await Capture(select: _ => null);
        AssertRestored();
        await Capture(select: size => new PixelRect(0, 0, size.Width, size.Height));
        if (source?.Width != 48 || source.Height != 24 || rotation != 0 || !IsVisible || !Save.IsEnabled)
            throw new IOException("Retry did not replace source");
        Console.WriteLine("PASS simulated portal decline, invalid URI, cancel and retry in editor");
    }

    internal async Task VerifyCapture()
    {
        if (DesktopCapture.UsesPortal) throw new InvalidOperationException("Use a dedicated portal test session");
        var union = DesktopCapture.Combined([new PixelRect(-1920,-180,1920,1080),new PixelRect(0,0,2560,1440)]);
        if (union != new PixelRect(-1920,-180,4480,1620)) throw new IOException("Incorrect virtual desktop");
        foreach (var scale in new[]{1.25,1.5,2})
        {
            var rect = new Rect(12,20,1920/scale,1080/scale);
            var crop = RegionPicker.ToPixels(rect,new PixelSize(1920,1080),
                new Point(rect.X+1500/scale,rect.Y+840/scale),new Point(rect.X+120/scale,rect.Y+96/scale));
            if (crop != new PixelRect(120,96,1380,744)) throw new IOException("Scaled crop changed");
        }
        var grid = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("*,*") };
        var colors = new[] { Avalonia.Media.Brushes.Red, Avalonia.Media.Brushes.Lime,
                             Avalonia.Media.Brushes.Blue, Avalonia.Media.Brushes.Yellow };
        for (int i = 0; i < colors.Length; i++)
        {
            var tile = new Border { Background = colors[i] };
            Grid.SetColumn(tile, i % 2);
            Grid.SetRow(tile, i / 2);
            grid.Children.Add(tile);
        }
        var fixture = new Window { Width = 320, Height = 160, Content = grid, Topmost = true,
            WindowDecorations = WindowDecorations.None, Position = new PixelPoint(120,120) };
        fixture.Show();
        try
        {
            await Task.Delay(650);
            var a = grid.PointToScreen(new Point(0,0));
            var b = grid.PointToScreen(new Point(320,160));
            var rect = new PixelRect(a, new PixelSize(b.X-a.X, b.Y-a.Y));
            if (Environment.GetEnvironmentVariable("FLYPIN_TEST_NATIVE_F1") == "1" &&
                (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
                await ShortcutChecks.VerifyPointer(rect);
            var before = encoded;
            await Capture(rect, _ => null);
            if (!IsVisible || before == null || before != encoded) throw new Exception("Cancel changed image");
            await Capture(rect, size => {
                var content = new Rect(10, 20, 400, 200);
                if (RegionPicker.ToPixels(content, size, new Point(-5,-5), new Point(500,500)).Size != size)
                    throw new Exception("Clamping failed");
                return RegionPicker.ToPixels(content, size, new Point(310,170), new Point(110,70));
            });
            if (!IsVisible || before == encoded) throw new Exception("Image missing");
            var img = source!;
            Format.SelectedIndex = 0;
            using var unscaled = SKBitmap.Decode(encoded!) ?? throw new IOException("Missing original PNG");
            var samples = new[] { SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.Yellow };
            for (int i = 0; i < 4; i++)
            {
                var c = unscaled.GetPixel(img.Width * (1 + 2*(i%2))/4, img.Height * (1 + 2*(i/2))/4);
                var v = samples[i];
                if (c.Alpha != 255 || Math.Abs(c.Red-v.Red)+Math.Abs(c.Green-v.Green)+Math.Abs(c.Blue-v.Blue) > 110)
                    throw new IOException($"Unexpected captured color {i} {c} at {rect}");
            }
        }
        finally { fixture.Close(); }
    }

    internal async Task Verify(string output, long opened)
    {
        if (OperatingSystem.IsWindows()) VerifyPartialIdentity(output);
        var folder = Directory.CreateDirectory(Path.Combine(output, "导出 目录")).FullName;
        Folder.Text = folder;
        Stem.Text = "测试图片";
        Format.SelectedIndex = 0;
        int expectedWidth = OriginalHeight / 2, expectedHeight = OriginalWidth / 2;
        HalfSize(null, new RoutedEventArgs());
        Rotate(null, new RoutedEventArgs());
        await pendingPreview;
        foreach (var invalid in new[] { "Nul.png", "CON .文档", "LPT1", "COM²", "a:b", "a?b",
                                         "a/b.jpg", @"a\b.png", "x..png", "x .pdf", ".PNG", "a\u0001b" })
        {
            Stem.Text = invalid;
            try { WriteImage(); throw new Exception($"Accepted invalid name {invalid}"); }
            catch (IOException e) when (e.Message.StartsWith("文件名无效") || e.Message == "请填写文件名。") { }
        }
        if (Directory.EnumerateFileSystemEntries(folder).Any()) throw new Exception("Invalid name wrote a file");
        Stem.Text = "测试图片.PNG";
        var path = WriteImage();
        if (Path.GetFileName(path) != "测试图片.png") throw new Exception("Incorrect suffix");
        using var png = SKBitmap.Decode(path);
        if (png.Width != expectedWidth || png.Height != expectedHeight)
            throw new IOException("Incorrect transformed dimensions");
        try { WriteImage(); throw new Exception("Collision not rejected"); }
        catch (IOException e) when (e.Message.Contains("同名")) { }
        if (!File.ReadAllBytes(path).SequenceEqual(encoded!)) throw new Exception("Existing file changed");
        Format.SelectedIndex = 1;
        await pendingPreview;
        using var jpeg = SKBitmap.Decode(WriteImage());
        if (jpeg.Width != png.Width || jpeg.Height != png.Height) throw new IOException("JPEG size");
        var restored = ImageSaveHistory.Load();
        if (restored.LastFolder != folder || restored.LastFormat != ".jpg" || restored.Recent.Count != 1)
            throw new Exception("Save history did not persist");
        var bookmark = Directory.CreateDirectory(Path.Combine(output, "临时收藏")).FullName;
        Folder.Text = bookmark + Path.DirectorySeparatorChar;
        await ToggleFavoriteAsync();
        var added = ImageSaveHistory.Load();
        if (!added.Favorites.SequenceEqual([bookmark]) || added.LastFolder != folder ||
            added.LastFormat != ".jpg" || !added.Recent.SequenceEqual([folder]))
            throw new Exception("Favorite changed export history");
        Folder.Text = folder;
        Recent.SelectedIndex = 0;
        if (Folder.Text != bookmark) throw new Exception("Cannot recall favorite");
        Directory.Delete(bookmark);
        await ToggleFavoriteAsync();
        await ToggleFavoriteAsync();
        if (ImageSaveHistory.Load().Favorites.Count != 0) throw new Exception("Missing favorite was retained");
        Recent.SelectedIndex = 0;
        if (Folder.Text != folder) throw new Exception("Cannot recall last folder");
        Console.WriteLine("PASS favorite, history and offline path removal");
        UpdateLayout();
        if (!JpegQuality.IsEffectivelyVisible || JpegQuality.Bounds.Width < 100 || JpegQuality.Bounds.Height <= 0)
            throw new IOException("JPEG quality control was not laid out");
        using var shot = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height));
        shot.Render(this);
        shot.Save(Path.Combine(output, "window.png"), new PngBitmapEncoderOptions());
        using var process = Process.GetCurrentProcess();
        File.WriteAllText(Path.Combine(output, "result.txt"),
            $"PASS {png.Width}x{png.Height} PNG JPEG history collision opened_ms={opened} peak_bytes={process.PeakWorkingSet64}");
    }
}
