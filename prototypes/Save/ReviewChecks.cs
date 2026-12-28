using Avalonia;
using SkiaSharp;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal void CheckReviewInk(string folder)
    {
        var prior = marks.Single();
        if (prior.Tool != PinTool.Box || prior.Width != 3 || prior.Color != unchecked((uint)-2602449)
            || prior.Points[0] != new MarkPoint(249,111) || prior.Points[1] != new MarkPoint(365,151))
            throw new IOException("Bad legacy mark");
        File.WriteAllBytes(Path.Combine(folder, "source.png"), Png(true));
        File.WriteAllBytes(Path.Combine(folder, "initial.png"), Png());
        var moved = prior.Move(40, 30, bitmap!.PixelSize);
        CommitInk([moved]);
        History(false);
        if (marks.Single() != prior) throw new IOException("Undo failed");
        History(true);
        if (marks.Single() != moved) throw new IOException("Redo failed");
        TogglePersistence();
        if (!persisted) throw new IOException("Pin did not persist");
        string file = FileName(".png");
        ExitSession();
        var restored = new PinWindow(ReadSnapshot(file), report, id);
        try
        {
            restored.Display(0);
            if (!restored.marks.Single().Points.SequenceEqual(moved.Points))
                throw new IOException("Lost editable ink");
            File.WriteAllBytes(Path.Combine(folder, "restored.png"), restored.Png());
        }
        finally { restored.Close(); }
    }

    internal void CheckReviewMask(string folder, bool retake)
    {
        if (marks.Length != 6 || marks[1].Tool != PinTool.Cover || marks[2].Tool != PinTool.HighlightBox ||
            marks[3].Tool != PinTool.Ignore || marks[4].ArrowStyle != 1 || marks[5].ArrowStyle != 2)
            throw new IOException("Lost review fills");
        File.WriteAllBytes(Path.Combine(folder, retake ? "repeat.png" : "baseline.png"), Png());
    }
}

public partial class SaveWindow
{
    private static async Task CheckRecapture(LegacyReview old, string output)
    {
        var folder = Path.Combine(output, "recapture");
        var display = new PixelRect(-1024, 0, 1024, 768);
        var frame = new PixelSize(2048, 1536);
        var chosen = new PixelRect(64, 30, 320, 140);
        using var bitmap = new SKBitmap(320, 140);
        bitmap.Erase(new SKColor(29, 106, 141));
        var first = new ReviewCapture(null, null);
        first.Capture(bitmap, display, frame, chosen);
        var stored = await first.Save(folder, CancellationToken.None);
        var seed = stored.Seed();
        var anchor = ReviewAnchor.Read(seed.Info, [display]);
        var expectedDisplay = DesktopCapture.UsesPortal ? new PixelRect(frame) : display;
        if (anchor.Display!=expectedDisplay || anchor.Resolve([display]) != expectedDisplay ||
            anchor.Region(frame) != chosen || seed.Size != chosen.Size)
            throw new IOException("Wrong scaled anchor");
        static void Reject(Action action)
        {
            try { action(); throw new InvalidOperationException("Stale capture anchor accepted"); }
            catch (IOException) { }
        }
        var blocks = new CaptureShape(CaptureShapeMode.Blocks, new(80,40),
            [new(0,0),new(40,40),new(20,0),new(50,40),new(70,0),new(80,40)]);
        var shaped = anchor with { Shape = blocks.Encode() };
        var info = new System.Xml.Linq.XElement("ReviewInfo", shaped.Xml());
        if (ReviewAnchor.Read(info, [display]) != shaped) throw new IOException("Lost shape metadata");
        info.Element("Anchor")!.Element("Shape")!.Remove();
        Reject(() => ReviewAnchor.Read(info, [display]));
        foreach (var invalid in new[] { "4:4:4:0:0", "3:4:4:0:0:2:2:8:2", "0:80:40", "1:0:90", "1:4:4:1:2" })
            Reject(() => CaptureShape.Decode(invalid));
        var scaled = new WindowRegion(new(160,70), new(0,0,160,70), blocks);
        var masked = await scaled.Save(bitmap, null, Path.Combine(output, "shape-follow"), CancellationToken.None);
        var savedMask = masked.Seed();
        using (var image = SKBitmap.Decode(savedMask.Baseline))
        {
            if (ReviewAnchor.Read(savedMask.Info, [display]).Shape != blocks.Encode() ||
                image.Width != 320 || image.Height != 140)
                throw new IOException("Lost resized window mask");
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                    if (image.GetPixel(x,y) != (x is >= 200 and < 280 ? new SKColor(0,0,0,0) : bitmap.GetPixel(x,y)))
                        throw new IOException("Masked gap or union changed");
        }
        var windowArea = new WindowRegion(new(320, 200), new(80, 50, 160, 100));
        if (windowArea.Map(new(640, 300)) != new PixelRect(160, 75, 320, 150) ||
            windowArea.Map(new(321, 201)) != new PixelRect(80, 50, 161, 101))
            throw new IOException("Window-relative crop changed");
        Reject(() => new WindowRegion(new(320,200), new(16,12,2,2)).Map(new(10,10)));
        var linked = await windowArea.Save(bitmap, old.Seed(), Path.Combine(output, "window-follow"), CancellationToken.None);
        var linkedSeed = linked.Seed();
        var linkedAnchor = ReviewAnchor.Read(linkedSeed.Info, [display]);
        if (linkedAnchor.Backend != "window" || linkedAnchor.Selection != new PixelRect(80,35,160,70) ||
            linkedSeed.Info.Element("Anchor")!.Element("Area") != null ||
            linked.Difference(CancellationToken.None).Marks.Length != 6)
            throw new IOException("Lost window anchor or original annotations");
        Reject(() => linkedAnchor.Resolve([linkedAnchor.Display]));
        if (DesktopCapture.UsesPortal)
        {
            var legacy = shaped with { Display=display };
            if (legacy.Resolve([new PixelRect(0,0,640,480)])!=new PixelRect(frame))
                throw new IOException("Portal retake used stale host position");
            await RegionPicker.CheckPortalConfirmation(legacy,output);
        }
        else Reject(() => anchor.Resolve([new PixelRect(0, 0, 1024, 768)]));
        Reject(() => anchor.Region(display.Size));
        Reject(() => (anchor with { Selection = new(int.MaxValue, 0, 5, 5) }).Region(frame));
        Reject(() => (anchor with { Backend = "foreign" }).Resolve([display]));
        var repeat = new ReviewCapture(old.Seed(), null);
        Reject(() => repeat.Capture(bitmap, display, frame, chosen));
        if (repeat.Png != null) throw new IOException("Wrong-sized retake produced an image");
        var moved = new PixelRect(80, 40, 640, 280);
        using var actual = new SKBitmap(moved.Width,moved.Height);
        actual.Erase(bitmap.GetPixel(0,0));
        repeat.Capture(actual, display, frame, moved);
        var copy = await repeat.Save(folder, CancellationToken.None);
        var diff = copy.Difference(CancellationToken.None);
        if (repeat.Resized || diff.Size != new PixelSize(640, 280) || !copy.Note.Contains("2048") ||
            diff.Marks.Length != 6 || diff.Repeated == null || !diff.Before.SequenceEqual(old.Seed().Baseline) ||
            ReviewAnchor.Read(copy.Seed().Info, [display]) != (anchor with { Selection = moved }))
            throw new IOException("Lost baseline or ink on rebind");
        try
        {
            await repeat.Save(folder, new CancellationToken(true));
            throw new IOException("Unexpected write on cancellation");
        }
        catch (OperationCanceledException) { }
        if (Directory.GetFiles(folder).Length != 2) throw new IOException("Left partial copy");
    }

    private static void CheckPlacement(string output)
    {
        string data = Directory.CreateDirectory(Path.Combine(output,"placement")).FullName;
        string file = Path.Combine(data,"settings.xml");
        const string xml = "<Preferences><Delay>7</Delay><CaptureSetup><Placement>2</Placement><X>-80</X>" +
            "<Y>60</Y><Width>160</Width><Height>80</Height><LockRatio>true</LockRatio>" +
            "<DelaySeconds xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></CaptureSetup></Preferences>";
        File.WriteAllText(file,xml);
        var plan = CapturePlan.Read(data);
        if (plan != new CapturePlan(2,-80,60,160,80,true,7)) throw new IOException("Legacy placement");
        PixelRect[] screens = [new(-400,0,400,220),new(0,40,400,220)];
        var all = plan.Source(screens,1,"win");
        if (all != new PixelRect(-400,0,800,260) ||
            plan.Initial(all,all.Size,null,"win") != new PixelRect(320,60,160,80))
            throw new IOException("Negative coordinates or cross-monitor placement");
        var local = plan with { X = -250 };
        if (local.Source(screens,1,"mac") != screens[0] ||
            local.Initial(screens[0],new(800,440),null,"mac") != new PixelRect(300,120,160,80))
            throw new IOException("Retina origin or physical dimensions");
        var centered = plan with { Placement = 1, Seconds = 0 };
        if (centered.Initial(screens[0],screens[0].Size,new(-2,2),"x11") != new PixelRect(240,0,160,80) ||
            centered.Initial(screens[1],new(600,360),null,"portal") != new PixelRect(220,140,160,80))
            throw new IOException("Pointer clamping or portal centering");
        try { (plan with { Y=20 }).Source(screens,0,"x11"); throw new InvalidOperationException("Gap accepted"); }
        catch (IOException) { }
        try { plan.Initial(screens[1],new(600,360),null,"portal"); throw new InvalidOperationException("Invalid portal origin"); }
        catch (IOException) { }
        var start = new PixelRect(80,80,160,80);
        var frame = new PixelSize(320,240);
        if (CapturePlan.Drag(start,frame,700,400,1,1,start.Size) != new PixelRect(80,80,240,120) ||
            CapturePlan.Drag(start,frame,-600,-600,-1,-1,start.Size) != new PixelRect(0,40,240,120) ||
            CapturePlan.Drag(start,frame,-500,200,0,0,start.Size) != new PixelRect(0,160,160,80) ||
            CapturePlan.Drag(start,frame,60,0,1,0,start.Size) != new PixelRect(80,65,220,110) ||
            CapturePlan.Drag(start,frame,12,8,-1,-1,null) != new PixelRect(92,88,148,72))
            throw new IOException("Fixed region handles or clamping");
        centered.Write(data);
        if (CapturePlan.Read(data) != centered || File.ReadAllText(file) != xml)
            throw new IOException("Custom capture persistence");
        File.WriteAllText(Path.Combine(output,"placement.txt"),"PASS legacy, persistence, negative and mixed origins, gap, Retina, pointer, portal");
    }

    private static async Task CheckRegions(string output)
    {
        string data = Directory.CreateDirectory(Path.Combine(output, "ranges")).FullName;
        string settings = Path.Combine(data, "settings.xml");
        if (DelayedCapture.DefaultSeconds(data) != 3) throw new IOException("Delay fallback");
        File.WriteAllText(settings, "<Preferences><Delay>30</Delay></Preferences>");
        if (DelayedCapture.DefaultSeconds(data) != 30) throw new IOException("Delay import");
        File.WriteAllText(settings, "<Preferences><Delay>31</Delay></Preferences>");
        try { DelayedCapture.DefaultSeconds(data); throw new IOException("Invalid delay accepted"); }
        catch (InvalidDataException) { }
        var tiny = new PixelRect(0,0,2,2);
        var full = new PixelRect(0,0,320,160);
        foreach (var key in new[] { Avalonia.Input.Key.Left, Avalonia.Input.Key.Right,
                                    Avalonia.Input.Key.Up, Avalonia.Input.Key.Down })
            if (RegionPicker.Adjust(tiny, full.Size, key, Avalonia.Input.KeyModifiers.Shift) != tiny ||
                RegionPicker.Adjust(full, full.Size, key, Avalonia.Input.KeyModifiers.Control) != full ||
                RegionPicker.Adjust(full, full.Size, key, Avalonia.Input.KeyModifiers.None) != full)
                throw new IOException("Keyboard resize overflow");
        string legacy = Path.Combine(data, "capture-regions.txt");
        string current = Path.Combine(data, RegionHistory.FileName);
        const string old = "broken\n2147483640,10,20,20\n-210,15,160,70\n-210,15,160,70\n-40,90,80,30\n40,15,30,20\n";
        File.WriteAllText(legacy, old);
        File.WriteAllText(Path.Combine(data, "settings.xml"),
            "<Preferences><HistoryLimit>0</HistoryLimit><RegionHistoryLimit>3</RegionHistoryLimit></Preferences>");
        PixelRect[] displays = [new(-400,0,400,150), new(0,100,400,200)];
        var desktop = new PixelRect(-400,0,800,300);
        var all = new RegionSpace(desktop, desktop.Size, displays, "win");
        var first = new PixelRect(190,15,160,70);
        var bridge = new PixelRect(360,105,80,30);
        if (!RegionHistory.Load(data, all).Areas.SequenceEqual([first]) ||
            all.Local(all.Entry(bridge)) != bridge || HistorySettings.Read(data, true) != 3)
            throw new IOException("Invalid old coordinates, monitor gap or cross-display selection");
        await RegionHistory.Remember(data, all.Entry(bridge));
        await RegionHistory.Remember(data, all.Entry(first));
        if (!RegionHistory.Load(data, all).Areas.SequenceEqual([first, bridge]) ||
            File.ReadAllLines(current).Length != 3) throw new IOException("Bad MRU order or duplicate");
        var retina = new RegionSpace(displays[0], new(800,300), displays, "mac");
        var portal = retina with { Backend = "portal", Area = new PixelRect(retina.Frame) };
        var former = (portal with { Area = displays[0] }).Entry(first);
        if (portal.Local(former)!=first || (portal with { Frame = new(801,300) }).Local(former)!=null ||
            portal.Local(former with { Scope="portal:invalid:0:640:480:800:300" })!=null)
            throw new IOException("Legacy portal frame scope mismatched");
        await LegacyReview.SaveLimit(data, 2, regions: true);
        await Task.WhenAll(new[] { retina, portal }.Select(s =>
            Task.Run(() => RegionHistory.Remember(data, s.Entry(first)))));
        if (!RegionHistory.Load(data, retina).Areas.SequenceEqual([first]) ||
            !RegionHistory.Load(data, portal).Areas.SequenceEqual([first]) ||
            RegionHistory.Load(data, retina with { Frame = new(400,150) }).Areas.Length != 0 ||
            RegionHistory.Load(data, all).Areas.Length != 0 || File.ReadAllLines(current).Length != 2)
            throw new IOException("Mixed incompatible region spaces");
        var snapshot = File.ReadAllBytes(current);
        await LegacyReview.SaveLimit(data, 0, regions: true);
        await RegionHistory.Remember(data, all.Entry(bridge));
        if (!File.ReadAllBytes(current).SequenceEqual(snapshot) || RegionHistory.Load(data, retina).Areas.Length != 0)
            throw new IOException("Disabled region memory changed or exposed previous regions");
        await RegionHistory.Remember(data, null);
        await LegacyReview.SaveLimit(data, 100, regions: true);
        if (File.ReadAllText(legacy) != old || RegionHistory.Load(data, all).Areas.Length != 0 ||
            HistorySettings.Read(data) != 0) throw new IOException("Region clear modified image policy or reimported old data");
    }

    private static async Task CheckAutomatic(LegacyReview old, string output)
    {
        var data = Directory.CreateDirectory(Path.Combine(output, "profile")).FullName;
        string xml = Path.Combine(data, "settings.xml"), home = Path.Combine(data, "history");
        if (HistorySettings.Read(data) != 100) throw new IOException("Missing default limit");
        using var pixels = new SKBitmap(80, 45);
        pixels.Erase(SKColors.Teal);
        var place = new ReviewAnchor(new(0, 0, 800, 450), new(800,450), new(40, 20, 80, 45), ReviewAnchor.CurrentBackend);
        Task CaptureOne() => LegacyReview.Archive(data, pixels, place, CancellationToken.None);
        foreach (var invalid in new[] { "<Preferences><HistoryLimit>100000</HistoryLimit></Preferences>",
            "<Preferences><HistoryLimit>0</HistoryLimit><HistoryLimit>1</HistoryLimit></Preferences>",
            "<!DOCTYPE x><Preferences/>", "<broken>" })
        {
            File.WriteAllText(xml, invalid);
            try { await CaptureOne(); throw new IOException("Archived with damaged preferences"); }
            catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException) { }
        }
        File.WriteAllText(xml, "<Preferences><HistoryLimit>0</HistoryLimit></Preferences>");
        await CaptureOne();
        if (Directory.Exists(home)) throw new IOException("Disabled history wrote data");
        const string legacy = "<Preferences><HistoryLimit>2</HistoryLimit><RegionHistoryLimit>0</RegionHistoryLimit></Preferences>";
        File.WriteAllText(xml, legacy);
        await LegacyReview.Import(old.Path, home, CancellationToken.None);
        var first = new ReviewCapture(null, null);
        first.Capture(pixels, place.Display, place.Frame, place.Selection);
        var manual = await first.Save(home, CancellationToken.None);
        File.Copy(old.Path, Path.Combine(home, "old.flypin"));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(CaptureOne)));
        string[] Autos() => Directory.GetFiles(home, "*--自动截图.flypin");
        if (Autos().Length != 2) throw new IOException("Failed concurrent history retention");
        await LegacyReview.SaveLimit(data, 0);
        await CaptureOne();
        if (Autos().Length != 2) throw new IOException("Setting zero removed history");
        await LegacyReview.SaveLimit(data, 1);
        pixels.Erase(SKColors.Orange);
        await CaptureOne();
        if (Directory.GetFiles(home).Length != 4 || !File.Exists(manual.Path) || File.ReadAllText(xml) != legacy ||
            ReviewAnchor.Read(LegacyReview.Inspect(Autos().Single()).Seed().Info, [place.Display]) != place)
            throw new IOException("Manual archive, legacy or anchor changed");
        File.WriteAllText(Path.Combine(data, "history-limit.txt"), "-1");
        try { await CaptureOne(); throw new IOException("Accepted corrupt override"); }
        catch (InvalidDataException) { }
        await LegacyReview.SaveLimit(data, 1);
    }

    internal async Task CheckReviews(string folder, string output)
    {
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_WINDOW_RETAKE") == "1")
        {
            await CheckWindowRetake(output);
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_CLASSIC_HISTORY") == "1")
        {
            await CheckClassicHistory(output);
            return;
        }
        folder = Path.GetFullPath(folder);
        var (items, errors) = await Task.Run(() => LegacyReview.Scan(folder, CancellationToken.None));
        if (items.Count != 3 || errors != 2 || !items[0].Retake || LegacyReview.Search(items, "2048").Length != 1)
            throw new IOException($"Wrong index: {items.Count}, {errors}");
        await OpenImageAsync(Path.Combine(folder,"old.flypin"));
        pins.Single().CheckReviewInk(output);
        string local = Path.Combine(Portable.Data, "history");
        var attempts = await Task.WhenAll(Enumerable.Range(0,3).Select(_ =>
            Task.Run(() => LegacyReview.Import(items[0].Path, local, CancellationToken.None))));
        if (attempts.Count(x => x) != 1 || await LegacyReview.Import(items[0].Path, local, CancellationToken.None))
            throw new IOException("Duplicate history after import");
        foreach (string invalid in new[] { "bad.flypin", "unsupported.flypin", "invalid.flypin" })
        {
            try
            {
                await LegacyReview.Import(Path.Combine(folder, invalid), local, CancellationToken.None);
                throw new InvalidOperationException("Bad document imported");
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException) { }
        }
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            try
            {
                await LegacyReview.Import(Path.Combine(folder,"old.flypin"), local, stop.Token);
                throw new InvalidOperationException("Cancelled import completed");
            }
            catch (OperationCanceledException) { }
        }
        if (Directory.GetFiles(local).Length != 1 || !await LegacyReview.Import(Path.Combine(folder,"old.flypin"), local, CancellationToken.None))
            throw new IOException("Wrong number of imported records");
        ShowReviewHistory();
        var view = reviewHistory!;
        var list = view.GetVisualDescendants().OfType<ListBox>().Single();
        var search = view.GetVisualDescendants().OfType<TextBox>().Single();
        async Task WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 100; i++)
            {
                if (condition()) return;
                await Task.Delay(50);
            }
            throw new IOException("History control did not reach expected state");
        }
        await WaitFor(() => list.ItemCount == 2);
        view.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "更多 ▾")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        search.Text = "2048";
        await WaitFor(() => list.ItemCount == 1 && list.SelectedItem is LegacyReview { Retake: true });
        foreach (bool retake in new[] { false, true })
        {
            string text = retake ? "贴出复拍图" : "贴出原图";
            var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text);
            if (!button.IsEnabled) throw new IOException("Disabled: " + text);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => pins.Count == 1);
            var pin = pins.Single();
            pin.CheckReviewMask(output, retake);
            pin.Close();
        }
        search.Text = "";
        await WaitFor(() => list.ItemCount == 2);
        Button Action(string label) => view.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);
        void Click(string label)
        {
            var button = Action(label);
            if (!button.IsEffectivelyEnabled) throw new IOException("Disabled " + label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Click("自动保存设置");
        await WaitFor(() => view.OwnedWindows.Any(w => w.Title == "截图历史 · 自动保存"));
        var settings = view.OwnedWindows.Single(w => w.Title == "截图历史 · 自动保存");
        var field = settings.GetVisualDescendants().OfType<TextBox>().Single();
        var apply = settings.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "保存");
        if (field.Text != "100") throw new IOException("Automatic limit not initialized");
        field.Text = "-1";
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!settings.IsVisible || HistorySettings.Read(Portable.Data) != 100)
            throw new IOException("Accepted negative limit");
        field.Text = "0";
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !settings.IsVisible);
        if (HistorySettings.Read(Portable.Data) != 0) throw new IOException("Limit not persisted");
        string regionFile = Path.Combine(Portable.Data, RegionHistory.FileName);
        File.WriteAllText(regionFile, "10,20,30,40");
        Click("选区记忆");
        await WaitFor(() => view.OwnedWindows.Any(w => w.Title == "截图历史 · 选区记忆"));
        settings = view.OwnedWindows.Single(w => w.Title == "截图历史 · 选区记忆");
        field = settings.GetVisualDescendants().OfType<TextBox>().Single();
        var clear = settings.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "清空选区记录");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (File.ReadAllText(regionFile) != "10,20,30,40" || clear.Content as string != "确认清空")
            throw new IOException("Selected ranges cleared without confirmation");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => clear.IsEnabled && new FileInfo(regionFile).Length == 0);
        field.Text = "3";
        settings.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "保存")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !settings.IsVisible);
        if (HistorySettings.Read(Portable.Data, true) != 3 || HistorySettings.Read(Portable.Data) != 0 ||
            Directory.GetFiles(local).Length != 2) throw new IOException("Independent region preferences failed");
        search.Text = "2048";
        await WaitFor(() => list.ItemCount == 1);
        Click("对照复拍");
        await WaitFor(() => view.OwnedWindows.OfType<ReviewViewer>().Any(w => w.Ready));
        var comparison = view.OwnedWindows.OfType<ReviewViewer>().Single();
        File.WriteAllBytes(Path.Combine(output, "interactive.png"), comparison.Sheet());
        comparison.Close();
        await WaitFor(() => list.IsEffectivelyEnabled);
        search.Text = "";
        await WaitFor(() => list.ItemCount == 2);
        var pair = LegacyReview.Inspect(Path.Combine(folder, "pair.bin"));
        var diff = pair.Difference(CancellationToken.None);
        var viewer = new ReviewViewer(pair, diff);
        viewer.Show(view);
        await WaitFor(() => viewer.Ready);
        Avalonia.PixelRect[] expected = [new(320,160,40,20), new(320,180,40,20)];
        if (!viewer.Regions.SequenceEqual(expected) || !viewer.Description.Contains("2048"))
            throw new IOException("Standard differences or note missing");
        File.WriteAllBytes(Path.Combine(output, "difference.png"), viewer.Sheet());
        var slider = viewer.GetVisualDescendants().OfType<Slider>().Single();
        slider.Value = 0;
        slider.Value = 100;
        await viewer.Ignore(new(320,160,32,32));
        if (!viewer.Ready || viewer.Regions.Length != 0 || !viewer.Description.Contains("未检出"))
            throw new IOException("Ignore failed");
        File.WriteAllBytes(Path.Combine(output, "ignored.png"), viewer.Sheet());
        viewer.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "撤销忽略")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => viewer.Ready && viewer.Regions.SequenceEqual(expected));
        viewer.Close();
        var noise = new ReviewDiff(File.ReadAllBytes(Path.Combine(folder,"quiet.png")),
            File.ReadAllBytes(Path.Combine(folder,"noisy.png")), [], null, CancellationToken.None);
        if (!noise.Regions([], CancellationToken.None).SequenceEqual([new Avalonia.PixelRect(40,20,3,1)]))
            throw new IOException("Mismatch in threshold or edge clipping");
        byte[] gray = File.ReadAllBytes(Path.Combine(folder, "gray0.png"));
        var grayscale = new ReviewDiff(gray, File.ReadAllBytes(Path.Combine(folder, "gray1.png")), [], null,
            CancellationToken.None);
        File.WriteAllBytes(Path.Combine(output, "gray-diff.png"), grayscale.Highlight(grayscale.Regions([], CancellationToken.None)));
        try
        {
            _ = new ReviewDiff(gray, diff.After, [], null, CancellationToken.None);
            throw new IOException("Accepted mismatched images");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("尺寸")) { }
        list.SelectAll();
        if (Action("贴出原图").IsEnabled || !Action("导出 PNG…").IsEnabled)
            throw new IOException("Bad selection state");
        async Task ConfirmDelete(bool confirm)
        {
            Click("删除…");
            await WaitFor(() => view.OwnedWindows.Any(w => w.Title == "删除截图" && w.IsVisible));
            var question = view.OwnedWindows.Single(w => w.Title == "删除截图");
            var choose = question.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == (confirm ? "删除" : "取消"));
            if (Directory.GetFiles(local).Length != 2) throw new IOException("Deletion before confirmation");
            choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => list.IsEffectivelyEnabled && !question.IsVisible);
        }
        await ConfirmDelete(false);
        if (Directory.GetFiles(local).Length != 2 || list.SelectedItems!.Count != 2)
            throw new IOException("Cancel deletion lost the selection or history");
        await ConfirmDelete(true);
        await WaitFor(() => list.IsEffectivelyEnabled && list.ItemCount == 0);
        view.Close();
        ShowReviewHistory();
        view = reviewHistory!;
        list = view.GetVisualDescendants().OfType<ListBox>().Single();
        await WaitFor(() => list.IsEffectivelyEnabled);
        Click("更多 ▾");
        Click("回收站");
        await WaitFor(() => list.IsEffectivelyEnabled && list.ItemCount == 2);
        string occupied = Path.Combine(local, Path.GetFileName(((LegacyReview)list.SelectedItem!).Path));
        using (var sentinel = File.Open(occupied, FileMode.CreateNew)) sentinel.WriteByte(42);
        list.SelectAll();
        Click("还原");
        await WaitFor(() => list.IsEffectivelyEnabled && list.ItemCount == 0);
        if (!File.ReadAllBytes(occupied).SequenceEqual(new byte[] {42}) || Directory.GetFiles(local).Length != 3)
            throw new IOException("Restore overwrote a file");
        File.Delete(occupied);
        view.Close();
        try
        {
            await LegacyReview.MoveLocal([items[0]], false, CancellationToken.None);
            throw new InvalidOperationException("Moved external history");
        }
        catch (IOException) { }
        var snapshot = LegacyReview.Scan(local, CancellationToken.None).Item1.First();
        var stamp = File.GetLastWriteTimeUtc(snapshot.Path);
        File.SetLastWriteTimeUtc(snapshot.Path, stamp.AddHours(-1));
        try
        {
            await LegacyReview.MoveLocal([snapshot], false, CancellationToken.None);
            throw new InvalidOperationException("Moved changed history");
        }
        catch (IOException) when (File.Exists(snapshot.Path)) { }
        finally { File.SetLastWriteTimeUtc(snapshot.Path, stamp); }
        var dest = Directory.CreateDirectory(Path.Combine(output, "exports")).FullName;
        File.WriteAllText(Path.Combine(dest, "z.png"), "occupied");
        foreach (var item in items)
        {
            try { await item.Export(dest, CancellationToken.None); }
            catch (InvalidDataException) when (item.Path.EndsWith("unsupported.flypin")) { }
        }
        File.WriteAllText(Path.Combine(dest, "FlyPin.pdf"), "occupied");
        await LegacyReview.ExportPdf([items[0], items[2]], dest, CancellationToken.None, _ => { });
        try
        {
            await LegacyReview.ExportPdf(items.ToArray(), dest, CancellationToken.None, _ => { });
            throw new InvalidOperationException("Partial PDF accepted");
        }
        catch (InvalidDataException) { }
        using var stopped = new CancellationTokenSource();
        try
        {
            await LegacyReview.ExportPdf([items[0], items[2]], dest, stopped.Token,
                page => { if (page == 2) stopped.Cancel(); });
            throw new InvalidOperationException("Partial PDF committed on cancellation");
        }
        catch (OperationCanceledException) { }
        try
        {
            await items[0].Export(dest, stopped.Token);
            throw new InvalidOperationException("Cancelled export completed");
        }
        catch (OperationCanceledException) { }
        foreach (string name in new[] { "bad.flypin", "unsupported.flypin", "invalid.flypin" })
        {
            string reason = "";
            await OpenReview(Path.Combine(folder, name), false, text => reason = text);
            if (pins.Count != 0 || !reason.StartsWith("无法打开截图记录"))
                throw new IOException("Should refuse incomplete ink");
        }
        await CheckRecapture(items[0], output);
        await CheckAutomatic(items[0], output);
        await CheckRegions(output);
        SnapChecks.Run(output);
        await SnapChecks.CheckControls(output);
        CheckPlacement(output);
        CheckCastGeometry(output);
        File.WriteAllText(Path.Combine(output, "reviews.txt"), "PASS archive, search, edit, undo, restore and mask");
    }
}
