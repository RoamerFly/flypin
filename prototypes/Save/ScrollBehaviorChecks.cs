using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class ModelWheel : IScrollWheel
    {
        internal readonly List<(bool Across,int Direction)> Calls = [];
        public void Step(bool horizontal,int direction) => Calls.Add((horizontal,direction));
        public void Dispose() { }
    }

    // Only caller-supplied frames, window identities, wheels and cursors. No
    // desktop grabs, real input, browser, clipboard writes or external output.
    private async Task CheckScrollBehavior(string output)
    {
        if (Portable.Data != Path.Combine(Path.GetFullPath(output),"env","data") ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Isolated long capture check required");
        using var report = new StreamWriter(Path.Combine(output,"scroll-behavior.txt")) { AutoFlush=true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token = timeout.Token;
        void Check(bool pass,string label)
        {
            report.WriteLine((pass ? "PASS " : "FAIL ")+label);
            if (!pass) throw new IOException(label);
        }
        static bool Refused(int width,int length)
        {
            try { ScrollSession.CheckSize(width,length); return false; }
            catch (Exception e) when (e is ArgumentException or ScrollLimitException) { return true; }
        }
        static SKBitmap Page(bool across,int start,int length=144)
        {
            var image = new SKBitmap(across ? length : 192,across ? 192 : length,SKColorType.Bgra8888,SKAlphaType.Premul);
            for (int y=0;y<length;y++)
            {
                var r = new Random(137 + start+y);
                for (int x=0;x<192;x++)
                {
                    var pixel = y < 12 ? SKColors.DarkGreen : y >= length-10 ? SKColors.CornflowerBlue :
                        new SKColor((byte)r.Next(256),(byte)r.Next(256),(byte)r.Next(256));
                    image.SetPixel(across ? y : x,across ? x : y,pixel);
                }
            }
            return image;
        }
        static bool Same(ScrollSession session,SKBitmap expected)
        {
            using var actual = session.Finish();
            return actual.Width==expected.Width && actual.Height==expected.Height &&
                actual.GetPixelSpan().SequenceEqual(expected.GetPixelSpan());
        }
        static void Press(Control element,Key key) =>
            element.RaiseEvent(new KeyEventArgs {RoutedEvent=InputElement.KeyDownEvent,Key=key});
        async Task Wait(Func<bool> condition,string stage)
        {
            while (!condition())
            {
                if (token.IsCancellationRequested) throw new IOException("Timeout "+stage);
                await Task.Delay(20);
            }
        }
        Window Active() => desktop.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
        var bounds = new PixelRect(0,0,1440,900);
        if (!DesktopCapture.UsesPortal)
        {
            using var initial = Page(true,40);
            using var left = Page(true,0);
            using var repaint = left.Copy();
            repaint.Erase(SKColors.DarkSlateGray);
            var horizontal = new ScrollSession(initial,true);
            var horizontalWheel = new ModelWheel();
            int misses = 0;
            Task<SKBitmap?> LeftPage(CancellationToken _)
            {
                if (horizontalWheel.Calls.Count == 0) return Task.FromResult<SKBitmap?>(left.Copy());
                misses++;
                return Task.FromResult<SKBitmap?>(repaint.Copy());
            }
            new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
            var attempt = ScrollToolbar.RunSession(horizontal,bounds,new PixelRect(100,90,144,192),bounds.Size,
                1,true,null,null,token,LeftPage,virtualWheel:()=>horizontalWheel);
            var toolbar = Active();
            try
            {
                var state = toolbar.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Name=="dimensions");
                var automatic = toolbar.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="auto");
                await Wait(()=>state.Text=="184 × 192","manual left");
                Press(toolbar,Key.A);
                await Wait(()=>horizontalWheel.Calls.Count>0 && automatic.IsChecked!=true,"repaint stop");
                Check(horizontalWheel.Calls.Count==1 && horizontalWheel.Calls[0]==(true,1),
                    "F06-07 horizontal auto right after manual left");
                using var pristine = Page(true,0,184);
                Check(misses==3 && Avalonia.Automation.AutomationProperties.GetHelpText(state)?.Contains("重叠不足")==true && Same(horizontal,pristine),
                    "F06-09 third mismatch stops auto without changing pixels or sending a second wheel");
                Press(toolbar,Key.Escape);
                using var dismissed = await attempt.WaitAsync(token);
            }
            finally { if (toolbar.IsVisible) toolbar.Close(); }
            if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_SCROLL_BEHAVIOR")=="horizontal") return;
        }
        Check(Refused(31,40) && Refused(32,39) && !Refused(32,40) &&
            !Refused(1000,32000) && Refused(1000,32001) && Refused(1001,32000) && Refused(32,32001),
            "F06-10 31/32 and 39/40, exactly 32M and 32000, overflow refused");
        foreach (var across in new[] {false,true})
        {
            string axis = across ? "horizontal" : "vertical";
            using var minimum = new SKBitmap(across ? 40 : 32,across ? 32 : 40);
            minimum.Erase(SKColors.Black);
            Check(new ScrollSession(minimum,across).Span==40,"F06-10 "+axis+" minimum orientation");
            using var a = Page(across,40);
            using var b = Page(across,0);
            using var c = Page(across,80);
            using var wide = Page(across,0,224);
            using var shorter = Page(across,0,184);
            var doc = new ScrollSession(a,across);
            Check(doc.Append(b)==-40 && doc.Append(a)==40 && Same(doc,shorter) &&
                doc.Append(c)==40 && doc.Append(a)==-40 && Same(doc,wide),
                "F06-08 "+axis+" back then forward, preserve once-only fixed ends");
            Check(doc.Append(b,true)==-40 && !doc.HasScrolled && Same(doc,b),
                "F06-08 "+axis+" trim to first viewport unlocks direction");
            using var pointer = new ScrollPointer(across);
            static SKBitmap Cursor()
            {
                var sample = new SKBitmap(4,4);
                sample.Erase(SKColors.Magenta);
                return sample;
            }
            using var outputImage = new SKBitmap(110,110);
            outputImage.Erase(SKColors.Black);
            pointer.RememberSample(20,0,110,(new PixelPoint(10,15),Cursor()));
            pointer.RememberSample(25,0,110,(new PixelPoint(20,23),Cursor()));
            pointer.RememberSample(0,12,110,null);
            pointer.Draw(outputImage);
            Check(outputImage.Pixels.Count(p=>p==SKColors.Magenta)==16 &&
                outputImage.GetPixel(across?57:20,across?23:60)==SKColors.Magenta,
                "F06-11 "+axis+" replace previous pointer, preserve and shift on prepend");
            outputImage.Erase(SKColors.Black);
            pointer.RememberSample(0,0,40,null);
            pointer.RememberSample(0,0,110,null);
            pointer.Draw(outputImage);
            Check(!outputImage.Pixels.Contains(SKColors.Magenta),"F06-11 "+axis+" clipped-away pointer never reappears");
        }

        var ctrl = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        (Key Key,KeyModifiers Mods,ScrollAction Action)[] keys = [
            (Key.Escape,0,ScrollAction.Cancel),(Key.A,0,ScrollAction.Auto),(Key.E,0,ScrollAction.Done),
            (Key.L,0,ScrollAction.Restart),(Key.C,KeyModifiers.Shift,ScrollAction.Ocr),
            (Key.C,ctrl,ScrollAction.Copy),(Key.S,ctrl,ScrollAction.Save),(Key.T,ctrl,ScrollAction.Pin),
            (Key.S,ctrl|KeyModifiers.Shift,ScrollAction.QuickSave)];
        Check(keys.All(k=> ScrollActions.ToolbarCommand(k.Key,k.Mods,true)==k.Action &&
            ScrollActions.ToolbarCommand(k.Key,k.Mods,false)==(k.Key==Key.Escape? ScrollAction.Cancel : null)) &&
            ScrollActions.ToolbarCommand(Key.Enter,0,true)==null && ScrollActions.ToolbarCommand(Key.S,KeyModifiers.Alt,true)==null,
            "F06-12 all nine bindings and disabled map, Enter and unrelated chords pass through");

        var region = new PixelRect(100,90,192,144);
        var centre = ScrollDriver.Center(bounds,bounds.Size,region);
        bool covered = false;
        var visible = new ScrollVisibility(region,p=>covered && p.X<centre.X && p.Y<centre.Y ? 2 : 1);
        Check(centre==new PixelPoint(196,162) && visible.Visible(),"F06-07 exact source centre");
        using var start = Page(false,40);
        using var previous = Page(false,0);
        var session = new ScrollSession(start,false);
        var wheel = new ModelWheel();
        int slowFrames=0;
        bool back=false, atLimit=false;
        Task<SKBitmap?> SimulatedRead(CancellationToken _)
        {
            if (atLimit) throw new ScrollLimitException();
            if (wheel.Calls.Count>0 && slowFrames++<2)
            {
                var bad = start.Copy();
                bad.Erase(SKColors.DarkSlateGray);
                return Task.FromResult<SKBitmap?>(bad);
            }
            return Task.FromResult<SKBitmap?>((back ? start : previous).Copy());
        }
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        var capture = ScrollToolbar.RunSession(session,bounds,region,bounds.Size,1,false,null,null,token,SimulatedRead,
            guard:visible,virtualWheel:()=>wheel);
        var bar = Active();
        T Find<T>(string name) where T:Control => bar.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        var toggle = Find<CheckBox>("auto");
        var status = Find<TextBlock>("dimensions");
        string? Feedback() => Avalonia.Automation.AutomationProperties.GetHelpText(status);
        try
        {
            if (!DesktopCapture.UsesPortal)
            {
                await Wait(()=>session.Length==184,"manual reverse");
                Press(Find<Button>("done"),Key.A);
                await Wait(()=>wheel.Calls.Count>=3 && toggle.IsChecked!=true,"idle stop");
                Check(wheel.Calls.Count==3 && wheel.Calls.All(step=>step==(false,-1)) && slowFrames>=5 &&
                    Feedback()?.Contains("连续未变")==true,
                    "F06-07/09 A follows manual reverse, two repaint retries without extra wheel, three unchanged stop");
                covered=true;
                await Wait(()=>Feedback()?.Contains("遮挡")==true,"visibility guard");
                Press(bar,Key.A);
                await Wait(()=>toggle.IsChecked!=true,"covered auto");
                Check(session.Length==184 && session.Position==0 && wheel.Calls.Count==3,
                    "F06-09 single obscured inset blocks frames and wheel");
                back=true;
                covered=false;
                await Wait(()=>session.Position==40,"uncovered source");
                using var retained = Page(false,0,184);
                Check(Same(session,retained),"F06-09 source returns, good pixels and position preserved");
                atLimit=true;
                await Wait(()=>Feedback()?.Contains("上限")==true,"size cap");
                Press(bar,Key.E);
                using var result = await capture.WaitAsync(token);
                Check(result != null && result.GetPixelSpan().SequenceEqual(retained.GetPixelSpan()),
                    "F06-10/12 E returns retained pixels after cap");
            }
            else
            {
                Check(!toggle.IsEnabled,"F06-07 portal without control grant disables auto");
                Press(bar,Key.Escape);
                using var result = await capture.WaitAsync(token);
            }
        }
        finally { if (bar.IsVisible) bar.Close(); }
        new LongCaptureSettings(LongIncludeCursor:false,LongShortcuts:false).Store(Portable.Data);
        var disabled = ScrollToolbar.RunSession(new ScrollSession(start,false),bounds,region,bounds.Size,1,false,null,null,
            token,_=>Task.FromResult<SKBitmap?>(start.Copy()),virtualWheel:()=>wheel);
        bar = Active();
        try
        {
            Press(bar,Key.A);
            Press(bar,Key.E);
            Check(!disabled.IsCompleted && Find<CheckBox>("auto").IsChecked!=true,"F06-12 disabled A and E do nothing");
            Press(bar,Key.Escape);
            using var cancelled = await disabled.WaitAsync(token);
            Check(cancelled==null,"F06-12 Esc cancels even when shortcuts disabled");
        }
        finally { if (bar.IsVisible) bar.Close(); }
    }
}
