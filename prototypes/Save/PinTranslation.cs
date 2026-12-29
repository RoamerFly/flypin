using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal string? Translation { get; init; }

    internal void EnableTranslationCopy()
    {
        if (Translation is not { Length: > 0 } value) return;
        Name = "translationPin";
        if (Content is Border { ContextMenu: { } menu })
        {
            var commands = menu.Items.OfType<Control>().ToList();
            var shortcut = new KeyGesture(Key.C, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            var image = commands.OfType<MenuItem>().FirstOrDefault(item => item.Header as string == "复制当前图像");
            if (image != null) image.InputGesture = null;
            var copy = new MenuItem { Header = "复制译文", InputGesture = shortcut };
            copy.Click += (_, _) => CopyText(value);
            commands.Insert(0, copy);
            menu.ItemsSource = commands.ToArray();
        }
    }
}

public partial class SaveWindow
{
    internal void PinTranslation(byte[] png, string? text = null)
    {
        using var stream = new MemoryStream(png, writable: false);
        var pin = new PinWindow(new Bitmap(stream), Report) { Translation = text };
        pin.EnableTranslationCopy();
        AddPin(pin);
    }

    private static PixelPoint TranslationPosition(PixelRect selection, PixelRect work, int width, int height) =>
        new(Math.Max(work.X, Math.Min(selection.X, work.Right - width)),
            Math.Max(work.Y, Math.Min(selection.Y, work.Bottom - height)));

    internal async Task<bool> ConfigureTranslation(Window owner)
    {
        var settings = new ClassicPreferences { Icon = Icon, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var pages = new PreferenceEditor(this, settings);
        pages.Open("视觉识别");
        return await ShowSettingsDialog(settings, owner);
    }

    internal async Task TranslatePin(PinWindow pin, byte[] png, ArchiveTicket? ticket, int? language)
    {
        using var pixels = SKBitmap.Decode(png) ?? throw new IOException("无法读取贴图快照。");
        var rect = new PixelRect(pin.Position, PixelSize.FromSize(pin.Bounds.Size, MacPointer.DesktopScale(pin.RenderScaling)));
        await TranslateSelection(pixels, ticket, rect, pin, language);
    }

    private Func<bool> translationFullscreen = ForegroundFullscreen.IsActive;

    private async Task TranslateSelection(SKBitmap image, ArchiveTicket? ticket, PixelRect selection,
        Window? owner = null, int? language = null)
    {
        var service = await LanguageService.ForRequest();
        if (closed || owner is { IsVisible:false }) return;
        if (!service.Ready)
        {
            if (!await ConfigureTranslation(owner ?? this) || closed) return;
            service = LanguageService.Current;
            if (!service.Ready) { Report("请在「视觉识别」中完成截图翻译配置。"); return; }
        }
        if (language.HasValue) service = service with { Language = language.Value };
        var screen = Screens.ScreenFromPoint(selection.Position) ?? Screens.Primary ?? Screens.All.First();
        var work = screen.WorkingArea;
        double scale = MacPointer.DesktopScale(screen.Scaling);
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var stop = new Button { Content = "×", Width = 38, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(stop, "取消翻译");
        var progress = new Window
        {
            Title = "截图翻译", WindowDecorations = WindowDecorations.None, Topmost = true, ShowInTaskbar = false,
            ShowActivated = !translationFullscreen(), CanResize = false, Width = 180, Height = 38,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = TranslationPosition(selection, work, (int)(180 * scale), (int)(38 * scale)),
            Content = new Grid { ColumnDefinitions = new("*,Auto"), Children =
            {
                new TextBlock { Text = "正在翻译…", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                stop
            } }
        };
        Grid.SetColumn(stop, 1);
        DesktopTheme.StyleDialog(progress);
        stop.Click += (_, _) => progress.Close();
        progress.KeyDown += (_, e) => { if (e.Key == Key.Escape) progress.Close(); };
        bool dismissed = false;
        progress.Closed += (_, _) => { dismissed = true; request.Cancel(); };
        if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(progress);
        progress.Show();
        try
        {
            string text = await service.Translate(image, request.Token);
            if (closed || request.IsCancellationRequested || !progress.IsVisible) return;
            var card = TranslationCard(text, selection, work);
            var pin = new PinWindow(card, Report) { Translation = text, ShowActivated = progress.ShowActivated };
            pin.EnableTranslationCopy();
            double fit = Math.Min(1, Math.Min((double)work.Width / card.PixelSize.Width, (double)work.Height / card.PixelSize.Height));
            int w = Math.Max(1, (int)(card.PixelSize.Width * fit)), h = Math.Max(1, (int)(card.PixelSize.Height * fit));
            pin.PrepareSelection(new PixelRect(TranslationPosition(selection, work, w, h), new PixelSize(w, h)), []);
            progress.Hide();
            AddPin(pin);
            ticket?.Save(ArchiveTrigger.Translate, image);
            Report($"译文已置顶。按 {DesktopKeys.Label}+C 复制译文，Esc 关闭。");
        }
        catch (OperationCanceledException) { if (!closed && progress.IsVisible) Report("翻译请求超时。"); }
        catch (Exception e)
        {
            if (!closed) Report(e is IOException or InvalidDataException or ArgumentException ? e.Message : "截图翻译失败，请检查翻译服务。");
        }
        finally { if (!dismissed) progress.Close(); }
    }

    private Bitmap TranslationCard(string text, PixelRect area, PixelRect work)
    {
        int width = Math.Min(work.Width, Math.Max(160, area.Width)), pad = Math.Min(width / 12, 20);
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var label = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush.Parse(dark ? "#EFFAF2" : "#152F2A")
        };
        int height = 0;
        for (int size = 19; size >= 14; size--)
        {
            label.FontSize = size;
            label.Measure(new Size(width - 2 * pad, double.PositiveInfinity));
            height = Math.Max(area.Height, checked((int)Math.Ceiling(label.DesiredSize.Height)) + 20);
            if (height <= area.Height) break;
        }
        if (height > 32000 || (long)width * height > 32000000)
            throw new IOException("译文过长，请分段截图。");
        var card = new Border { Child = label, Width = width, Height = height, Padding = new Thickness(pad, 0),
            Background = Brush.Parse(dark ? "#123436" : "#FFFFFF") };
        var sizeInPixels = new PixelSize(width, height);
        card.Measure(new Size(width, height));
        card.Arrange(new Rect(0, 0, width, height));
        using var rendered = new RenderTargetBitmap(sizeInPixels, new Vector(96, 96));
        rendered.Render(card);
        using var stream = new MemoryStream();
        rendered.Save(stream, new PngBitmapEncoderOptions());
        stream.Position = 0;
        return new Bitmap(stream);
    }
}
