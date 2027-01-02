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
    Grid? portalDock = null, PixelRect region = default, PixelSize desktop = default, Button? previewButton = null,
    PixelRect? maskSelection = null, ScrollToolbar.Output[]? outputs = null) : IDisposable
{
    private readonly List<Window> shades = [];
    private readonly ThumbnailView view = new();
    private Window? preview;
    private Border? anchored;
    private double stripHeight;
    private double DockHeight(double thumbnailHeight) => stripHeight + 8 + thumbnailHeight;
    private void SetDock(bool visible)
    {
        if (anchored == null) return;
        anchored.IsVisible=visible;
        toolbar.Height=visible ? DockHeight(view.Height) : stripHeight;
    }
    private bool enabled = true, expanded, suspended;
    private bool ended;
    private PixelSize size;
    private PixelRect work;

    internal static Button Icon(string id,string name,string tip,RegionAction glyph,bool primary = false) =>
        Icon(id,name,tip,() => RegionPicker.CenterGlyph(glyph,Brushes.Transparent),primary);

    internal static Button Icon(string id,string name,string tip,string path) =>
        Icon(id,name,tip,() => new Shape { Data = StreamGeometry.Parse(path), Width = 22, Height = 22,
            StrokeThickness = 1.5, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round },false);

    private static Button Icon(string id,string name,string tip,Func<Shape> glyph,bool primary)
    {
        var button = new Button { Name = id, Content = name, Width = 36, Height = 34, MinWidth = 0, MinHeight = 0,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new(0), CornerRadius = new(9), Padding = new(0) };
        bool Dark() => button.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        bool Selected() => primary || button.Classes.Contains("preview-open");
        void Paint()
        {
            button.Background = RegionPicker.IconTint(Dark(),Selected(),0);
            button.Foreground = Brush.Parse(!button.IsEffectivelyEnabled ? Dark() ? "#9DB9B2" : "#506B62" :
                Selected() ? Dark() ? "#7CEEC0" : "#14684F" : Dark() ? "#EFFAF2" : "#152F2A");
        }
        RegionPicker.StyleCenterGlyph(button,Dark);
        button.ActualThemeVariantChanged += (_,_) => Paint();
        button.PropertyChanged += (_,e) => { if (e.Property == Button.IsEffectivelyEnabledProperty) Paint(); };
        button.Classes.CollectionChanged += (_,_) => Paint();
        Paint();
        button.ContentTemplate = new FuncDataTemplate<string>((_,_) =>
        {
            var icon = glyph();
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
        work = outputs==null ? (toolbar.Screens.ScreenFromPoint(box.Position)?.WorkingArea ?? screen).Intersect(screen)
            : ScrollToolbar.Home(outputs,box).Work;
        if (work.Width <= 0 || work.Height <= 0) work = screen;
        void Shade(int x,int y,int width,int height,double dpi)
        {
            if (width < 2 || height < 2) return;
            var panel = Passive("长截图选区外遮罩",new PixelRect(x,y,width,height),dpi);
            shades.Add(panel);
            panel.Background = Brush.Parse("#081317");
            panel.Opacity = .47;
            if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(panel,picker:true);
            panel.Show();
            PinInput.SetPassThrough(panel,true);
            var actual = new PixelRect(panel.Position,PixelSize.FromSize(panel.ClientSize,MacPointer.DesktopScale(panel.RenderScaling)));
            if (actual.Intersects(box)) throw new IOException("遮罩与选区重叠。");
        }
        void ShadeOutput(PixelRect bounds,double dpi)
        {
            var selection=bounds.Intersect(box);
            if (selection.Width==0 || selection.Height==0) return;
            Shade(bounds.X,bounds.Y,bounds.Width,selection.Y-bounds.Y,dpi);
            Shade(bounds.X,selection.Bottom,bounds.Width,bounds.Bottom-selection.Bottom,dpi);
            Shade(bounds.X,selection.Y,selection.X-bounds.X,selection.Height,dpi);
            Shade(selection.Right,selection.Y,bounds.Right-selection.Right,selection.Height,dpi);
        }
        try
        {
            if (outputs==null) ShadeOutput(screen,scale);
            else foreach (var output in outputs) ShadeOutput(output.Bounds,output.Scale);
        }
        catch (Exception) { ClearShades(); } // Keep the unmodified capture area available.
        toolbar.PositionChanged += Moved;
    }

    private void ClearShades()
    {
        foreach (var panel in shades) panel.Close();
        shades.Clear();
    }

    private PixelRect ToolbarBounds => new(toolbar.Position,PixelSize.FromSize(new Size(toolbar.Width,toolbar.Height),
        MacPointer.DesktopScale(toolbar.RenderScaling)));
    internal bool OverlapsSelection => target is { } box && ToolbarBounds.Intersects(box);
    internal bool CanShowLive => !ended && (target.HasValue || anchored != null);
    internal bool PreviewOverlapsSelection => target is { } box && preview is { IsVisible:true } &&
        new PixelRect(preview.Position,PixelSize.FromSize(preview.ClientSize,MacPointer.DesktopScale(preview.RenderScaling))).Intersects(box);
    // Even a brief drag across the document can spoil an asynchronous read.
    // Reject that frame even when the toolbar has already moved clear again.
    internal int CoverageVersion { get; private set; }
    private void Moved(object? sender,PixelPointEventArgs args)
    {
        if (toolbar.IsVisible && OverlapsSelection) ++CoverageVersion;
        Reposition();
    }

    private bool Reposition()
    {
        bool visible = PositionPreview();
        if (!suspended) previewButton?.Classes.Set("preview-open",visible);
        return visible;
    }

    private bool FitsMaskedDock(PixelRect selection)
    {
        // Mutter places the whole surface, including transparent space beside
        // the thumbnail. The mask only accepts 1:1 monitor coordinates.
        var available = toolbar.Screens.All.FirstOrDefault(s => s.Bounds == screen)?.WorkingArea.Intersect(screen) ?? screen;
        if (available.Width <= 0 || available.Height <= 0) available = screen;
        int width = (int)Math.Ceiling(toolbar.Width);
        int height = (int)Math.Ceiling(DockHeight(size.Height));
        return width <= available.Width && height <= available.Height &&
            (selection.X - available.X >= width || available.Right - selection.Right >= width ||
             selection.Y - available.Y >= height || available.Bottom - selection.Bottom >= height);
    }

    private bool PositionPreview()
    {
        if (ended || suspended || !enabled || size.Width <= 0 || size.Height <= 0) return false;
        if (anchored != null)
        {
            // Recheck as the stitch grows. Returning false on a manual toggle
            // opens the full preview while acquisition is paused.
            if (maskSelection is { } selection && !FitsMaskedDock(selection))
            {
                SetDock(false);
                return false;
            }
            // Window-only sharing can still show an explicit preview even
            // when the document nearly fills the shared image.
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
        const int gap = ScrollToolbar.CaptureGap;
        int w = size.Width, h = size.Height;
        bool Show(PixelRect bounds,bool allowOverlap,double dpi)
        {
            if (preview == null)
            {
                preview = Passive("长图预览",bounds,dpi);
                if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(preview,picker:true);
                preview.Content = view;
                preview.Bind(Window.BackgroundProperty,preview.GetResourceObservable("FlyPinNight"));
            }
            preview.Position = bounds.Position;
            preview.Width = w / dpi;
            preview.Height = h / dpi;
            if (!preview.IsVisible)
            {
                preview.Show();
                PinInput.SetPassThrough(preview,true);
            }
            if (allowOverlap || !PreviewOverlapsSelection) return true;
            preview.Hide();
            return false;
        }
        PixelRect Fit(PixelRect area,int x,int y) => new(Math.Clamp(x,area.X,area.Right-w),
            Math.Clamp(y,area.Y,area.Bottom-h),w,h);
        bool Dock(PixelRect area,double dpi)
        {
            if (area.Width < w || area.Height < h) return false;
            PixelPoint[] candidates = [new(box.Right+gap,box.Bottom-h),new(box.X-w-gap,box.Bottom-h),
                new(box.Right-w,box.Bottom+gap),new(box.Right-w,box.Y-h-gap),
                new(area.X+gap,area.Y+gap),new(area.Right-w-gap,area.Y+gap),
                new(area.X+gap,area.Bottom-h-gap),new(area.Right-w-gap,area.Bottom-h-gap)];
            foreach (var point in candidates)
            {
                var bounds = Fit(area,point.X,point.Y);
                if (!bounds.Intersects(ToolbarBounds) && !bounds.Intersects(box) && Show(bounds,false,dpi))
                    return true;
            }
            return false;
        }
        if (Dock(work,scale)) return true;
        // LongCaptureLayout.Preview checks all connected monitors before
        // offering an overlapping preview on an explicit user request.
        if (outputs!=null)
        {
            foreach (var output in outputs)
                if (output.Bounds!=screen && Dock(output.Work,output.Scale)) return true;
        }
        else foreach (var other in toolbar.Screens.All)
            if (!other.Bounds.Intersects(screen) && Dock(other.WorkingArea,MacPointer.DesktopScale(other.Scaling))) return true;
        if (expanded && work.Width >= w && work.Height >= h)
        {
            PixelRect[] corners = [Fit(work,work.Right-w-gap,work.Y+gap),Fit(work,work.X+gap,work.Y+gap),
                Fit(work,work.Right-w-gap,work.Bottom-h-gap),Fit(work,work.X+gap,work.Bottom-h-gap)];
            var corner = corners.MinBy(bounds => {
                var overlap = bounds.Intersect(ToolbarBounds);
                return (long)overlap.Width*overlap.Height;
            });
            return Show(corner,true,scale);
        }
        preview?.Hide();
        return false;
    }

    internal bool Toggle(ScrollSession session,bool aligned)
    {
        if (!CanShowLive) return false;
        if (anchored?.IsVisible==true || preview?.IsVisible==true)
        {
            enabled=false;
            SetDock(false);
            preview?.Hide();
            previewButton?.Classes.Set("preview-open",false);
            return true;
        }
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
            int pad = (int)Math.Ceiling(4*scale);
            int maxW = (int)((session.Horizontal ? 336 : 196)*scale);
            int maxH = session.Horizontal ? (int)(172*scale)
                : Math.Max((int)(120*scale),box.Bottom-work.Y-
                    (anchored == null ? ScrollToolbar.CaptureGap : (int)Math.Ceiling(10*scale)));
            if (anchored != null)
            {
                // An attached preview must leave room for its own controls.
                maxW = Math.Min(maxW,(int)(toolbar.Width*scale)-pad);
                maxH = Math.Min(maxH,Math.Min((int)(470*scale),screen.Height-(int)((stripHeight+8)*scale)-pad));
            }
            else
            {
                maxW = Math.Min(maxW,work.Width-pad);
                maxH = Math.Min(maxH,work.Height-pad);
            }
            using var mini = session.Thumbnail(Math.Max(1,maxW),Math.Max(1,maxH));
            size = new PixelSize(Math.Max(24,mini.Width+pad),Math.Max(24,mini.Height+pad));
            view.Refresh(mini,session,aligned);
            Reposition();
        }
        catch (Exception) { enabled = false; preview?.Hide(); SetDock(false); previewButton?.Classes.Set("preview-open",false); }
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
        previewButton?.Classes.Set("preview-open",false);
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
            // The panel has a minimum hit-independent extent. A very long
            // image can be only one pixel wide; preserve its aspect ratio.
            var extent = image.PixelSize;
            double fit = Math.Min((Bounds.Width-4)/extent.Width,(Bounds.Height-4)/extent.Height);
            double width = extent.Width*fit, height = extent.Height*fit;
            var area = new Rect((Bounds.Width-width)/2,2,width,height);
            context.DrawImage(image,area);
            context.DrawRectangle(null,new Pen(Brushes.DodgerBlue,2),area.Inflate(1));
            if (!aligned) return;
            var current = horizontal ? new Rect(area.X+area.Width*offset,area.Y,area.Width*span,area.Height) :
                new Rect(area.X,area.Y+area.Height*offset,area.Width,area.Height*span);
            context.DrawRectangle(null,new Pen(Brush.Parse("#41D57F"),2),current);
        }
        public void Dispose() { image?.Dispose(); image = null; }
    }
}
