using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private HistoryBrowser? browser;
    private Rect pagePanel;
    private bool Browsing => browser?.Page == this;

    // A history page is its own picker surface, so the current desktop,
    // selection, in-progress document and undo history survive page changes.
    private sealed class HistoryBrowser(Window host, RegionPicker root, Action<RegionPicker> display,
        CancellationToken revoke) : IDisposable
    {
        private LegacyReview[]? files;
        private readonly Dictionary<int,PinMark[]> drafts = [];
        private PinMark[]? original;
        private ReviewAnchor? anchor;
        private int index = -1;
        private CancellationTokenSource? loading;
        private bool disposed;
        private Rect monitor;
        private PixelPoint placementCenter;
        private PixelRect[] placementScreens = [];
        internal RegionPicker Root => root;
        internal RegionPicker? Page { get; private set; }
        internal bool Busy => loading != null;
        private bool Edited => Page != null && (drafts.ContainsKey(index) || Page.ink?.Marks != original);

        internal void CancelLoad() => loading?.Cancel();

        private void Report(string message)
        {
            var picker = Page ?? root;
            picker.layerWarning = message;
            picker.InvalidateVisual();
        }

        private void StoreDraft()
        {
            if (Edited) drafts[index] = Page!.ink!.Marks;
        }

        private void Release()
        {
            if (Page == null) return;
            Page.ReleasePreview();
            Page.image.Dispose();
            Page.snapPixels?.Dispose();
            Page = null;
            original = null;
            anchor = null;
        }

        internal void Leave()
        {
            if (Page == null || Busy || !Page.FinishText(true)) return;
            StoreDraft();
            display(root);
            Release();
            index = -1;
            root.layerWarning = null;
            root.InvalidateVisual();
        }

        internal void Accept(Layers layers)
        {
            if (Page?.snapPixels is not { } frame) throw new IOException("历史画面已失效。");
            var bounds = HistoryBounds(anchor,placementScreens,Page.selectionSize,placementCenter);
            layers.SelectHistory(frame,new HistoryPageInfo(bounds,anchor,Edited,files![index].Note));
            Page.snapPixels = null;
        }

        private static (LegacyReview[] Items,int Skipped) ReadFiles(string data, CancellationToken token)
        {
            int limit = HistorySettings.Read(data);
            if (limit == 0) throw new IOException("截图历史已关闭。");
            var (items,skipped) = LegacyReview.Scan(Path.Combine(data,"history"),token);
            return (items.Take(limit).ToArray(),skipped);
        }

        private static (SKBitmap Pixels, PinMark[] Marks, ReviewAnchor? Anchor) ReadPage(
            LegacyReview item, PixelRect[] screens)
        {
            var (seed,marks,_) = item.WorkbenchData();
            ReviewAnchor? placement = null;
            try { placement = ReviewAnchor.Read(seed.Info,screens); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or OverflowException) { }
            using var image = SKBitmap.Decode(seed.Baseline) ?? throw new IOException("无法读取截图记录。");
            var pixels = image.Copy(SKColorType.Bgra8888) ?? throw new IOException("无法转换截图记录。");
            return (pixels,marks,placement);
        }

        internal async void Browse(int step)
        {
            var current = Page ?? root;
            if (disposed || Busy || current.anchor != null || current.moving != null || current.ink?.Active == true ||
                current.reviewingText || !current.FinishText(true)) return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(revoke);
            var token = request.Token;
            loading = request;
            bool leave = false;
            try
            {
                int next = index + step, skipped = 0;
                if (next < 0)
                {
                    if (Page == null) Report("当前已是本次截图，按逗号查看历史。");
                    else leave = true;
                    return;
                }
                if (files == null)
                {
                    (files,skipped) = await Task.Run(() => ReadFiles(Portable.Data,token),token);
                    token.ThrowIfCancellationRequested();
                }
                var screens = DesktopCapture.Displays(host.Screens,false).Areas;
                if (Page == null)
                {
                    monitor = root.MonitorBounds(root.ContentRect());
                    placementCenter = host.PointToScreen(monitor.Center);
                    placementScreens = screens;
                }
                for (; next >= 0 && next < files.Length; next += step)
                {
                    var item = files[next];
                    SKBitmap? pixels = null;
                    Bitmap? view = null;
                    try
                    {
                        (pixels,var marks,var place) = await Task.Run(() => ReadPage(item,screens),token);
                        token.ThrowIfCancellationRequested();
                        if (disposed || !host.IsVisible || host.Content != current.surface) return;
                        var size = new PixelSize(pixels.Width,pixels.Height);
                        var layer = new RegionInk(size);
                        layer.Load(drafts.GetValueOrDefault(next) ?? marks);
                        view = new Bitmap(PixelFormat.Bgra8888,
                            pixels.AlphaType == SKAlphaType.Opaque ? AlphaFormat.Opaque : AlphaFormat.Premul,
                            pixels.GetPixels(),size,new Vector(96,96),pixels.RowBytes);
                        var picker = new RegionPicker(view,root.confirm)
                        {
                            Focusable = true, browser = this, ink = layer, snapPixels = pixels,
                            pagePanel = HistoryPanel(monitor,size), toolbar = current.toolbar,
                            regionAction = root.regionAction, primary = root.primary
                        };
                        picker.AddPageHeader(next,files.Length,monitor.Width);
                        StoreDraft();
                        Release();
                        Page = picker;
                        view = null;
                        pixels = null;
                        original = layer.Marks;
                        index = next;
                        anchor = place;
                        picker.recalled = new PixelRect(size);
                        display(picker);
                        if (skipped > 0) Report($"已跳过 {skipped} 条无法读取的记录。");
                        return;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                        ArgumentException or OverflowException or FormatException or System.Xml.XmlException)
                    { skipped++; }
                    finally { pixels?.Dispose(); view?.Dispose(); }
                }
                if (step < 0 && Page != null) leave = true;
                else Report(skipped > 0 ? "没有更多可读取的记录。" :
                    files.Length == 0 ? "尚无截图历史。" : "已到最早的截图。");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { if (!disposed) Report(error.Message); }
            finally
            {
                loading = null;
                if (leave && !disposed && !revoke.IsCancellationRequested) Leave();
            }
        }

        internal void Draw(DrawingContext dc, RegionPicker picker)
        {
            var panel = picker.pagePanel;
            var content = picker.ContentRect();
            dc.FillRectangle(Brushes.Black,new Rect(picker.Bounds.Size));
            dc.DrawImage(root.image,root.ContentRect(picker.Bounds.Size));
            dc.FillRectangle(Brush.Parse("#A0071D20"),new Rect(picker.Bounds.Size));
            dc.DrawRectangle(picker.BarBackground,null,panel);
            dc.DrawImage(picker.image,content);
            picker.DrawSelection(dc,new PixelRect(picker.selectionSize),content,new RectangleGeometry(content),false);
            if (picker.layerWarning != null)
            {
                var warning = Caption(picker.layerWarning,picker.InkForeground);
                var at = new Point(Math.Max(0,panel.Center.X-warning.Width/2),Math.Max(0,panel.Y-27));
                dc.DrawRectangle(picker.BarBackground,null,new Rect(at,new Size(warning.Width+8,24)),4,4);
                dc.DrawText(warning,new Point(at.X+4,at.Y+2));
            }
        }

        public void Dispose()
        {
            disposed = true;
            loading?.Cancel();
            Release();
            drafts.Clear();
        }
    }

    private static PixelRect HistoryBounds(ReviewAnchor? anchor, PixelRect[] displays, PixelSize size, PixelPoint center)
    {
        if (anchor != null && anchor.Selection.Size == size &&
            anchor.Backend == ReviewAnchor.CurrentBackend && anchor.Backend != "portal")
        {
            try
            {
                var display = anchor.Resolve(displays);
                var r = anchor.Region(anchor.Frame);
                int X(int x) => display.X+(int)Math.Round((double)x*display.Width/anchor.Frame.Width);
                int Y(int y) => display.Y+(int)Math.Round((double)y*display.Height/anchor.Frame.Height);
                return new PixelRect(X(r.X),Y(r.Y),Math.Max(1,X(r.Right)-X(r.X)),Math.Max(1,Y(r.Bottom)-Y(r.Y)));
            }
            catch (IOException) { }
        }
        var screen = displays.FirstOrDefault(s => s.Contains(center),displays[0]);
        var scale = Math.Min(1,Math.Min((double)screen.Width/size.Width,(double)screen.Height/size.Height));
        int w = Math.Max(1,(int)(size.Width*scale)), h = Math.Max(1,(int)(size.Height*scale));
        return new PixelRect(screen.X+(screen.Width-w)/2,screen.Y+(screen.Height-h)/2,w,h);
    }

    private static Rect HistoryPanel(Rect monitor, PixelSize size)
    {
        double width = Math.Max(1,Math.Min(Math.Min(1080,monitor.Width-28),Math.Max(590,size.Width+36)));
        double height = Math.Max(1,Math.Min(Math.Min(680,monitor.Height-112),Math.Max(195,size.Height+80)));
        return new Rect(monitor.Left+(monitor.Width-width)/2,monitor.Top+Math.Max(0,(monitor.Height-height-54)/2),width,height);
    }

    private Rect PageContent()
    {
        var panel = pagePanel;
        double scale = Math.Max(0.001,Math.Min(1,Math.Min((panel.Width-4)/selectionSize.Width,
            (panel.Height-48)/selectionSize.Height)));
        double w = selectionSize.Width*scale, h = selectionSize.Height*scale;
        return new Rect(panel.Center.X-w/2,panel.Center.Y+22-h/2,w,h);
    }

    private void AddPageHeader(int index, int total, double monitorWidth)
    {
        var panel = pagePanel;
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
            Width = Math.Min(290, monitorWidth / 2),
            VerticalAlignment = VerticalAlignment.Center };
        void Add(string id,string label, Action run, bool enabled = true)
        {
            var button = new Button { Name = id, Content = label, Width = Math.Clamp((nav.Width-12)/3,32,88),
                Height = 30, Padding = new Thickness(4,1), Focusable = false, IsEnabled = enabled,
                HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_,_) => run();
            nav.Children.Add(button);
        }
        Add("older","较早　,", () => browser!.Browse(1),index+1 < total);
        Add("newer",index == 0 ? "当前画面　." : "较新　.", () => browser!.Browse(-1));
        Add("return","返回选区", () => browser!.Leave());
        var title = new TextBlock { Name="historyCaption",
            Text = $"截图历史　{index+1} / {total}　　{selectionSize.Width} × {selectionSize.Height} px",
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Bind(TextBlock.ForegroundProperty,title.GetResourceObservable("FlyPinLight"));
        Grid.SetColumn(nav,1);
        var controls = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(10,4,6,4),
            Children = { title,nav } };
        var header = new Border { Name = "historyPage", Width = panel.Width, Height = 44, ClipToBounds = true,
            Background = BarBackground, Child = new Grid { Children = { new AuroraSky(), controls } } };
        Canvas.SetTop(header,panel.Y);
        Canvas.SetLeft(header,panel.X);
        textLayer.Children.Add(header);
        AutomationProperties.SetName(this,"历史截图标注画布");
    }
}
