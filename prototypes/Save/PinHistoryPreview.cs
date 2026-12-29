using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Presenters;
using Avalonia.Styling;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial record LegacyReview
{
    // Use the same composited view as history export, including the side-by-side
    // comparison when there is a retake. Never show unredacted layer originals.
    internal async Task<(Bitmap Image, PixelSize Size)> HistoryImage(int width, int height, CancellationToken token)
    {
        var png = await Sheet(token);
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var input = new MemoryStream(png, writable: false);
            using var codec = SKCodec.Create(new MemoryStream(png, writable:false))
                ?? throw new IOException("历史图片无法解码。");
            var size = new PixelSize(codec.Info.Width, codec.Info.Height);
            double ratio = Math.Min((double)width / size.Width,(double)height / size.Height);
            return (ratio >= 1 ? new Bitmap(input) :
                Bitmap.DecodeToWidth(input, Math.Max(1,(int)Math.Round(size.Width * ratio))), size);
        }, token);
    }
}

internal sealed class PinHistoryPreview : IDisposable
{
    private readonly SemaphoreSlim reads = new(1);
    private readonly CancellationTokenSource stop = new();
    private CancellationTokenSource? pending;
    private readonly Image view = new() { Name = "preview", Stretch = Stretch.Uniform };
    private readonly TextBlock detail;
    private Bitmap? current;

    internal PinHistoryPreview(ListBox list, TextBlock detail)
    {
        this.detail = detail;
        // HistoryWindow.DrawRow uses a 56px row with an inset selection,
        // independent of the platform's default ListBoxItem padding.
        var template = new FuncControlTemplate<ListBoxItem>((box, _) =>
        {
            var fill = new Border { CornerRadius = new(9), Margin = new Thickness(3,2) };
            fill.Bind(Border.BackgroundProperty,fill.GetResourceObservable("FlyPinHistorySelection"));
            fill.Bind(Visual.IsVisibleProperty,box.GetObservable(ListBoxItem.IsSelectedProperty));
            var content = new ContentPresenter { Name = "PART_ContentPresenter",
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
                // Suppress the default selected/hover rectangle painted on
                // PART_ContentPresenter over the rounded history selection.
                Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0), Margin = new Thickness(9,0,7,0) };
            content.Bind(ContentPresenter.ContentProperty,box.GetObservable(ContentControl.ContentProperty));
            content.Bind(ContentPresenter.ContentTemplateProperty,box.GetObservable(ContentControl.ContentTemplateProperty));
            var surface = new Grid { Children = { fill,content } };
            surface.Bind(Grid.BackgroundProperty,surface.GetResourceObservable("FlyPinPanel"));
            return surface;
        });
        list.Styles.Add(new Style(x=>x.OfType<ListBoxItem>()) { Setters =
        {
            new Setter(ListBoxItem.TemplateProperty,template),
            new Setter(Layoutable.HeightProperty,56d),
            new Setter(Layoutable.MarginProperty,new Thickness(0)),
            new Setter(ListBoxItem.PaddingProperty,new Thickness(0))
        }});
        list.Styles.Add(new Style(x=>x.OfType<ListBoxItem>().Class(":selected").Descendant()
            .OfType<TextBlock>().Class("recordTitle")) { Setters =
        {
            new Setter(TextBlock.ForegroundProperty,new DynamicResourceExtension("FlyPinMint"))
        }});
        // During filtering and virtualization Avalonia clears the existing
        // container before assigning its next data item.
        list.ItemTemplate = new FuncDataTemplate<LegacyReview>((item,_) => item == null ? null : Row(item));
    }

    internal Control View => view;

    private Control Row(LegacyReview item)
    {
        string stamp = item.Captured == default ? "" : item.Captured.ToString("yyyy-MM-dd  HH:mm:ss");
        bool named = Path.GetFileName(item.Path).Contains("--") && item.Label != "自动截图";
        var label = new TextBlock { Text = named || stamp == "" ? item.Label : stamp[12..],
            TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "recordTitle" } };
        var date = new TextBlock { Text = named || stamp == "" ? stamp : stamp[..10], FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis };
        date.Bind(TextBlock.ForegroundProperty,date.GetResourceObservable("FlyPinMuted"));
        var lines = new StackPanel { Children = { label,date }, VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        Grid.SetColumn(lines,1);
        var thumb = new Image { Width = 60, Height = 42, Stretch = Stretch.Uniform };
        var row = new Grid { ColumnDefinitions = new("60,*"), ColumnSpacing = 9, Height = 48, Children = { thumb, lines } };
        ToolTip.SetTip(row, item.ToString());
        CancellationTokenSource? request = null;
        Bitmap? image = null;
        row.AttachedToVisualTree += async (_,_) =>
        {
            if (stop.IsCancellationRequested || request != null) return;
            using var load = request = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            try
            {
                // List virtualization controls the lifetime of each thumbnail.
                // Avoid decoding an entire folder when the user scrolls quickly.
                await Task.Delay(65, load.Token);
                await reads.WaitAsync(load.Token);
                try
                {
                    var (next,_) = await item.HistoryImage(120,84,load.Token);
                    if (load.IsCancellationRequested) next.Dispose();
                    else thumb.Source = image = next;
                }
                finally { reads.Release(); }
            }
            catch (OperationCanceledException) when (load.IsCancellationRequested) { }
            catch (Exception error) { if (!load.IsCancellationRequested) ToolTip.SetTip(row, error.Message); }
            finally { if (request == load) request = null; }
        };
        row.DetachedFromVisualTree += (_,_) =>
        {
            request?.Cancel();
            request = null;
            thumb.Source = null;
            image?.Dispose();
            image = null;
        };
        return row;
    }

#if CLASSIC_NATIVE
    internal static Task? PreviewGate;
#endif

    internal async void Select(LegacyReview? item, Action? onFailure = null)
    {
        pending?.Cancel();
        view.Source = null;
        current?.Dispose();
        current = null;
        if (item == null || stop.IsCancellationRequested) return;
        using var load = pending = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        const string previewStatus = "正在读取预览…";
        detail.Text = previewStatus;
        try
        {
#if CLASSIC_NATIVE
            if (PreviewGate is { } gate) await gate.WaitAsync(load.Token);
#endif
            await reads.WaitAsync(load.Token);
            try
            {
                var (next, size) = await item.HistoryImage(1920,1200,load.Token);
                if (load.IsCancellationRequested) { next.Dispose(); return; }
                view.Source = current = next;
                // Reload starts the next preview before a move/restore reports
                // its result. Keep a newer action message until the next selection.
                if (detail.Text == previewStatus)
                    detail.Text = $"{item.Captured:yyyy-MM-dd  HH:mm:ss}　·　{size.Width} × {size.Height} px";
            }
            finally { reads.Release(); }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!load.IsCancellationRequested)
            {
                onFailure?.Invoke();
                if (detail.Text == previewStatus)
                    detail.Text = "无法预览。" + error.Message;
            }
        }
        finally { if (pending == load) pending = null; }
    }

    public void Dispose()
    {
        stop.Cancel();
        view.Source = null;
        current?.Dispose();
        current = null;
        stop.Dispose();
    }
}
