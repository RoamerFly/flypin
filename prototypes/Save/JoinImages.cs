using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static SKBitmap DrawJoin(ImageJoin plan, IReadOnlyList<(string Name, SKBitmap Image)> parts,
        bool transparent, bool thumbnail, CancellationToken cancel)
    {
        double scale = thumbnail ? Math.Min(1, Math.Min(1024d / plan.Width, 768d / plan.Height)) : 1;
        int width = Math.Max(1, (int)Math.Round(plan.Width * scale));
        int height = Math.Max(1, (int)Math.Round(plan.Height * scale));
        var result = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Clear(transparent ? SKColors.Transparent : SKColors.White);
            canvas.Scale((float)width / plan.Width, (float)height / plan.Height);
            for (int i = 0; i < parts.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var box = plan.Placements[i];
                using var image = SKImage.FromBitmap(parts[i].Image);
                canvas.DrawImage(image, new SKRect(box.X, box.Y, box.Right, box.Bottom),
                    new SKSamplingOptions(thumbnail ? SKFilterMode.Linear : SKFilterMode.Nearest));
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private async void AdvancedJoinImages(object? sender, RoutedEventArgs e) => await EditJoin();

    private async Task EditJoin(Func<Task<string[]>>? choosePaths = null)
    {
        if (closed || pinExport || loadingImage || savingImage || capturing || editingInk || pastingImage ||
            CropLayer.IsVisible || preparingPin || pinEditor != null || CaptureDialog != null || !IsEnabled) return;
        var original = source;
        var parts = new List<(string Name, SKBitmap Image)>();
        var dialog = new Window { Title = "多图拼接", Width = 900, Height = 590, MinWidth = 740, MinHeight = 440,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var files = new Button { Content = "添加图片…" };
        var current = new Button { Content = "加入当前图片", IsEnabled = original != null };
        var list = new ListBox();
        var up = new Button { Content = "上移" };
        var down = new Button { Content = "下移" };
        var remove = new Button { Content = "移除" };
        var axis = new ComboBox { ItemsSource = new[] { "纵向拼接", "横向拼接" }, SelectedIndex = 0, MinWidth = 104 };
        var align = new ComboBox { ItemsSource = new[] { "左对齐", "居中", "右对齐" }, SelectedIndex = 0, MinWidth = 88 };
        var gap = new TextBox { Text = "0", Width = 62, MaxLength = 4 };
        var transparent = new CheckBox { Content = "透明背景" };
        var image = new Image { Stretch = Stretch.Uniform };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var pdf = new Button { Content = "分页 PDF…" };
        ToolTip.SetTip(pdf, $"沿拼接方向每 {ImagePages.Span} 像素分一页，另存后可以继续调整拼图。透明区域以白色显示。");
        var finish = new Button { Content = "送到工作台", IsDefault = true };
        ToolTip.SetTip(finish, "用拼图替换工作台中的当前图片，继续标注或导出。");
        finish.Classes.Add("accent");
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = {
            files, current, axis, align, new TextBlock { Text = "间距 (px)", VerticalAlignment = VerticalAlignment.Center },
            gap, transparent } };
        var order = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { up, down, remove } };
        var selection = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 10, Children = { list, order } };
        Grid.SetRow(order, 1);
        var frame = new Border { Background = Brushes.DimGray, CornerRadius = new(8), Padding = new(10), Child = image };
        var split = new Grid { ColumnDefinitions = new("234,*"), ColumnSpacing = 14, Children = { selection, frame } };
        Grid.SetColumn(frame, 1);
        var footer = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto"), ColumnSpacing = 10, Children = { note, cancel, pdf, finish } };
        Grid.SetColumn(cancel, 1);
        Grid.SetColumn(pdf, 2);
        Grid.SetColumn(finish, 3);
        dialog.Content = new Grid { Margin = new(18), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 14,
            Children = { toolbar, split, footer } };
        Grid.SetRow(split, 1);
        Grid.SetRow(footer, 2);

        using var stop = new CancellationTokenSource();
        var token = stop.Token;
        Bitmap? shown = null;
        SKBitmap? output = null;
        ImageJoin? plan = null;
        Task pending = Task.CompletedTask;
        bool busy = false;
        void Buttons()
        {
            int i = list.SelectedIndex;
            up.IsEnabled = i > 0;
            down.IsEnabled = i >= 0 && i + 1 < parts.Count;
            remove.IsEnabled = i >= 0;
            pdf.IsEnabled = finish.IsEnabled = !busy && plan != null;
        }
        void PreviewJoin()
        {
            image.Source = null;
            shown?.Dispose();
            shown = null;
            plan = null;
            try
            {
                if (parts.Count == 0)
                {
                    note.Text = "可一次选择多张图片，按列表顺序拼接。";
                    return;
                }
                if (!int.TryParse(gap.Text, out int spacing))
                    throw new ArgumentException($"请输入 0 至 {ImageJoin.MaxGap} 的整数间距。");
                var layout = ImageJoin.Arrange(parts.Select(p => (p.Image.Width, p.Image.Height)).ToArray(),
                    axis.SelectedIndex == 1, (JoinAlignment)align.SelectedIndex, spacing);
                using var small = DrawJoin(layout, parts, transparent.IsChecked == true, true, token);
                image.Source = shown = CopyPreview(small);
                plan = layout;
                bool across = axis.SelectedIndex == 1;
                int pages = ((across ? plan.Width : plan.Height) + ImagePages.Span - 1) / ImagePages.Span;
                note.Text = $"{parts.Count} 张图片    {plan.Width} × {plan.Height} px    PDF {(across ? "从左到右" : "从上到下")} {pages} 页";
            }
            catch (Exception ex) { note.Text = ex.Message; }
            finally { Buttons(); }
        }
        void Rebuild(int index)
        {
            list.ItemsSource = parts.Select((p, i) => $"{i+1}. {p.Name}  ·  {p.Image.Width} × {p.Image.Height}").ToArray();
            list.SelectedIndex = Math.Min(index, parts.Count - 1);
            if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
            PreviewJoin();
        }
        void Reorder(int delta)
        {
            int index = list.SelectedIndex;
            if (busy || index < 0 || index + delta < 0 || index + delta >= parts.Count) return;
            if (delta == 0)
            {
                parts[index].Image.Dispose();
                parts.RemoveAt(index);
            }
            else (parts[index], parts[index + delta]) = (parts[index + delta], parts[index]);
            Rebuild(index + delta);
        }
        async Task Work(Func<Task> action)
        {
            if (busy) return;
            busy = true;
            toolbar.IsEnabled = split.IsEnabled = pdf.IsEnabled = finish.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { if (!token.IsCancellationRequested) note.Text = ex.Message; }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested)
                {
                    toolbar.IsEnabled = split.IsEnabled = true;
                    Buttons();
                }
            }
        }
        async Task Add(bool useCurrent)
        {
            var paths = new List<string>();
            if (useCurrent) paths.Add("当前图片");
            else if (choosePaths != null) paths.AddRange(await choosePaths());
            else
            {
                var chosen = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                    Title = "选择拼接图片", AllowMultiple = true, FileTypeFilter = [
                        new FilePickerFileType("图片") { Patterns = ["*.png","*.jpg","*.jpeg","*.webp","*.bmp","*.gif","*.tif","*.tiff"] }
                    ] });
                try
                {
                    foreach (var file in chosen)
                        paths.Add(file.TryGetLocalPath() ?? throw new IOException("请先将图片保存到本地目录。"));
                }
                finally { foreach (var file in chosen) file.Dispose(); }
            }
            if (paths.Count == 0) return;
            if (parts.Count + paths.Count > ImageJoin.MaxImages)
                throw new IOException($"最多可添加 {ImageJoin.MaxImages} 张图片。");
            long pixels = parts.Sum(p => (long)p.Image.Width * p.Image.Height);
            var batch = new List<(string Name, SKBitmap Image)>();
            try
            {
                foreach (string path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    note.Text = $"正在读取图片  {batch.Count + 1} / {paths.Count}";
                    SKBitmap next = useCurrent
                        ? CurrentPixels() ?? throw new IOException("当前图片不可用。")
                        : await Task.Run(() => DesktopCapture.ReadImage(path), token);
                    batch.Add((Path.GetFileName(path), next));
                    token.ThrowIfCancellationRequested();
                    pixels += (long)next.Width * next.Height;
                    if (pixels > FrameLimits.MaxPixels) throw new IOException("图片合计超过 3200 万像素，请减少图片。");
                    next.SetImmutable();
                }
                parts.AddRange(batch);
                batch.Clear();
                Rebuild(parts.Count - 1);
            }
            finally { foreach (var part in batch) part.Image.Dispose(); }
        }
        async Task Finish(bool asPdf)
        {
            if (plan is not { } layout) return;
            note.Text = "正在合成原尺寸图片…";
            bool horizontal = axis.SelectedIndex == 1;
            bool clear = transparent.IsChecked == true;
            SKBitmap? joined = await Task.Run(() => DrawJoin(layout, parts, clear, false, token), token);
            SaveWindow? editor = null;
            try
            {
                if (token.IsCancellationRequested || closed) return;
                if (!asPdf)
                {
                    output?.Dispose();
                    output = joined;
                    joined = null;
                    dialog.Close(true);
                    return;
                }
                // Give the existing save dialog the composite, never the editor's
                // source or its individual parts. Cancelling leaves both intact.
                if (pinEditor != null || preparingPin || savingImage)
                    throw new IOException("请先完成当前保存操作。");
                editor = new SaveWindow { pinExport = true, Title = "多图拼接 · 分页 PDF",
                    Topmost = dialog.Topmost, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                pinEditor = editor;
                editor.EditorHeading.Text = "拼图另存为 PDF";
                editor.SourceActions.IsVisible = editor.DesktopActions.IsVisible = false;
                editor.CopyCommand.IsVisible = editor.WindowSharing.IsVisible = false;
                editor.GlobalF1.IsVisible = editor.PauseFullscreen.IsVisible = false;
                editor.CancelExport.IsVisible = true;
                editor.Save.ContextMenu = null;
                editor.Format.SelectedIndex = Array.IndexOf(Extensions, ".pdf");
                editor.Format.IsEnabled = false;
                editor.SetSource(joined, horizontal);
                joined = null;
                editor.ConfigureImageSave();
                editor.Title = "多图拼接 · 分页 PDF";
                await ShowSettingsDialog(editor, dialog);
                if (closed || token.IsCancellationRequested) return;
                history = editor.history;
                RefreshPlaces();
                note.Text = editor.exportedPath is string path
                    ? "已保存 " + Path.GetFileName(path) + "。可继续调整拼图。"
                    : "已取消保存，拼图仍可调整。";
            }
            finally
            {
                if (!ReferenceEquals(joined, editor?.source)) joined?.Dispose();
                if (ReferenceEquals(pinEditor, editor)) pinEditor = null;
                if (editor is { closed: false }) editor.Close();
            }
        }
        dialog.Closing += (_, args) => {
            if (pinEditor is not { IsVisible: true } editor) return;
            args.Cancel = true;
            editor.Activate();
        };
        dialog.Closed += (_, _) => stop.Cancel();
        list.SelectionChanged += (_, _) => Buttons();
        axis.SelectionChanged += (_, _) =>
        {
            int selected = align.SelectedIndex;
            align.ItemsSource = axis.SelectedIndex == 0 ? new[] { "左对齐", "居中", "右对齐" } : new[] { "顶对齐", "居中", "底对齐" };
            align.SelectedIndex = selected;
            PreviewJoin();
        };
        align.SelectionChanged += (_, _) => { if (align.SelectedIndex >= 0) PreviewJoin(); };
        gap.TextChanged += (_, _) => PreviewJoin();
        transparent.IsCheckedChanged += (_, _) => PreviewJoin();
        up.Click += (_, _) => Reorder(-1);
        down.Click += (_, _) => Reorder(1);
        remove.Click += (_, _) => Reorder(0);
        files.Click += (_, _) => pending = Work(() => Add(false));
        current.Click += (_, _) => pending = Work(() => Add(true));
        cancel.Click += (_, _) => dialog.Close(false);
        pdf.Click += (_, _) => pending = Work(() => Finish(true));
        finish.Click += (_, _) => pending = Work(() => Finish(false));
        try
        {
            PreviewJoin();
            if (!await ShowSettingsDialog(dialog, this) || output == null || closed) return;
            if (source != original || loadingImage || capturing || savingImage)
                throw new IOException("工作台已变化，请重新拼接。");
            SetSource(output, axis.SelectedIndex == 1);
            output = null;
            Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            ActivateEditor(false);
            Report("拼图已打开，可继续标注或导出。");
        }
        catch (Exception ex) { if (!closed) Report(ex.Message); }
        finally
        {
            stop.Cancel();
            await pending;
            image.Source = null;
            shown?.Dispose();
            output?.Dispose();
            foreach (var part in parts) part.Image.Dispose();
        }
    }
}
