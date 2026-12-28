#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using System.Net;
using System.Text;
using System.Text.Json;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

internal static class TextFixtures
{
    internal static void AssertText(bool ok, string label) => ClassicDesktopCheck.Check(ok, label);
    internal static void Press(Button button)
    {
        if (!button.IsEnabled) throw new IOException("Disabled: " + button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal static async Task UntilText(Func<bool> ready, string state)
    {
        for (int i = 0; i < 240; i++) { if (ready()) return; await Task.Delay(12); }
        throw new TimeoutException(state);
    }

    internal sealed class Board
    {
        internal string Value = "";
        internal bool Replace;
        internal int WriteBusy, ReadBusy, Sets, Gets;
        internal OcrTextTransfer Adapter => new(text => {
            Sets++;
            if (WriteBusy-- > 0) throw new IOException("mock locked");
            Value = text;
            return Task.CompletedTask;
        }, () => {
            Gets++;
            if (ReadBusy-- > 0) throw new InvalidOperationException("mock delayed read");
            return Task.FromResult<string?>(Replace ? "changed" : Value.ReplaceLineEndings("\n"));
        });
    }

    internal sealed class Provider : HttpMessageHandler
    {
        internal readonly List<string> Targets = [];
        internal string Mode = "normal";
        internal volatile bool Blocked, Cancelled;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            string body = await request.Content!.ReadAsStringAsync(stop);
            if (request.RequestUri?.Host == "mock.invalid")
            {
                using var doc = JsonDocument.Parse(body);
                string? prompt = doc.RootElement.GetProperty("messages")[0].GetProperty("content")[0].GetProperty("text").GetString();
                Targets.Add(prompt ?? "");
                string answer = JsonSerializer.Serialize(new {
                    choices = new[] { new { message = new { content = "  First line.\nSecond line.  " }, finish_reason = "stop" } }
                });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
            }
            string language = body.Split('&').Single(pair => pair.StartsWith("to=",StringComparison.Ordinal))[3..];
            Targets.Add(language);
            if (Mode == "hold")
            {
                Blocked = true;
                try { await Task.Delay(Timeout.Infinite, stop); }
                finally { Cancelled = true; }
            }
            var json = JsonSerializer.Serialize(new
            {
                errorCode = Mode == "error" ? "401" : "0",
                orientation = Mode == "rotated" ? "Right" : "Up",
                textAngle = Mode == "tilted" ? "4.5" : "0",
                resRegions = new[] {
                    new { tranContent = "Alpha " + language, boundingBox = Mode == "absent" ? (string?)"" : "8,8,118,48" },
                    new { tranContent = "Beta", boundingBox = Mode == "absent" ? null : "177,12,116,47" }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    internal sealed class Voice
    {
        internal int? Language;
        internal string Sample = "";
        internal int Stops;
        internal bool Fail;
        internal async Task Speak(string sample, int? language, CancellationToken stop)
        {
            Sample = sample;
            Language = language;
            if (Fail) throw new IOException("模拟缺少目标语音");
            try { await Task.Delay(Timeout.Infinite, stop); }
            finally { Stops++; }
        }
    }
}

public partial class SaveWindow
{
    internal async Task VerifyTextDelivery(string output)
    {
        if (Path.GetFullPath(Portable.Data) != Path.GetFullPath(Path.Combine(output, "env", "data")) ||
            tray != null || registered.Count != 0) throw new IOException("Non-isolated test");
        string part = Environment.GetEnvironmentVariable("FLYPIN_TEXT_PART") ?? "all";
        if (part is not ("all" or "ocr" or "direct" or "voice" or "overlay" or "audio" or "audio-change" or "pins" or "cancel" or "edge"))
            throw new ArgumentException(part);
        Show();
        await Task.Delay(80);
        using var image = new SKBitmap(320, 120, SKColorType.Bgra8888, SKAlphaType.Premul);
        image.Erase(new SKColor(50, 90, 120));
        image.SetPixel(11, 11, SKColors.Red);
        image.SetPixel(180, 13, SKColors.Red);
        if (part is "all" or "ocr")
        {
            AssertText(ShouldPreviewSelectionText, "F07-04 fresh profile uses review");
            var board = new Board();
            var review = new OcrWindow(SKImage.FromBitmap(image), 0, true, "字符\r\n读写") { TextTransfer = board.Adapter };
            review.Show(this);
            try { await review.ExerciseCopy(board); }
            finally { review.Close(); }
        }
        if (part is "all" or "direct") await CheckDirectCopy(image);
        if (part is "all" or "voice") CheckVoiceChoice();
        var handler = new Provider();
        using var fake = new HttpClient(handler);
        var previous = LanguageService.Current;
        LanguageService.Current = new LanguageService(false, 3, "offline", "mock") { Transport = fake };
        try
        {
            if (part is "all" or "overlay" or "audio" or "audio-change")
            {
                var voice = new Voice();
                var window = new LanguageWindow("", () => image.Copy(), this, null, LanguageTask.Overlay)
                    { Speaker = voice.Speak };
                window.Show(this);
                try
                {
                    if (part is "all" or "overlay") await window.CheckOverlay(output, image, handler);
                    if (part != "overlay") await window.CheckSpeech(voice, handler, part != "audio-change");
                }
                finally { if (window.IsVisible) window.Close(); }
            }
            if (part is "all" or "pins" or "cancel") await CheckTranslationPins(image, handler, part);
            if (part is "all" or "edge")
            {
                image.SetPixel(7, 32, new SKColor(10, 20, 30));
                image.SetPixel(126, 32, new SKColor(30, 60, 90));
                image.SetPixel(67, 7, new SKColor(50, 100, 150));
                image.SetPixel(67, 56, new SKColor(110, 160, 210));
                image.SetPixel(176, 35, SKColors.Transparent);
                image.SetPixel(293, 35, SKColors.Transparent);
                image.SetPixel(235, 11, new SKColor(10, 20, 30, 128));
                image.SetPixel(235, 59, SKColors.Transparent);
                var window = new LanguageWindow("", () => image.Copy(), this, null, LanguageTask.Overlay);
                window.Show(this);
                try { await window.CheckClassicService(output, image, handler, fake); }
                finally { window.Close(); }
            }
        }
        finally
        {
            LanguageService.Current = previous;
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        }
    }

    private async Task CheckDirectCopy(SKBitmap image)
    {
        OcrCopyPreference.Write(Portable.Data, true);
        int recognitions = 0;
        Task<string> Recognize(SKImage _, CancellationToken stop)
        {
            recognitions++;
            stop.ThrowIfCancellationRequested();
            return Task.FromResult("直接\r\n复制");
        }
        var board = new Board { ReadBusy = 1 };
        await DeliverSelectionText(image, null, board.Adapter, Recognize);
        AssertText(!ShouldPreviewSelectionText && board.Sets == 1 && board.Gets == 2 && recognitions == 1 &&
            !OwnedWindows.OfType<OcrWindow>().Any(), "F07-04 persisted opt-in skips review and normalizes line endings");
        board.Replace = true;
        await DeliverSelectionText(image, null, board.Adapter, Recognize);
        var recovered = OwnedWindows.OfType<OcrWindow>().Single();
        try
        {
            AssertText(recovered.Notice.Contains("已保留文字") && recovered.Result.ReplaceLineEndings("\n") == "直接\n复制" &&
                recognitions == 2 && board.Sets == 2, "F07-05 replaced direct copy preserves text without OCR or write replay");
            board.Replace = false;
            await recovered.CopyRecovered();
            AssertText(board.Sets == 3 && ShouldPreviewSelectionText, "F07-04 successful retry clears direct preference");
        }
        finally { recovered.Close(); }
        OcrCopyPreference.Write(Portable.Data, true);
        await DeliverSelectionText(image, null, board.Adapter, (source, token) => {
            OcrCopyPreference.Write(Portable.Data, false);
            return Recognize(source, token);
        });
        var changed = OwnedWindows.OfType<OcrWindow>().Single();
        AssertText(changed.Notice.Contains("已关闭") && board.Sets == 3 && !OcrCopyPreference.Read(Portable.Data),
            "F07-04 preference turned off during recognition prevents automatic delivery");
        changed.Close();
    }

    private static void CheckVoiceChoice()
    {
        string[] locales = ["zh-CN", "zh-TW", "en-US", "ja-JP", "ko-KR", "fr-FR", "de-DE", "es-ES", "ru-RU"];
        AssertText(Enumerable.Range(0, LanguageService.Names.Length).All(i => DesktopSpeech.Locale("混排 ABC", i) == locales[i]),
            "F08-08 all nine translation targets override script heuristics");
        AssertText(DesktopSpeech.WindowsVoice("zh-TW", ["804", "junk;404"]) == 1 &&
            DesktopSpeech.WindowsVoice("en-US", ["809", "411"]) == 0 &&
            DesktopSpeech.WindowsVoice("ja-JP", ["804", "411"]) == 1,
            "F08-08 SAPI exact and language-family fallback including multi-LCID tokens");
        bool missing = false;
        try { DesktopSpeech.WindowsVoice("ko-KR", ["409"]); }
        catch (IOException e) { missing = e.Message.Contains("安装"); }
        AssertText(missing, "F08-08 SAPI no matching voice refuses unrelated default");
        AssertText(DesktopSpeech.MacVoice("Other en_GB # msg\nTest Reader en_US # msg", "en-US") == "Test Reader" &&
            DesktopSpeech.EspeakVoice("ja-JP",true) == "ja" && DesktopSpeech.EspeakVoice("zh-TW",true) == "cmn" &&
            DesktopSpeech.EspeakVoice("zh-CN",false) == "zh", "F08-08 synthetic macOS voice list and espeak locale arguments");
    }
}

internal sealed partial class OcrWindow
{
    internal async Task ExerciseCopy(Board board)
    {
        editor.Text = "字改\r\n读写";
        await Task.Delay(80);
        editor.SelectionStart = 1;
        editor.SelectionEnd = 2;
        autoCopy.IsChecked = true;
        board.Replace = true;
        Press(copy);
        AssertText(editor.IsReadOnly && !copy.IsEnabled, "F07-05 verification holds editor against duplicate delivery");
        await UntilText(() => !copying, "failed copy");
        AssertText(!OcrCopyPreference.Read(Portable.Data) && Notice.Contains("已变化") && IsVisible &&
            !editor.IsReadOnly && copy.IsEnabled && board.Sets == 1, "F07-05 verification failure remains retryable, no false opt-in");
        board.Replace = false;
        board.WriteBusy = 1;
        board.ReadBusy = 1;
        editor.SelectionStart = 1;
        editor.SelectionEnd = 2;
        Press(copy);
        await UntilText(() => !copying, "retry");
        AssertText(board.Sets == 3 && board.Gets == 3 && board.Value == "改" && OcrCopyPreference.Read(Portable.Data),
            "F07-08 selected edit only, one busy write and read, preference stored on success");
        editor.SelectionStart = editor.SelectionEnd = 0;
        Press(copy);
        await UntilText(() => !copying, "copy all");
        AssertText(board.Value.ReplaceLineEndings("\n") == "字改\n读写" && board.Sets == 4,
            "F07-08 no selection copies the entire edited result");
    }

    internal async Task CopyRecovered()
    {
        autoCopy.IsChecked = false;
        Press(copy);
        await UntilText(() => !copying, "recovered copy");
    }
}

internal sealed partial class LanguageWindow
{
    private async Task ProcessSample(Provider provider, string modeName)
    {
        provider.Mode = modeName;
        Press(submit);
        await UntilText(() => active == null, "translated " + modeName);
    }

    internal async Task CheckOverlay(string output, SKBitmap source, Provider provider)
    {
        var before = source.Pixels;
        await Task.Delay(70);
        await ProcessSample(provider, "normal");
        var layers = this.GetVisualDescendants().OfType<ComboBox>().Single(c => c != language);
        var visible = this.GetVisualDescendants().OfType<Image>().Single(i => i.Source != null);
        AssertText(result.Text?.Contains("Alpha ja") == true && result.Text.Contains("Beta") &&
            overlay != null && layers.SelectedIndex == 1 && saveOverlay.IsEnabled && copy.IsEnabled &&
            ReferenceEquals(visible.Source, overlay.Translated), "F08-07 two-column response renders overlay and retains text");
        layers.SelectedIndex = 0;
        AssertText(!ReferenceEquals(visible.Source, overlay!.Translated) && before.SequenceEqual(source.Pixels),
            "F08-07 original view restored without mutating source pixels");
        layers.SelectedIndex = 1;
        string file = Path.Combine(output, "two-columns.png");
        await SaveTranslation(_ => Task.FromResult<string?>(file));
        using var png = SKBitmap.Decode(file);
        AssertText(png.Width == source.Width && png.Height == source.Height &&
            png.GetPixel(11,11) != source.GetPixel(11,11) && png.GetPixel(180,13) != source.GetPixel(180,13) &&
            png.GetPixel(155,24) == source.GetPixel(155,24), "F08-07 PNG original size, both translated regions, untouched inter-column gap");
        foreach (string problem in new[] { "rotated", "tilted", "absent" })
        {
            await ProcessSample(provider, problem);
            AssertText(overlay == null && !saveOverlay.IsEnabled && !layers.IsEnabled && layers.SelectedIndex == 0 &&
                copy.IsEnabled && result.Text?.Contains("Alpha ja") == true && feedback.Text?.Contains("位置") == true,
                "F08-07 " + problem + " keeps translation, disables stale overlay");
        }
        await ProcessSample(provider, "error");
        AssertText(!copy.IsEnabled && overlay == null && result.Text?.Contains("401") == true &&
            submit.Content as string == "开始翻译", "F08-07 service error cannot reuse prior text or overlay");
        provider.Mode = "hold";
        Press(submit);
        await UntilText(() => provider.Blocked, "HTTP hold");
        Press(submit);
        await UntilText(() => active == null, "request cancellation");
        AssertText(provider.Cancelled && !copy.IsEnabled && !saveOverlay.IsEnabled && result.Text?.Contains("已停止") == true,
            "F08-07 cancellation reaches simulated transport and clears stale output");
    }

    internal async Task CheckClassicService(string output, SKBitmap source, Provider provider, HttpClient fake)
    {
        await ProcessSample(provider, "normal");
        string file = Path.Combine(output, "four-edges.png");
        await SaveTranslation(_ => Task.FromResult<string?>(file));
        using var png = SKBitmap.Decode(file);
        AssertText(png.Width == source.Width && png.Height == source.Height &&
            png.GetPixel(8,8) == new SKColor(50,85,120) && png.GetPixel(11,11) != source.GetPixel(11,11) &&
            png.GetPixel(177,12) == SKColors.White && png.GetPixel(180,13) != source.GetPixel(180,13) &&
            png.GetPixel(155,24) == source.GetPixel(155,24), "F08-07 original four-edge mean or no opaque samples uses white, original size and gap preserved");
        bool light = false, dark = false;
        for (int y = 8; y < 56; y++)
            for (int x = 8; x < 126; x++)
            {
                light |= png.GetPixel(x,y).Red > 220;
                dark |= x < 124 && y < 55 && png.GetPixel(x+169,y+4).Red < 35;
            }
        AssertText(light && dark, "F08-07 HSL brightness selects light and dark ink for differently coloured columns");
        LanguageService.Current = new LanguageService(true, 3, Address: "https://mock.invalid/chat/completions", Model: "mock")
            { Transport = fake };
        await ProcessSample(provider, "normal");
        AssertText(result.Text?.ReplaceLineEndings("\n") == "First line.\nSecond line." &&
            provider.Targets[^1].Contains("只返回译文") && copy.IsEnabled && overlay == null &&
            !saveOverlay.IsEnabled && feedback.Text == "译文已就绪。",
            "F08-07 classic custom endpoint plain text retains paragraphs and clears previous overlay");
    }

    internal async Task CheckSpeech(Voice voice, Provider provider, bool initial)
    {
        await Task.Delay(60);
        language.SelectedIndex = 3;
        await ProcessSample(provider, "normal");
        var speak = this.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "朗读");
        language.SelectedIndex = 4;
        result.SelectionStart = 0;
        result.SelectionEnd = 5;
        if (initial)
        {
            Press(speak);
            AssertText(voice.Language == 3 && voice.Sample == "Alpha" && speak.Content as string == "停止朗读",
                "F08-08 read selection in the completed language, not a pending target");
            Press(speak);
            await UntilText(() => voice.Stops == 1 && speak.Content as string == "朗读", "stop speech");
            AssertText(voice.Stops == 1, "F08-08 stop cancels once and restores read button");
            voice.Fail = true;
            Press(speak);
            AssertText(feedback.Text?.Contains("缺少目标语音") == true && speak.Content as string == "朗读",
                "F08-08 unavailable voice message leaves reading retryable");
            voice.Fail = false;
        }
        int previous = voice.Stops;
        Press(speak);
        await ProcessSample(provider, "normal");
        await UntilText(() => voice.Stops == previous + 1 && speak.Content as string == "朗读", "cancel on retranslate");
        Press(speak);
        AssertText(voice.Language == 4 && voice.Sample.Contains("Alpha ko") && voice.Sample.Contains("Beta") &&
            result.SelectionStart == result.SelectionEnd, "F08-08 retranslation cancels voice, resets stale selection and reads new locale");
        Close();
        await UntilText(() => voice.Stops == previous + 2 && speak.Content as string == "朗读", "cancel on close");
        AssertText(!IsVisible && speak.Content as string == "朗读", "F08-08 close interrupts reading and releases voice state");
    }
}

public partial class SaveWindow
{
    private async Task CheckTranslationPins(SKBitmap image, Provider provider, string part)
    {
        translationFullscreen = () => false;
        pinSession = new PinSessionSettings(false, false);
        var region = new PixelRect(80, 90, image.Width, image.Height);
        PinSelection(image,region,[],null);
        var source = pins.Single();
        await Task.Delay(60);
        if (part != "cancel")
        {
            provider.Mode = "normal";
            int before = provider.Targets.Count;
            source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Q, KeyModifiers = KeyModifiers.Control });
            await UntilText(() => pins.Count == 2, "first translated pin");
            var translated = pins[^1];
            AssertText(provider.Targets[before] == "ja" && translated.Translation?.Contains("Alpha ja") == true &&
                translated.Topmost && source.IsVisible, "F08-03 actual Ctrl+Q uses default target and produces second pin");
            translated.VerifyDualCopy();
            var menu = ((Border)source.Content!).ContextMenu!.Items.OfType<MenuItem>().Single(i => i.Header as string == "翻译为");
            menu.Items.OfType<MenuItem>().ElementAt(4).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UntilText(() => pins.Count == 3, "temporary translation language");
            AssertText(provider.Targets[before+1] == "ko" && pins[^1].Translation?.Contains("Alpha ko") == true &&
                LanguageService.Current.Language == 3 && !File.Exists(Path.Combine(Portable.Data, LanguageService.ChoicesFile)),
                "F08-03 context language reaches provider once without changing default or storing settings");
            translated.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await UntilText(() => !translated.IsVisible, "translated pin escape");
            AssertText(source.IsVisible && pins.Count == 2, "F08-02 Escape closes only the focused translated pin");
        }
        if (part == "pins") return;
        provider.Mode = "hold";
        provider.Blocked = provider.Cancelled = false;
        int count = pins.Count;
        var pending = TranslatePin(source, source.Png(), null, null);
        await UntilText(() => provider.Blocked, "pin translation hold");
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
            throw new IOException("Expected isolated desktop");
        var progress = app.Windows.Single(w => w.Title == "截图翻译" && w.IsVisible);
        Press(progress.GetVisualDescendants().OfType<Button>().Single());
        await pending;
        AssertText(provider.Cancelled && !progress.IsVisible && pins.Count == count && source.IsVisible,
            "F08-03 cancelling translation progress interrupts request without a new pin");
    }
}

internal sealed partial class PinWindow
{
    internal void VerifyDualCopy()
    {
        var texts = new List<string>();
        var images = new List<byte[]>();
        textCopyFixture = texts.Add;
        photo = photo with { Copy = (_, png) => { images.Add(png); return Task.CompletedTask; } };
        RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.C, KeyModifiers = KeyModifiers.Control });
        AssertText(texts.Count == 1 && texts[0] == Translation && images.Count == 0,
            "F08-02 Ctrl+C publishes text only through the in-memory destination");
        var menu = ((Border)Content!).ContextMenu!.Items.OfType<MenuItem>().ToArray();
        var imageCopy = menu.Single(i => i.Header as string == "复制当前图像");
        var textCopy = menu.Single(i => i.Header as string == "复制译文");
        imageCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        AssertText(images.Count == 1 && images[0].SequenceEqual(Png()) && texts.Count == 1 &&
            imageCopy.InputGesture == null && textCopy.InputGesture?.Key == Key.C,
            "F08-02 right-click image emits PNG only; translated text owns shortcut label");
        textCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        AssertText(texts.Count == 2 && texts[1] == Translation && images.Count == 1, "F08-02 context copy translation is text only");
    }
}
#endif
