using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal static void CheckInkSize(PinMark[] annotations)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(new InkData(annotations, false)).Length > MaxInkBytes)
            throw new IOException("标注数据过大，无法完整恢复。");
    }

    internal static PinWindow FromReview(byte[] png, PinMark[] annotations, Action<string> report, PinDocument? document = null)
    {
        CheckInkSize(annotations);
        using var input = new MemoryStream(png);
        var bitmap = new Bitmap(input);
        PinWindow? pin = null;
        try
        {
            pin = new PinWindow(bitmap, report);
            if (annotations.Length > 0) pin.PaintInk(annotations, document?.Hidden == true);
            if (document is { Zoom: >0 })
            {
                pin.SetEffects(document.Effects);
                pin.documentZoom = document.Zoom;
            }
            return pin;
        }
        catch
        {
            if (pin == null) bitmap.Dispose();
            else pin.ExitSession(false);
            throw;
        }
    }
}

public partial class SaveWindow
{
    private Window? reviewHistory;
#if CLASSIC_NATIVE
    private Func<string,string?>? testHistoryPicker = null;
#endif
    private bool openingReview;
    private static LegacyReview[] HistorySelection(ListBox list) =>
        list.Selection.SelectedIndexes.Order().Select(i => (LegacyReview)list.Items[i]!).ToArray();

    private async Task OpenReview(string path, bool retake, Action<string>? feedback = null,
                                  CancellationToken cancel = default)
    {
        var tell = feedback ?? Report;
        if (openingReview) { tell("正在打开另一份截图记录。"); return; }
        openingReview = true;
        try
        {
            var record = await Task.Run(() => LegacyReview.OpenPin(path, retake));
            if (closed || cancel.IsCancellationRequested) return;
            AddPin(PinWindow.FromReview(record.Original, record.Marks, Report,record));
            tell($"已贴出{(retake ? "复拍图" : "原图")}，{record.Marks.Length} 个标注可编辑。原记录未修改。" +
                (!retake && record.HasRetake ? " 可在截图历史中选择复拍图。" : ""));
        }
        catch (Exception error) { if (!closed) tell("无法打开截图记录。" + error.Message); }
        finally { openingReview = false; }
    }

    private static LegacyReview LoadLegacyBaseline(string folder) =>
        LegacyReview.Inspect(FindLegacyBaseline(folder) ?? throw new IOException("旧版基准已移动或不存在。"));

    private async Task<LegacyReview?> RenameHistoryEntry(Window owner, LegacyReview item, CancellationToken stop)
    {
        var field = new TextBox { Text = item.Label, MaxLength = 72, PlaceholderText = "截图名称" };
        ConfigureEditor(field);
        var status = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text = "保留原图、备注和复拍内容。自动截图改名后仍计入历史上限，超限后可从回收站还原。" };
        var apply = new Button { Content = "重命名", IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var dialog = new Window { Title = "重命名截图", Width = 430, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            Content = new StackPanel { Margin = new(20), Spacing = 12, Children = {
                field, status,
                new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, apply } }
            }} };
        dialog.Opened += (_, _) => { field.Focus(); field.SelectAll(); };
        dialog.Closing += (_, e) => { if (!apply.IsEnabled) e.Cancel = true; };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += async (_, _) =>
        {
            string value = field.Text ?? "";
            field.IsEnabled = apply.IsEnabled = cancel.IsEnabled = false;
            LegacyReview? result;
            try { result = await Task.Run(() => item.RenameLocal(value, stop), stop); }
            catch (Exception error) { status.Text = error.Message; return; }
            finally { field.IsEnabled = apply.IsEnabled = cancel.IsEnabled = true; }
            dialog.Close(result);
        };
        return await ShowCapturableDialog<LegacyReview?>(dialog, owner, () => apply.IsEnabled);
    }

    private void ShowReviewHistory()
    {
        if (reviewHistory != null) { reviewHistory.Activate(); return; }
        var window = new Window { Title = "截图历史", Width = 822, Height = 497,
            MinWidth = 640, MinHeight = 390, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        reviewHistory = window;
        ClassicCaptureFields.Apply(window);
        var search = new TextBox { Name = "search", MaxLength = 128, Height = 32, CornerRadius = new(9),
            Padding = new Thickness(9,3), VerticalContentAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(search,"搜索日期、时间或名称");
        search.Bind(BackgroundProperty,search.GetResourceObservable("FlyPinField"));
        search.Bind(BorderBrushProperty,search.GetResourceObservable("FlyPinEdge"));
        ToolTip.SetTip(search, $"支持日期、时间、名称或备注。按 {DesktopKeys.Label}+F 重新搜索。");
        ConfigureEditor(search);
        string home = Path.Combine(Portable.Data, "history");
        var browse = new Button { Content = "选择历史目录" };
        var local = new Button { Content = "本机历史" };
        var legacy = new Button { Content = "旧版基准",
            IsVisible = File.Exists(Path.Combine(Portable.Data, "baseline.flypin")) };
        ToolTip.SetTip(legacy, "只读查看旧版单独保存的基准。点“导入本机”可保留历史副本。");
        var import = new Button { Content = "导入本机", IsEnabled = false };
        var cancelImport = new Button { Content = "取消导入", IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(cancelImport,"取消导入并保留原文件  Esc");
        CancellationTokenSource? importing = null;
        var original = new Button { Content = "贴出原图", IsEnabled = false };
        var open = new Button { Name = "open", Content = "打开截图", IsEnabled = false };
        var follow = new Button { Content = "窗口基准" };
        var reconnect = new Button { Content = "窗口复拍", IsEnabled = false };
        ToolTip.SetTip(follow, "选择一个窗口并框选基准。跟随期间可多次复拍。");
        ToolTip.SetTip(reconnect, "选择窗口并框选区域，与当前记录的基准进行对照");
        var ranges = new Button { Content = "选区记忆" };
        var policy = new Button { Content = "自动保存设置" };
        var baseline = new Button { Content = "新建基准" };
        var again = new Button { Content = "原位复拍", IsEnabled = false };
        var rebind = new Button { Content = "重新框选", IsEnabled = false };
        ToolTip.SetTip(baseline, "框选屏幕区域并保存到本机历史");
        ToolTip.SetTip(again, "重新截取上次的屏幕位置，保存为新的本机记录");
        ToolTip.SetTip(rebind, "重新选择与基准同尺寸的区域，保存副本并对照");
        var compare = new Button { Content = "对照复拍", IsEnabled = false };
        var repeat = new Button { Content = "贴出复拍图", IsEnabled = false };
        string trash = home + "-trash";
        var bin = new Button { Content = "回收站" };
        var move = new Button { Name = "delete", Content = "删除…", IsEnabled = false };
        var rename = new Button { Name = "rename", Content = "重命名", IsEnabled = false };
        ToolTip.SetTip(rename, "F2 重命名选中的本机记录，保留原图和复拍内容。");
        var pdf = new Button { Name = "exportPdf", Content = "导出 PDF…", IsEnabled = false };
        var export = new Button { Name = "export", Content = "导出 PNG…", IsEnabled = false };
        var list = new ListBox { Name = "records", SelectionMode = SelectionMode.Multiple,
            BorderThickness = new Thickness(0) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        var message = new TextBlock { Name = "detail", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        message.PropertyChanged += (_,e) => { if (e.Property == TextBlock.TextProperty) ToolTip.SetTip(message,message.Text); };
        var location = new TextBlock { TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        list.Bind(BackgroundProperty,list.GetResourceObservable("FlyPinPanel"));
        message.Bind(TextBlock.ForegroundProperty,message.GetResourceObservable("FlyPinMuted"));
        var head = new Grid { Children = { ClassicTitleStrip("截图历史") } };
        var more = new Button { Content = "更多 ▾", Padding = new Thickness(12,3), CornerRadius = new(9),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0,0,14,0), Opacity = 0 };
        ToolTip.SetTip(more,"回收站、导入和复拍  Alt+M");
        more.Bind(BackgroundProperty,more.GetResourceObservable("FlyPinPanel"));
        more.Bind(BorderBrushProperty,more.GetResourceObservable("FlyPinEdge"));
        head.Children.Add(more);
        var find = new Grid { ColumnDefinitions = new("130,*"), VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = "搜索日期或名称", Margin = new Thickness(3,0),
                VerticalAlignment = VerticalAlignment.Center }, search } };
        Grid.SetColumn(search,1);
        var panel = new Grid { Margin = new Thickness(17,0,17,10), RowDefinitions = new("56,*,35,40,Auto"),
            ColumnDefinitions = new("35*,65*"), ColumnSpacing = 8 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Children = { move,rename,pdf,export,open } };
        actions.Margin = new Thickness(0,0,4,0);
        foreach (var action in actions.Children.OfType<Button>())
        {
            action.Width = 104; action.Height = 34; action.CornerRadius = new(10);
            action.HorizontalContentAlignment = HorizontalAlignment.Center;
            action.VerticalContentAlignment = VerticalAlignment.Center;
            action.Bind(BackgroundProperty,action.GetResourceObservable(action == open ? "FlyPinMint" : "FlyPinPanel"));
            action.Bind(BorderBrushProperty,action.GetResourceObservable("FlyPinEdge"));
            action.Bind(ForegroundProperty,action.GetResourceObservable(action == open ? "FlyPinAccentText" : "FlyPinLight"));
        }
        var capture = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 5, LineSpacing = 5,
            Children = { local,legacy,browse,bin,import,compare,repeat,original,baseline,again,rebind,follow,reconnect,policy,ranges } };
        var extras = new StackPanel { Spacing = 5, IsVisible = false, Children = { location, capture } };
        void SetToolsVisibility() => more.Opacity = extras.IsVisible || head.IsPointerOver || more.IsFocused ? 1 : 0;
        head.PointerEntered += (_,_) => SetToolsVisibility();
        head.PointerExited += (_,_) => SetToolsVisibility();
        more.GotFocus += (_,_) => SetToolsVisibility();
        more.LostFocus += (_,_) => SetToolsVisibility();
        void ToggleTools()
        {
            extras.IsVisible = !extras.IsVisible;
            more.Content = extras.IsVisible ? "收起 ▴" : "更多 ▾";
            SetToolsVisibility();
        }
        more.Click += (_,_) => ToggleTools();
        var tools = new MenuItem { Header = "更多操作 / 回收站", InputGesture = new KeyGesture(Key.M,KeyModifiers.Alt) };
        tools.Click += (_,_) => ToggleTools();
        list.ContextMenu = new ContextMenu { Items = { tools } };
        var summary = new TextBlock { Name = "count", Margin = new Thickness(3,0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var images = new PinHistoryPreview(list,message);
        bool exporting = false;
        window.Closing += (_, e) => { if (exporting && !closed && !e.IsProgrammatic) e.Cancel = true; };
        capture.Bind(IsEnabledProperty, actions.GetObservable(IsEnabledProperty));
        void Cell(Control child, int row, int column = 0, int span = 1)
        {
            Grid.SetRow(child,row);
            Grid.SetColumn(child,column);
            Grid.SetColumnSpan(child,span);
            panel.Children.Add(child);
        }
        Cell(find,0,0,2);
        Cell(list,1);
        Cell(images.View,1,1);
        Cell(summary,2);
        Cell(cancelImport,2);
        Cell(message,2,1);
        Cell(actions,3,0,2);
        Cell(extras,4,0,2);
        var shell = new Grid { RowDefinitions = new("41,*"), Children = { head,panel } };
        Grid.SetRow(panel,1);
        window.Content = shell;
        var lifetime = new CancellationTokenSource();
        window.Closed += (_, _) => { lifetime.Cancel(); images.Dispose(); reviewHistory = null; baselineAdded = null; };
        List<LegacyReview> entries = [];
        int failed = 0;
        void Filter()
        {
            var previous = (list.SelectedItem as LegacyReview)?.Path;
            var terms = (search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var results = terms.Length <= 1 ? LegacyReview.Search(entries,search.Text) :
                entries.Where(item => terms.All(term => item.ToString().Contains(term,StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(item.Path).Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
            list.ItemsSource = results;
            list.SelectedIndex = results.Length == 0 ? -1 : Math.Max(0,Array.FindIndex(results,r => r.Path == previous));
            if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
            if (results.Length == 0)
            {
                images.Select(null);
                summary.Text = $"0 / {entries.Count} 张　已选 0 张";
                message.Text = entries.Count == 0 ? "截图完成后会出现在这里" : "没有符合条件的截图";
            }
            if (failed > 0) summary.Text += $"　{failed} 个文件无法读取";
        }
        async Task Reload(string folder, bool legacySlot = false)
        {
            actions.IsEnabled = search.IsEnabled = list.IsEnabled = false;
            list.UnselectAll();
            message.Text = "正在读取截图记录…";
            try
            {
                // The old workbench used a single mutable baseline outside
                // history. Never enumerate the data root or offer to move it.
                if (legacySlot)
                {
                    var item = await Task.Run(() => LoadLegacyBaseline(folder), lifetime.Token);
                    if (lifetime.IsCancellationRequested) return;
                    entries = [item];
                    failed = 0;
                    search.Text = "";
                    folder = item.Path;
                }
                else (entries, failed) = await Task.Run(() => LegacyReview.Scan(folder, lifetime.Token));
                if (lifetime.IsCancellationRequested) return;
                ToolTip.SetTip(location, folder);
                location.Text = folder;
                Filter();
                if (legacySlot) message.Text = "这是旧版基准。点“导入本机”可复制到截图历史，原文件会保留。";
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception ex) { message.Text = ex.Message; }
            finally { actions.IsEnabled = search.IsEnabled = list.IsEnabled = true; }
        }
        async Task Open(bool retake)
        {
            if (original.IsEnabled && list.SelectedItem is LegacyReview item && (!retake || item.Retake))
                await OpenReview(item.Path, retake, text => message.Text = text, lifetime.Token);
        }
        async Task OpenSelected()
        {
            if (!open.IsEffectivelyEnabled || list.SelectedItem is not LegacyReview item) return;
            actions.IsEnabled = search.IsEnabled = list.IsEnabled = false;
            try
            {
                await LoadReviewInWorkbench(item,lifetime.Token);
                if (!lifetime.IsCancellationRequested) window.Close();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) { message.Text = "无法打开截图。" + error.Message; }
            finally { actions.IsEnabled = search.IsEnabled = list.IsEnabled = true; }
        }
        list.SelectionChanged += (_, _) => {
            int count = list.SelectedItems!.Count;
            open.IsEnabled = original.IsEnabled = count == 1;
            again.IsEnabled = rebind.IsEnabled = reconnect.IsEnabled = count == 1 && location.Text != trash;
            import.IsEnabled = count == 1 && location.Text != home && location.Text != trash;
            rename.IsEnabled = count == 1 && location.Text == home;
            compare.IsEnabled = repeat.IsEnabled = count == 1 && list.SelectedItem is LegacyReview { Retake: true };
            export.IsEnabled = pdf.IsEnabled = count > 0;
            move.IsEnabled = count > 0 && (location.Text == home || location.Text == trash);
            move.Content = location.Text == trash ? "还原" : "删除…";
            summary.Text = $"{list.Items.Count} / {entries.Count} 张　已选 {count} 张";
            images.Select(list.SelectedItem as LegacyReview, () => open.IsEnabled = false);
            if (count == 0) message.Text = "请选择截图";
        };
        async Task RenameSelected()
        {
            if (!rename.IsEffectivelyEnabled || list.SelectedItem is not LegacyReview item) return;
            actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
            try
            {
                var renamed = await RenameHistoryEntry(window, item, lifetime.Token);
                if (renamed == null || lifetime.IsCancellationRequested) return;
                entries[entries.IndexOf(item)] = renamed;
                entries.Sort((a, b) => StringComparer.Ordinal.Compare(b.Path, a.Path));
                Filter();
                list.UnselectAll();
                if (list.Items.OfType<LegacyReview>().Contains(renamed))
                {
                    list.SelectedItem = renamed;
                    list.ScrollIntoView(list.SelectedIndex);
                    message.Text = "已重命名。";
                }
                else message.Text = "已重命名。当前搜索条件不匹配，清空搜索即可查看。";
            }
            catch (Exception ex) { message.Text = ex.Message; }
            finally { actions.IsEnabled = list.IsEnabled = search.IsEnabled = true; list.Focus(); }
        }
        rename.Click += async (_, _) => await RenameSelected();
        window.AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            // The window sees tunneled keys before the search box. Keep the
            // first Enter/Escape with the user's pending composition.
            if (IsCompositionKey(e)) return;
            if (e.Key == Key.M && e.KeyModifiers == KeyModifiers.Alt)
            { e.Handled = true; ToggleTools(); return; }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (importing != null) CancelImport();
                else if (!exporting) window.Close();
                return;
            }
            if (!actions.IsEnabled) return;
            if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                if (e.Key == Key.F) { e.Handled = true; search.Focus(); search.SelectAll(); }
                else if (e.Key == Key.A && list.IsKeyboardFocusWithin) { e.Handled = true; list.SelectAll(); }
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter && open.IsEnabled) { e.Handled = true; await OpenSelected(); }
            else if (e.Key == Key.F2 && list.IsKeyboardFocusWithin) { e.Handled = true; await RenameSelected(); }
            else if (e.Key == Key.Delete && list.IsKeyboardFocusWithin && move.IsEnabled)
            {
                e.Handled = true;
                move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }, RoutingStrategies.Tunnel);
        search.TextChanged += (_, _) => Filter();
        open.Click += async (_,_) => await OpenSelected();
        original.Click += async (_, _) => await Open(false);
        repeat.Click += async (_, _) => await Open(true);
        compare.Click += async (_, _) => {
            if (list.SelectedItem is not LegacyReview item) return;
            actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
            message.Text = "正在比较两次截图…";
            try
            {
                var diff = await Task.Run(() => item.Difference(lifetime.Token));
                if (lifetime.IsCancellationRequested) return;
                var viewer = new ReviewViewer(item, diff);
                await viewer.ShowDialog(window);
                message.Text = "已关闭对照，原记录保持不变。";
            }
            catch (Exception ex) { message.Text = ex.Message; }
            finally { actions.IsEnabled = list.IsEnabled = search.IsEnabled = true; }
        };
        async Task Take(bool create, bool samePlace)
        {
            var item = list.SelectedItem as LegacyReview;
            if (capturing || (!create && item == null)) return;
            bool againFocused = again.IsFocused, restoreAgain = false;
            actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
            var cancel = lifetime.Token;
            try
            {
                message.Text = "正在准备截图…";
                var seed = create ? null : await Task.Run(() => item!.Seed(), cancel);
                cancel.ThrowIfCancellationRequested();
                var anchor = samePlace ? ReviewAnchor.Read(seed!.Info, DesktopCapture.Displays(Screens).Areas) : null;
                // An archived window has no live identity. Keep History open
                // and refer to its own selection command, not the workbench's.
                if (anchor is { NeedsWindow: true, ActiveWindow: null })
                {
                    restoreAgain = againFocused;
                    message.Text = $"原窗口绑定已失效，请点“重新框选”选择 {seed!.Size.Width} × {seed.Size.Height} px 区域。";
                    return;
                }
                var shot = new ReviewCapture(seed, anchor);
                window.Hide();
                try { await Capture(cancel: cancel, review: shot); }
                finally { if (!closed && !cancel.IsCancellationRequested) { ShowWindow(); window.Activate(); } }
                if (cancel.IsCancellationRequested || closed) return;
                if (shot.Png == null) { message.Text = "已取消，未保存截图。"; return; }
                if (shot.Resized) throw new IOException($"请重新框选 {seed!.Size.Width} × {seed.Size.Height} px 的区域，复拍尺寸需与基准一致。");
                message.Text = "正在保存到本机历史…";
                var saved = await Task.Run(() => shot.Save(home, cancel), cancel);
                if (cancel.IsCancellationRequested) return;
                search.Text = "";
                await Reload(home);
                if (cancel.IsCancellationRequested) return;
                list.SelectedItem = entries.FirstOrDefault(e => e.Path == saved.Path);
                if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
                if (create) { message.Text = "已保存基准。点击原位复拍，或重新框选其他位置。"; return; }
                actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
                message.Text = "复拍副本已保存，正在比较…";
                var diff = await Task.Run(() => saved.Difference(cancel), cancel);
                cancel.ThrowIfCancellationRequested();
                await new ReviewViewer(saved, diff).ShowDialog(window);
                message.Text = "复拍已保存为新记录。";
            }
            catch (OperationCanceledException) { message.Text = "已取消或超时。"; }
            catch (Exception ex) { message.Text = ex.Message; }
            finally
            {
                actions.IsEnabled = list.IsEnabled = search.IsEnabled = true;
                if (restoreAgain && window.IsVisible) again.Focus();
            }
        }
        async Task FollowWindow(LegacyReview? seed)
        {
            if (capturing || choosingLive != null || closed) return;
            actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
            message.Text = "请选择需要跟随的窗口。";
            string result = "窗口跟随已结束。";
            try
            {
                await WindowReview.Run(window, seed, home, lifetime.Token);
            }
            catch (OperationCanceledException) { result = "选择已取消或共享已结束。"; }
            catch (Exception ex) { result = ex.Message; }
            finally
            {
                if (!lifetime.IsCancellationRequested)
                {
                    search.Text = "";
                    await Reload(home);
                    message.Text = result;
                }
            }
        }
        follow.Click += async (_, _) => await FollowWindow(null);
        reconnect.Click += async (_, _) => {
            if (list.SelectedItem is LegacyReview selected) await FollowWindow(selected);
        };
        ranges.Click += async (_, _) => {
            try { await HistorySettings.Show(this, window, regions: true); }
            catch (Exception ex) { message.Text = ex.Message; }
        };
        policy.Click += async (_, _) => {
            try { await HistorySettings.Show(this, window); }
            catch (Exception ex) { message.Text = ex.Message; }
        };
        baseline.Click += async (_, _) => await Take(true, false);
        again.Click += async (_, _) => await Take(false, true);
        rebind.Click += async (_, _) => await Take(false, false);
        list.DoubleTapped += async (_, _) => await OpenSelected();
        local.Click += async (_, _) => await Reload(home);
        legacy.Click += async (_, _) => await Reload(Portable.Data, legacySlot: true);
        void CancelImport()
        {
            if (importing == null || importing.IsCancellationRequested) return;
            cancelImport.IsEnabled = false;
            message.Text = "正在取消导入…";
            importing.Cancel();
        }
        cancelImport.Click += (_, _) => CancelImport();
        import.Click += async (_, _) => {
            if (importing != null || !import.IsEffectivelyEnabled || list.SelectedItem is not LegacyReview item) return;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            importing = operation;
            actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
            summary.IsVisible = false;
            cancelImport.IsVisible = cancelImport.IsEnabled = true;
            cancelImport.Focus();
            message.Text = "正在校验并导入，原文件保持不变…";
            async Task ReportCopy(int percent)
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!operation.IsCancellationRequested) message.Text = $"正在复制截图记录… {percent}%";
                });
            }
            try
            {
                bool copied = await Task.Run(() => LegacyReview.Import(item.Path, home, operation.Token,
                    copyProgress: ReportCopy));
                if (!lifetime.IsCancellationRequested)
                    message.Text = copied ? "已导入。点击“本机历史”查看。" : "本机已有相同记录，已跳过。";
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            {
                if (!lifetime.IsCancellationRequested) message.Text = "已取消导入，原文件保持不变。";
            }
            catch (Exception ex) { if (!lifetime.IsCancellationRequested) message.Text = "导入失败。" + ex.Message; }
            finally
            {
                importing = null;
                cancelImport.IsVisible = false;
                summary.IsVisible = true;
                actions.IsEnabled = list.IsEnabled = search.IsEnabled = true;
                if (!lifetime.IsCancellationRequested) import.Focus();
            }
        };
        bin.Click += async (_, _) => await Reload(trash);
        move.Click += async (_, _) => {
            var items = HistorySelection(list);
            if (items.Length == 0 || !move.IsEffectivelyEnabled) return;
            bool restore = location.Text == trash;
            actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
            string result = restore ? $"已还原 {items.Length} 条。" : $"已移到回收站 {items.Length} 条。";
            try
            {
                if (!restore)
                {
                    var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
                    var confirm = new Button { Content = "删除" };
                    var dialog = new Window { Title = "删除截图", Width = 390, SizeToContent = SizeToContent.Height,
                        CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Content = new StackPanel { Margin = new(20), Spacing = 14, Children = {
                            new TextBlock { Text = $"将选中的 {items.Length} 张截图移到回收站？\n可从“更多”中的回收站还原。" },
                            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                                Spacing = 8, Children = { cancel,confirm } }
                        } } };
                    cancel.Click += (_,_) => dialog.Close(false);
                    confirm.Click += (_,_) => dialog.Close(true);
                    if (!await ShowSettingsDialog(dialog,window) || lifetime.IsCancellationRequested) return;
                }
                int kept = await Task.Run(() => LegacyReview.MoveLocal(items, restore, lifetime.Token));
                if (kept > 0) result += $"其中 {kept} 条自动截图将保留，不再自动清理。";
            }
            catch (Exception ex) { result = ex.Message; }
            finally { actions.IsEnabled = list.IsEnabled = search.IsEnabled = true; }
            if (lifetime.IsCancellationRequested) return;
            await Reload(restore ? trash : home);
            message.Text = result;
        };
        async Task<string?> PickFolder(string title)
        {
#if CLASSIC_NATIVE
            if (testHistoryPicker != null) return testHistoryPicker(title);
#endif
            if (DesktopCapture.UsesPortal)
            {
                var result = await FolderPortal.Choose(window, title, null, lifetime.Token);
                if (result.Available || lifetime.IsCancellationRequested) return result.Folder;
            }
            var picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
            using var chosen = picked.FirstOrDefault();
            return chosen?.TryGetLocalPath();
        }
        export.Click += async (_, _) => await Export(false);
        pdf.Click += async (_, _) => await Export(true);
        async Task<string?> PickPdf()
        {
            const string name = "截图历史.pdf", title = "导出截图 PDF";
#if CLASSIC_NATIVE
            if (testHistoryPicker != null) return testHistoryPicker(title);
#endif
            if (DesktopCapture.UsesPortal)
            {
                var (available, path) = await FolderPortal.Choose(window,title,null,lifetime.Token,name);
                if (available) return path;
            }
            using var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                Title = title, SuggestedFileName = name, DefaultExtension = "pdf", ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("PDF 文档") { Patterns = ["*.pdf"] }]
            });
            return file == null ? null : file.TryGetLocalPath() ?? throw new IOException("请选择本地可写目录。");
        }
        async Task Export(bool merge)
        {
            if (exporting || !actions.IsEnabled) return;
            var items = HistorySelection(list);
            if (items.Length == 0) return;
            exporting = true;
            actions.IsEnabled = list.IsEnabled = search.IsEnabled = false;
            try
            {
                if (merge)
                {
                    if (await PickPdf() is not string path) return;
                    lifetime.Token.ThrowIfCancellationRequested();
                    await LegacyReview.ExportPdf(items, Path.GetDirectoryName(path)!, lifetime.Token,
                        i => message.Text = $"正在合并第 {i} / {items.Length} 页…",path);
                    message.Text = $"已按列表顺序合并 {items.Length} 页至 {Path.GetFileName(path)}。";
                    return;
                }
                if (await PickFolder("选择 PNG 导出目录") is not string folder) return;
                int saved = 0, attempted = 0;
                string? error = null;
                foreach (var item in items)
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    message.Text = $"正在导出 {++attempted} / {items.Length}…";
                    try { await item.Export(folder, lifetime.Token); saved++; }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { error ??= Path.GetFileName(item.Path) + " " + ex.Message; }
                }
                message.Text = $"已导出 {saved} / {items.Length} 张。" + error;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception ex) { message.Text = ex.Message; }
            finally { exporting = false; actions.IsEnabled = list.IsEnabled = search.IsEnabled = true; }
        }
        browse.Click += async (_, _) => {
            try
            {
                if (await PickFolder("选择包含 .flypin 文件的历史目录") is string path && !lifetime.IsCancellationRequested)
                    await Reload(path);
            }
            catch (Exception ex) { message.Text = ex.Message; }
        };
        baselineAdded = entry =>
        {
            if (location.Text != home || !list.IsEnabled || lifetime.IsCancellationRequested) return;
            entries.Insert(0, entry);
            Filter();
            if (list.SelectedIndex >= 0 && string.IsNullOrWhiteSpace(search.Text))
                list.ScrollIntoView(list.SelectedIndex);
        };
        async void FirstOpen(object? sender, EventArgs args)
        {
            window.Opened -= FirstOpen;
            await Reload(home);
            if (!lifetime.IsCancellationRequested) search.Focus();
        }
        void ShowWindow() { if (IsVisible) window.Show(this); else window.Show(); }
        window.Opened += FirstOpen;
        ShowWindow();
    }
}
