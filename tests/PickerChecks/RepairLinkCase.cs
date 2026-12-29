#if CLASSIC_NATIVE
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Block only after the receiver has written a known prefix. No sleeps,
    // sockets, proxy discovery or credentials are involved.
    private sealed class PausedRepairStream(byte[] data,int start,int length,Action waiting) :
        MemoryStream(data,start,length,false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token = default)
        {
            if (Position < Length) return Read(buffer.Span);
            waiting();
            await Task.Delay(Timeout.Infinite,token);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
    }

    private sealed class RepairSource(string route,byte[] package,byte[]? bad) : HttpMessageHandler
    {
        internal const string Address = "https://components.example.invalid/payload.zip?fixture=only-in-memory";
        private const string Tag = "\"repair-1\"";
        internal int Part => package.Length / 3;
        internal int Calls, Waiting;
        internal bool Resumed;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int call = Interlocked.Increment(ref Calls);
            int offset = call == 2 && route != "invalid" ? Part : 0;
            if (call > 2 || request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != Address ||
                request.Headers.Range?.ToString() != (offset == 0 ? null : $"bytes={offset}-") ||
                request.Headers.IfRange?.EntityTag?.Tag != (offset == 0 ? null : Tag))
                throw new IOException("Unexpected repair request or resume offset");
            var bytes = call == 1 && bad != null ? bad : package;
            HttpContent content = route == "cancel"
                ? new StreamContent(new PausedRepairStream(bytes,offset,Part,() => Interlocked.Increment(ref Waiting)))
                : new ByteArrayContent(bytes,offset,route == "resume" && call == 1 ? Part : bytes.Length-offset);
            content.Headers.ContentLength = bytes.Length-offset;
            if (offset != 0)
            {
                Resumed = true;
                content.Headers.ContentRange = new ContentRangeHeaderValue(offset,bytes.Length-1,bytes.Length);
            }
            var response = new HttpResponseMessage(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                { Content=content, RequestMessage=request };
            response.Headers.ETag = new EntityTagHeaderValue(Tag);
            return Task.FromResult(response);
        }
    }

    internal async Task CheckRepairLink(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            app.MainWindow != this || !workbench || IsVisible || canReactivate || tray != null || registered.Count != 0 ||
            source != null || capturing || repairLinkTransport != null || repairFixtureRoot != null || PortableLaunch.Managed ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a fresh isolated Windows workbench");
        string[] all = ["resume","cancel","invalid"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_REPAIR_LINK")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or repeated repair link case");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token = deadline.Token;
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);
        Window? Visible(string title) => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == title);
        static Button? ButtonAt(Window? w,string label) => w?.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => b.Content as string == label && b.IsEffectivelyVisible);
        static bool Ready(Window? w,string label) => ButtonAt(w,label) is { IsEffectivelyEnabled:true, Bounds.Width:>0 };
        static void Click(Window w,string label)
        {
            if (!Ready(w,label)) throw new IOException("Button unavailable "+label);
            ButtonAt(w,label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static bool Has(Window w,string text) => w.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text,StringComparison.Ordinal) == true);
        const string entry = "从链接修复…", start = "下载并修复", retry = "重试下载并修复";
        Window? Link() => Visible("从链接修复组件");
        Window? Repair() => Visible("FlyPin 组件检查与修复");
        using var raw = new SKBitmap(190,130,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.IndianRed);
        PinMark[] layers = [new(PinTool.Cover,0xff000000,2,[new(10,10),new(70,80)])];
        using var marked = RegionPicker.RenderSelection(raw,layers);
        LoadSelection(marked,raw,layers,null,null);
        workbenchNote!.Text = "尚未保存的修复样图";
        var image = source;
        var original = uncropped;
        bool Draft() => source == image && uncropped == original && editorMarks == layers && !baselineStored &&
            source!.GetPixel(40,45) == SKColors.Black && uncropped!.GetPixel(40,45) == SKColors.IndianRed &&
            workbenchNote.Text == "尚未保存的修复样图" && IsVisible && !closed;
        Show();
        try
        {
            await pendingPreview.WaitAsync(token);
            foreach (string part in routes)
            {
                using var parent = CancellationTokenSource.CreateLinkedTokenSource(token);
                var fixture = new RepairSample("link-"+part,RepairSample.Model);
                string cache = fixture.PathOf("env/temp/ComponentRepair");
                byte[] bytes = File.ReadAllBytes(fixture.Package("matched"));
                using var handler = new RepairSource(part,bytes,part == "invalid" ?
                    File.ReadAllBytes(fixture.Package("partial")) : null);
                repairLinkTransport = handler;
                repairFixtureRoot = fixture.Root;
                bool Clean() => !Directory.Exists(cache) || !Directory.EnumerateFileSystemEntries(cache).Any();
                bool Partial(int count)
                {
                    var files = Directory.GetFiles(cache);
                    return files.Length == 2 &&
                        File.ReadAllBytes(files.Single(p => p.EndsWith(".part"))).AsSpan().SequenceEqual(bytes.AsSpan(0,count)) &&
                        !File.ReadAllText(files.Single(p => p.EndsWith(".etag"))).Contains("only-in-memory");
                }
                var parentTask = RepairToContinue(this,null,parent.Token);
                await Wait(() => Ready(Repair(),entry),part+" repair entry");
                var repair = Repair()!;
                async Task<Window> Open(int calls)
                {
                    Click(repair,entry);
                    await Wait(() => ButtonAt(Link(),start)?.Bounds.Width > 0,part+" link modal layout");
                    var dialog = Link()!;
                    var link = dialog.GetVisualDescendants().OfType<TextBox>()
                        .Single(t => t.IsEffectivelyVisible && t.PlaceholderText == "https://…");
                    var consent = dialog.GetVisualDescendants().OfType<CheckBox>().Single();
                    if (!string.IsNullOrEmpty(link.Text) || consent.IsChecked == true || Ready(dialog,start))
                        throw new IOException("Repair unexpectedly reused a URL or consent");
                    link.Text = RepairSource.Address;
                    await Wait(() => consent.IsEffectivelyEnabled && Has(dialog,"components.example.invalid"),"display host");
                    if (Ready(dialog,start) || handler.Calls != calls) throw new IOException("Unconfirmed request");
                    if (part == "resume" && calls == 0)
                    {
                        consent.IsChecked = true;
                        dialog.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = 1;
                        await Wait(() => consent.IsChecked != true && !Ready(dialog,start),"route change resets consent");
                    }
                    consent.IsChecked = true;
                    await Wait(() => Ready(dialog,start),"explicit consent");
                    Evidence.Check(handler.Calls == calls && Draft() && dialog.Owner == repair,
                        $"F11-07 {part} opening, typing and consent alone make no requests, prior calls={calls}");
                    Click(dialog,start);
                    return dialog;
                }
                try
                {
                    var dialog = await Open(0);
                    if (part == "resume")
                    {
                        await Wait(() => Has(dialog,"下载未完成") && Ready(dialog,retry),"interrupted transfer");
                        Evidence.Check(Has(dialog,"相同链接继续") && handler.Calls == 1 && Partial(handler.Part) &&
                            fixture.Matches(RepairSample.Model) && Draft(),
                            "F11-07 interrupted link keeps only a resumable prefix and existing component files");
                        Click(dialog,"关闭");
                        await Wait(() => Link() == null && Ready(repair,entry),"return after interrupted transfer");
                        dialog = await Open(1);
                    }
                    else if (part == "cancel")
                    {
                        await Wait(() => handler.Waiting == 1 && Ready(dialog,"停止"),"first blocked response");
                        Click(dialog,"停止");
                        await Wait(() => Has(dialog,"下载已停止") && Ready(dialog,retry),"stop transfer");
                        Evidence.Check(handler.Calls == 1 && Partial(handler.Part) && Draft() && fixture.Matches(RepairSample.Model),
                            "F11-07 Stop preserves the draft, original files and resumable prefix without installing a partial ZIP");
                        Click(dialog,retry);
                        await Wait(() => handler.Waiting == 2 && Ready(dialog,"停止"),"resumed blocked response");
                        parent.Cancel();
                        await parentTask.WaitAsync(token);
                        Evidence.Check(handler.Calls == 2 && handler.Resumed && Link() == null && Repair() == null &&
                            Partial(2*handler.Part) && Draft() && fixture.Matches(RepairSample.Model),
                            "F11-07 parent cancellation stops the retry, releases both modals and leaves no ZIP or installed changes");
                        continue;
                    }
                    else
                    {
                        await Wait(() => Has(dialog,"离线包组件缺失或大小不符") && Ready(dialog,retry),"invalid downloaded ZIP");
                        Evidence.Check(handler.Calls == 1 && Clean() && fixture.Matches(RepairSample.Model) && Draft(),
                            "F11-07 complete but invalid ZIP rejected and removed, original workbench and files intact");
                        Click(dialog,retry);
                    }
                    await Wait(() => Has(dialog,"已修复 1 个组件。") && Ready(dialog,"关闭"),part+" download and verification");
                    Evidence.Check(handler.Calls == 2 && handler.Resumed == (part == "resume") && Clean() &&
                        fixture.Matches() && Draft(),$"F11-07 {part} verified ZIP applied only after explicit retry, range={handler.Resumed}");
                    Click(dialog,"关闭");
                    await Wait(() => Link() == null && Has(repair,"组件修复已完成") && Ready(repair,"关闭"),"parent status");
                    Click(repair,"关闭");
                    await parentTask.WaitAsync(token);
                    Evidence.Check(Draft() && Repair() == null && registered.Count == 0,
                        $"F11-07 {part} returns to original unsaved image, editable layers and note");
                }
                finally { parent.Cancel(); repairFixtureRoot = null; repairLinkTransport = null; }
            }
        }
        finally
        {
            Link()?.Close();
            Repair()?.Close(false);
            if (IsVisible) Hide();
        }
    }
}
#endif
