using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Shape = Avalonia.Controls.Shapes.Path;

namespace FlyPin.Desktop;

// Keep a real hole in the desktop. An uncomposited X11 window can otherwise
// turn transparent pixels into an opaque black rectangle over the source.
internal sealed class ScrollPanels(Window toolbar, PixelRect screen, PixelRect? target, double scale,
    Grid? portalDock = null, PixelRect region = default, PixelSize desktop = default) : IDisposable
{
    private readonly List<Window> shades = [];
    private readonly ThumbnailView view = new();
    private Window? preview;
    private Border? anchored;
    private double stripHeight;
    private void SetDock(bool visible)
    {
        if (anchored == null) return;
        anchored.IsVisible=visible;
        toolbar.Height=stripHeight+(visible ? view.Height+8 : 0);
    }
    private bool enabled = true, expanded, suspended;
    private bool ended;
    private PixelSize size;
    private PixelRect work;

    internal static Button Icon(string id,string name,string tip,string path,bool primary = false)
    {
        var button = new Button { Name = id, Content = name, Width = 36, Height = 34, MinWidth = 0, MinHeight = 0,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new(0), CornerRadius = new(9), Padding = new(0) };
        button.Bind(Button.BackgroundProperty,button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinPanel"));
        button.Bind(Button.ForegroundProperty,button.GetResourceObservable(primary ? "FlyPinAccentText" : "FlyPinLight"));
        button.ContentTemplate = new FuncDataTemplate<string>((_,_) =>
        {
            var icon = new Shape { Data = StreamGeometry.Parse(path), Width = 22, Height = 22, StrokeThickness = 1.5,
                StrokeJoin = PenLineJoin.Round,StrokeLineCap = PenLineCap.Round };
            icon.Bind(Shape.StrokeProperty,button.GetObservable(Button.ForegroundProperty));
            return icon;
        });
        AutomationProperties.SetName(button,tip);
        ToolTip.SetTip(button,tip);
        return button;
    }

    private static Window Passive(string title,PixelRect area,double dpi) => new()
    {
        Title = title, Width = area.Width / dpi, Height = area.Height / dpi, CanResize = false,
        Position = area.Position, WindowStartupLocation = WindowStartupLocation.Manual, WindowDecorations = WindowDecorations.None,
        ShowInTaskbar = false, ShowActivated = false, Topmost = true
    };

    internal void Start()
    {
        if (ended) return;
        if (portalDock != null)
        {
            stripHeight=toolbar.Height;
            anchored = new Border { Name="longPreviewDock", HorizontalAlignment=HorizontalAlignment.Right,
                Margin=new Thickness(0,8,0,0), Child=view, IsHitTestVisible=false, IsVisible=false };
            anchored.Bind(Border.BackgroundProperty,toolbar.GetResourceObservable("FlyPinNight"));
            Grid.SetRow(anchored,1);
            portalDock.Children.Add(anchored);
            return;
        }
        if (target is not { } box) return;
        work = (toolbar.Screens.ScreenFromPoint(box.Position)?.WorkingArea ?? screen).Intersect(screen);
        if (work.Width <= 0 || work.Height <= 0) work = screen;
        var selection = screen.Intersect(box);
        if (selection.Width == 0 || selection.Height == 0) return;
        void Shade(int x,int y,int width,int height)
        {
            if (width < 2 || height < 2) return;
            var panel = Passive("长截图选区外遮罩",new PixelRect(x,y,width,height),scale);
            shades.Add(panel);
            panel.Background = Brush.Parse("#081317");
            panel.Opacity = .47;
            panel.Show();
            PinInput.SetPassThrough(panel,true);
            var actual = new PixelRect(panel.Position,PixelSize.FromSize(panel.ClientSize,panel.RenderScaling));
            if (actual.Intersects(box)) throw new IOException("遮罩与选区重叠。");
        }
        try
        {
            Shade(screen.X,screen.Y,screen.Width,selection.Y-screen.Y);
            Shade(screen.X,selection.Bottom,screen.Width,screen.Bottom-selection.Bottom);
            Shade(screen.X,selection.Y,selection.X-screen.X,selection.Height);
            Shade(selection.Right,selection.Y,screen.Right-selection.Right,selection.Height);
        }
        catch (Exception) { ClearShades(); } // Keep the unmodified capture area available.
        toolbar.PositionChanged += Moved;
    }

    private void ClearShades()
    {
        foreach (var panel in shades) panel.Close();
        shades.Clear();
    }

    private PixelRect ToolbarBounds => new(toolbar.Position,PixelSize.FromSize(new Size(toolbar.Width,toolbar.Height),toolbar.RenderScaling));
    internal bool OverlapsSelection => target is { } box && ToolbarBounds.Intersects(box);
    internal bool CanShowLive => !ended && (target.HasValue || anchored != null);
    internal bool PreviewOverlapsSelection => target is { } box && preview is { IsVisible:true } &&
        new PixelRect(preview.Position,PixelSize.FromSize(preview.ClientSize,preview.RenderScaling)).Intersects(box);
    private void Moved(object? sender,PixelPointEventArgs args) => Reposition();

    private bool Reposition()
    {
        if (ended || suspended || !enabled || size.Width <= 0 || size.Height <= 0) return false;
        if (anchored != null)
        {
            // Avoid covering a nearly full-screen source by default. An
            // explicit toggle always works, including on small monitors.
            if (!expanded && Math.Max(region.X,desktop.Width-region.Right)<size.Width+10*scale &&
                Math.Max(region.Y,desktop.Height-region.Bottom)<size.Height+10*scale)
            {
                SetDock(false);
                return false;
            }
            view.Width=size.Width/scale;
            view.Height=size.Height/scale;
            SetDock(true);
            return true;
        }
        if (target is not { } box) return false;
        int gap = (int)Math.Ceiling(10*scale);
        int w = size.Width, h = size.Height;
        PixelPoint[] candidates = [new(box.Right+gap,box.Bottom-h),new(box.X-w-gap,box.Bottom-h),
            new(box.Right-w,box.Bottom+gap),new(box.Right-w,box.Y-h-gap),
            new(work.X+gap,work.Y+gap),new(work.Right-w-gap,work.Y+gap),
            new(work.X+gap,work.Bottom-h-gap),new(work.Right-w-gap,work.Bottom-h-gap)];
        bool Show(PixelRect bounds,bool allowOverlap)
        {
            if (preview == null)
            {
                preview = Passive("长图预览",bounds,scale);
                preview.Content = view;
                preview.Bind(Window.BackgroundProperty,preview.GetResourceObservable("FlyPinNight"));
            }
            preview.Width = w / scale;
            preview.Height = h / scale;
            preview.Position = bounds.Position;
            if (!preview.IsVisible)
            {
                preview.Show();
                PinInput.SetPassThrough(preview,true);
            }
            if (allowOverlap || !PreviewOverlapsSelection) return true;
            preview.Hide();
            return false;
        }
        if (work.Width >= w && work.Height >= h)
        {
            PixelRect? fallback=null;
            foreach (var point in candidates)
            {
                var bounds = new PixelRect(Math.Clamp(point.X,work.X,work.Right-w),
                    Math.Clamp(point.Y,work.Y,work.Bottom-h),w,h);
                if (bounds.Intersects(ToolbarBounds)) continue;
                if (!bounds.Intersects(box) && Show(bounds,false)) return true;
                fallback ??= bounds;
            }
            // As in 1.0.1, reserve an overlapping corner only when explicitly
            // requested. The controller hides this window for every frame.
            if (expanded && fallback is { } corner) return Show(corner,true);
        }
        preview?.Hide();
        return false;
    }

    internal bool Toggle(ScrollSession session,bool aligned)
    {
        if (!CanShowLive) return false;
        if (anchored?.IsVisible==true) { enabled=false; SetDock(false); return true; }
        if (preview?.IsVisible == true) { enabled = false; preview.Hide(); return true; }
        enabled = expanded = true;
        Update(session,aligned);
        return preview?.IsVisible == true || anchored?.IsVisible == true;
    }

    internal void Update(ScrollSession session,bool aligned)
    {
        if (!CanShowLive || !enabled) return;
        var box=target ?? region;
        try
        {
            int maxW = (int)((session.Horizontal ? 340 : 188)*scale);
            int maxH = session.Horizontal ? (int)(176*scale) : Math.Clamp(box.Height,(int)(120*scale),(int)(470*scale));
            using var mini = session.Thumbnail(maxW,maxH);
            int pad = (int)Math.Ceiling(4*scale);
            size = new PixelSize(Math.Max(24,mini.Width+pad),Math.Max(24,mini.Height+pad));
            view.Refresh(mini,session,aligned);
            Reposition();
        }
        catch (Exception) { enabled = false; preview?.Hide(); SetDock(false); }
    }

    internal void Suspend()
    {
        suspended=true;
        preview?.Hide();
        SetDock(false);
    }
    internal void Resume()
    {
        if (!suspended) return;
        suspended=false;
        if (view.Ready) Reposition();
    }
    public void Dispose()
    {
        if (ended) return;
        ended = true;
        toolbar.PositionChanged -= Moved;
        ClearShades();
        preview?.Close();
        if (anchored != null)
        {
            anchored.IsVisible=false;
            anchored.Child=null;
            portalDock!.Children.Remove(anchored);
        }
        view.Dispose();
    }

    private sealed class ThumbnailView : Control, IDisposable
    {
        private Bitmap? image;
        private bool horizontal, aligned;
        private double offset, span;
        internal bool Ready => image != null;
        internal void Refresh(SkiaSharp.SKBitmap pixels, ScrollSession session, bool matched)
        {
            horizontal = session.Horizontal;
            aligned = matched;
            offset = (double)session.Position / session.Length;
            span = (double)session.Span / session.Length;
            var next = new Bitmap(PixelFormat.Bgra8888,AlphaFormat.Premul,pixels.GetPixels(),
                new PixelSize(pixels.Width,pixels.Height),new Vector(96,96),pixels.RowBytes);
            image?.Dispose();
            image = next;
            InvalidateVisual();
        }
        public override void Render(DrawingContext context)
        {
            if (image == null || Bounds.Width <= 4 || Bounds.Height <= 4) return;
            var area = new Rect(2,2,Bounds.Width-4,Bounds.Height-4);
            context.DrawImage(image,area);
            context.DrawRectangle(null,new Pen(Brushes.DodgerBlue,2),area.Inflate(1));
            if (!aligned) return;
            var current = horizontal ? new Rect(2+area.Width*offset,2,area.Width*span,area.Height) :
                new Rect(2,2+area.Height*offset,area.Width,area.Height*span);
            context.DrawRectangle(null,new Pen(Brush.Parse("#41D57F"),2),current);
        }
        public void Dispose() { image?.Dispose(); image = null; }
    }
}
