using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static void InputLog(string line) =>
        File.AppendAllText(Path.Combine(MacStatusInput.Root,"input-events.txt"),line+"\n");
    internal bool MacQuestionSelection(PixelRect box,bool full) => primary == RegionAction.Ask &&
        MacRetained(box,full) && CanChooseAction && anchor == null && toolbarOnRelease;
}

public partial class QuestionWindow
{
    internal bool MacPassive => foreground?.Passive==true;
    internal bool MacSelecting => selecting;
    internal int MacQueue => queue.Count;
    internal int MacOffset => (int)Transcript.Offset.Y;
    internal bool MacFocused => Draft.IsFocused;
    internal bool MacCancelled => Status.Text?.Contains("已取消截图")==true;
    internal bool MacQueueValid(int count,bool edited=false) =>
        connection==null && !selecting && pending.Count==0 && queue.Count==count && pictureSequence==count &&
        queue.All(t=>t.Capture && t.Images.Length==1 && t.Images[0].Preview.PixelSize==new PixelSize(240,180)) &&
        (edited ? Draft.Text?.Replace("z","")=="draft" && Draft.Text.Length==6 : Draft.Text=="draft");
    internal PixelPoint MacChatPoint(bool draft)
    {
        Control target=draft ? Draft : Transcript;
        if (!target.IsEffectivelyVisible || target.Bounds.Width<32 || target.Bounds.Height<20)
            throw new IOException("Invalid question control area");
        return target.PointToScreen(new Point(target.Bounds.Width/2,target.Bounds.Height/2));
    }
}

public partial class SaveWindow
{
    private sealed record WebState(int Number,int Front,int Lost,int Keys,int Clicks,int Wheels,int Scroll,
        int PageKeys,int Full,PixelRect Safe);

    internal async Task TestMacQuestion(IClassicDesktopStyleApplicationLifetime app,Process peer,string root,
        CancellationToken stop)
    {
        bool full=MacStatusInput.Case=="status-question-full";
        bool chat=MacStatusInput.Case=="status-question-chat";
        var feature=full ? "F08-16" : "F08-14";
        string stage="startup";
        var before=MacPointer.FocusGeneration();
        WebState Read()
        {
            if (peer.HasExited) throw new IOException($"WKWebView source exited {peer.ExitCode}");
            if (File.ReadAllText(Path.Combine(root,"state")).Split(' ').Select(int.Parse).ToArray() is not
                [var number,var front,var lost,var keys,var clicks,var wheels,var scroll,var pageKeys,
                 var covering,var x,var y,var r,var b]) throw new IOException("Invalid WebKit state");
            return new(number,front,lost,keys,clicks,wheels,scroll,pageKeys,covering,new(x,y,r-x,b-y));
        }
        void Note(string text)
        {
            Console.WriteLine($"::notice title=Mac {feature} {MacStatusInput.Case}::{text}");
            File.AppendAllText(Path.Combine(root,"checks.txt"),text+"\n");
        }
        if (IsVisible || !workbench || editorOpens!=0 || shortcut==null || PauseFullscreen.IsChecked!=false ||
            capturing || questions!=null || app.Windows.Any(w=>w.IsVisible) ||
            MacPointer.ActiveDisplays() is not [var screen] || screen.Position!=default)
            throw new IOException("Expected isolated resident F1 app with fullscreen pause off");
        var initial=Read();
        var safe=initial.Safe;
        if (initial.Front!=1 || initial.Lost!=0 || initial.Full!=(full?1:0) || initial.Scroll!=0 ||
            initial.Number<=0 || !screen.Contains(safe) || safe.Width<800 || safe.Height<450)
            throw new IOException("Unexpected initial WebKit geometry or activity");
        var area=new PixelRect(safe.X+56,safe.Y+65,240,180);
        var center=new PixelPoint(area.X+120,area.Y+90);
        if (!MacPointer.SafeMacTarget(peer.Id,initial.Number,full,null,center))
            throw new IOException("WKWebView did not own the original input target");
        // Match X11Question's offline setup. Only bootstrap the initial
        // document. Subsequent queue changes must come from system input.
        ShowQuestions();
        var panel=questions!;
        panel.ObserveBrowserQueue();
        var native=MacPointer.PickerInputWindow(panel,false);
        int opened=0;
        using var events=Window.WindowOpenedEvent.AddClassHandler<Window>((_,_)=>opened++,RoutingStrategies.Direct,true);
        Window? Selector()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        WebState Stable()
        {
            stop.ThrowIfCancellationRequested();
            var page=Read();
            if (page.Number!=initial.Number || page.Keys!=0 || page.PageKeys!=0 || page.Clicks!=0 ||
                native==0 || native!=MacPointer.PickerInputWindow(panel,false) || !panel.IsVisible ||
                panel!=questions || editorOpens!=0 || MacPointer.FocusGeneration()!=before)
                throw new IOException("Unexpected input leakage or changed browser, question or clipboard");
            return page;
        }
        async Task Wait(string step,Func<bool> ready,int seconds=6)
        {
            stage=step;
            var timer=Stopwatch.StartNew();
            while (!ready())
            {
                Stable();
                if (timer.Elapsed.TotalSeconds>seconds) throw new IOException($"Timeout at {stage}");
                await Task.Delay(40,stop);
            }
        }
        bool PageFront(bool covering) => Stable() is { Front:1 } page && page.Full==(covering?1:0) &&
            (!covering || page.Lost==0) && MacPointer.SafeMacTarget(peer.Id,initial.Number,covering,null,center);
        bool ChatFront() => Stable().Front==0 && panel.IsActive && panel.MacFocused &&
            MacPointer.ChatTarget(panel,panel.MacChatPoint(true),peer.Id,initial.Number,true);
        async Task Shot(bool accept,int total)
        {
            stage="system F1";
            int prior=opened;
            var page=Stable();
            MacPointer.MacFocusKey(122,()=>{
                if (Selector()!=null || capturing || panel.MacSelecting || panel.MacPassive!=full ||
                    !(chat ? ChatFront() : PageFront(full))) throw new IOException("Unsafe F1 question target");
            });
            await Wait("F1 selector",()=>panel.MacSelecting && Selector()?.GetVisualDescendants()
                .OfType<RegionPicker>().Any(p=>p.Bounds.Width>800 && p.MacPassive==full)==true,20);
            var host=Selector()!;
            var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
            var expected=picker.StatusPixels(screen,area);
            if (expected.Size!=new PixelSize(240,180) || opened!=prior+1)
                throw new IOException("Unstable capture count or unsupported WebKit display scale");
            await Task.Delay(350,stop);
            void Guard(PixelPoint p)
            {
                var current=Stable();
                if (Selector()!=host || !safe.Contains(p) || current.Full!=initial.Full ||
                    current.Front!=(full?1:0) || full && current.Lost!=0 || current.Scroll!=page.Scroll ||
                    !MacPointer.SafeMacTarget(peer.Id,initial.Number,full,host,p))
                    throw new IOException("Unsafe picker drag/key target");
            }
            async Task Mouse(uint type,PixelPoint p)
            {
                MacPointer.MacFocusMouse(type,p,()=>Guard(p));
                await Task.Delay(120,stop);
            }
            var end=new PixelPoint(area.Right,area.Bottom);
            stage="native drag";
            await Mouse(5,area.Position);
            await Mouse(1,area.Position);
            try { await Mouse(6,center); await Mouse(6,end); }
            finally { await Mouse(2,end); }
            await Wait("240x180 question selection",()=>picker.MacQuestionSelection(expected,full));
            MacPointer.MacFocusKey(accept?(ushort)36:(ushort)53,()=>Guard(center));
            await Wait(accept?"Enter queue":"Esc cancel",()=>Selector()==null && !capturing &&
                panel.MacQueueValid(total) && (accept || panel.MacCancelled));
            await Task.Delay(340,stop);
            if (chat || full || !accept)
                await Wait("original foreground",()=>chat ? ChatFront() : PageFront(full));
            if (opened!=prior+1 || Stable().Scroll!=page.Scroll || !panel.MacQueueValid(total) || panel.MacPassive!=full)
                throw new IOException("Queue or document changed after selection");
            Note($"{(accept?"Enter":"Esc")} queue={total} 240x180, draft unchanged, clipboard unchanged, " +
                $"front={MacPointer.MacFocusOwner(peer.Id)} focused={panel.MacFocused} page={page.Scroll}");
        }
        async Task Wheel(bool overChat)
        {
            var start=Stable();
            int top=panel.MacOffset;
            var point=overChat ? panel.MacChatPoint(false) : center;
            void Guard()
            {
                if (!PageFront(true) || !panel.MacPassive || Selector()!=null || !safe.Contains(point) ||
                    overChat && (point!=panel.MacChatPoint(false) ||
                        !MacPointer.ChatTarget(panel,point,peer.Id,initial.Number,false)))
                    throw new IOException("Unsafe page or transcript wheel target");
            }
            stage=overChat?"transcript wheel":"web wheel";
            MacPointer.MacFocusMouse(5,point,Guard);
            await Task.Delay(220,stop);
            MacPointer.ChatWheel(point,overChat,Guard);
            await Wait(stage,()=>overChat ? panel.MacOffset<top :
                Stable().Scroll>start.Scroll && Stable().Wheels>start.Wheels);
            await Task.Delay(460,stop);
            Guard();
            var page=Stable();
            if (overChat ? page.Scroll!=start.Scroll || page.Wheels!=start.Wheels : top!=panel.MacOffset)
                throw new IOException("Wheel reached both owners");
            RegionPicker.InputLog($"page {start.Scroll}->{page.Scroll} transcript {top}->{panel.MacOffset}");
        }
        try
        {
            await Wait("initial offline question",()=>panel.MacQueueValid(0) && panel.MacPassive==full &&
                (full ? PageFront(true) : ChatFront()));
            if (!chat && !full)
            {
                File.WriteAllText(Path.Combine(root,"stage-web"),"once");
                await Wait("initial webpage focus",()=>PageFront(false));
            }
            await Task.Delay(400,stop);
            Note($"local WKWebView, full-display={full} passive={panel.MacPassive}, " +
                $"initial={MacPointer.MacFocusOwner(peer.Id)} draft={panel.MacFocused}");
            if (!full)
            {
                await Shot(false,0);
                await Shot(true,1);
            }
            else
            {
                for (int n=1;n<=2;n++)
                {
                    await Shot(true,n);
                    await Wait("scrollable transcript",()=>panel.MacOffset>0);
                    int page=Stable().Scroll, top=panel.MacOffset;
                    await Wheel(false);
                    await Wheel(true);
                    Note($"round={n} page {page}->{Stable().Scroll} chat {top}->{panel.MacOffset} losses={Stable().Lost}");
                }
                File.WriteAllText(Path.Combine(root,"leave-web"),"resize");
                await Wait("same browser exits fullscreen",()=>PageFront(false) && !panel.MacPassive);
                await Task.Delay(300,stop);
                var draft=panel.MacChatPoint(true);
                void GuardDraft()
                {
                    var page=Stable();
                    if (page.Full!=0 || !page.Safe.Contains(draft) || panel.MacPassive || draft!=panel.MacChatPoint(true) ||
                        !MacPointer.ChatTarget(panel,draft,peer.Id,initial.Number,null))
                        throw new IOException("Unsafe draft click target");
                }
                stage="post-fullscreen draft click";
                MacPointer.MacFocusMouse(5,draft,GuardDraft);
                await Task.Delay(150,stop);
                MacPointer.MacFocusMouse(1,draft,GuardDraft);
                MacPointer.MacFocusMouse(2,draft,GuardDraft);
                await Wait("active draft after web resize",ChatFront);
                MacPointer.ChatLetter(()=>{
                    if (!ChatFront() || panel.MacPassive) throw new IOException("Inactive draft after fullscreen");
                });
                await Wait("typed z",()=>panel.MacQueueValid(2,true));
                if (!ChatFront()) throw new IOException("Edited draft lost focus");
                Note("same WKWebView exited fullscreen, one click, z typed into draft, both images retained");
            }
        }
        finally
        {
            var page=peer.HasExited ? null : Read();
            Note($"stage={stage} open={opened} selecting={panel.MacSelecting} queue={panel.MacQueue} " +
                $"passive={panel.MacPassive} focused={panel.MacFocused} owner={MacPointer.MacFocusOwner(peer.Id)} " +
                $"web={page?.Front}/{page?.Lost} keys={page?.Keys}/{page?.PageKeys} clicks={page?.Clicks} " +
                $"wheel={page?.Wheels} scroll={page?.Scroll} transcript={panel.MacOffset}");
            pendingSelection?.Cancel();
            Selector()?.Close();
            panel.Close();
        }
    }
}

internal static partial class MacPointer
{
    internal static bool ChatTarget(QuestionWindow host,PixelPoint point,int source,int number,bool? active)
    {
        RequireMacInput();
        if (!host.IsVisible || ActiveDisplays() is not [var screen] || !screen.Contains(point) ||
            !VisibleWindows().TryGetValue((uint)number,out var owner) || owner.Pid!=source) return false;
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var window=NativeWindow(host);
        var front=MacFocusOwner(source);
        if (window==0 || Send(app,sel_registerName("modalWindow"))!=0 ||
            !(active!=false && front=="picker-app" && Send(app,sel_registerName("keyWindow"))==window ||
              active!=true && front=="source")) return false;
        var hit=AtPoint(objc_getClass("NSWindow"),sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),
            new Pair{X=point.X,Y=screen.Height-point.Y},0);
        return hit>0 && Send(window,sel_registerName("windowNumber"))==hit;
    }
    internal static void ChatWheel(PixelPoint point,bool up,Action guard)
    {
        var sample=CGEventCreate(0);
        if (sample==0) throw new IOException("No wheel pointer");
        var position=CGEventGetLocation(sample);
        CFRelease(sample);
        if (position.X!=point.X || position.Y!=point.Y) throw new IOException("Wrong mouse location for wheel");
        var evt=CGEventCreateScrollWheelEvent2(0,1,1,up?5:-5,0,0);
        if (evt!=0) CGEventSetLocation(evt,position);
        PostChecked(evt,guard);
    }
    internal static void ChatLetter(Action guard)
    {
        const ushort z=6;
        PostChecked(CGEventCreateKeyboardEvent(0,z,1),guard,z);
        PostChecked(CGEventCreateKeyboardEvent(0,z,0),guard,z);
    }
}
