#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class MotionWheel(Action<bool,int> step) : IScrollWheel
    {
        private bool disposed;
        public void Step(bool horizontal,int direction)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            step(horizontal,direction);
        }
        public void Dispose()=>disposed=true;
    }

    // Header and footer are independent of the document position. The
    // sidebar changes on every successful acquisition, not with the list.
    private static SKBitmap MotionList(bool across,int start,int length=161,int animation=0)
    {
        var image=ScrollPattern(across,start,length,96,3707);
        for(int i=0;i<length;i++)
        {
            bool header=i<12, footer=i>=length-14;
            int begin=header || footer ? 0 : animation!=0 ? 80 : 96;
            for(int j=begin;j<96;j++)
                image.SetPixel(across ? i : j,across ? j : i,header ? SKColors.MidnightBlue :
                    footer ? SKColors.CadetBlue : animation==1 ? SKColors.Gold : SKColors.Black);
        }
        return image;
    }

    internal async Task CheckScrollMotion(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            source!=null || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh isolated data and detached workbench required");
        var portal=DesktopCapture.UsesPortal;
        string[] common=["trim-v","trim-h","cover","keys-off","keys-on","keys-copy"];
        string[] extra=portal ? ["portal-pointer"] : ["auto-v","auto-h","pointer-v","pointer-h","fresh-pointer"];
        var available=common.Concat(extra).ToArray();
        var selected=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_MOTION")?.Split(',') ?? available;
        if (selected.Length==0 || selected.Except(available).Any()) throw new IOException("Unknown motion case");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=stop.Token;
        foreach(var id in selected)
        {
            bool across=id.EndsWith("-h",StringComparison.Ordinal);
            bool pointer=id is "pointer-v" or "pointer-h" or "fresh-pointer" or "portal-pointer";
            bool animated=id=="cover";
            bool automatic=id.StartsWith("auto-",StringComparison.Ordinal);
            int origin=animated || id=="fresh-pointer" ? 0 : 80;
            var area=new PixelRect(0,0,1200,800);
            var region=new PixelRect(103,101,across?161:96,across?96:161);
            using var first=MotionList(across,0,animation:animated?1:0);
            var session=new ScrollSession(first,across);
            for(int i=40;i<=origin;i+=40)
            {
                using var frame=MotionList(across,i);
                if (session.Append(frame)!=40) throw new IOException("Cannot stage "+id);
            }
            new LongCaptureSettings(LongIncludeCursor:pointer,LongShortcuts:id!="keys-off").Store(Portable.Data);
            new QuickOptions(Root,"key-output.png",false,false).Store();
            var centre=ScrollDriver.Center(area,area.Size,region);
            bool obscured=false,wrongTarget=false;
            int phase=0,reads=0,samples=0,copies=0,recognitions=0,cycles=0;
            string mode=automatic?"lost":"initial";
            var directions=new List<(bool Across,int Sign)>();
            var visibility=new ScrollVisibility(region,p=>obscured && p==centre ? 2 : 1);
            IScrollWheel Wheel()
            {
                cycles++;
                return new MotionWheel((horizontal,sign)=>
                {
                    if (!automatic || obscured) throw new IOException("Unexpected wheel step");
                    directions.Add((horizontal,sign));
                    if (mode=="rollback") origin=40;
                    if (mode=="trim") origin=20;
                });
            }
            ScrollPointer.SyntheticPointer=box=>
            {
                if (!pointer || portal || box!=region || mode=="lost") wrongTarget=true;
                samples++;
                if (mode is "outside" or "initial") return null;
                var stamp=new SKBitmap(4,4,SKColorType.Bgra8888,SKAlphaType.Premul);
                stamp.Erase(mode=="first" ? SKColors.Lime : SKColors.Magenta);
                return (mode=="first" ? new PixelPoint(3,2) : new PixelPoint(9,7),stamp);
            };
            Task<SKBitmap?> Read(CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                reads++;
                var frame=MotionList(across,origin,animation:animated?2:0);
                if (mode=="lost") frame.Erase(SKColors.DarkSlateGray);
                if (animated && phase==0)
                {
                    // Occlusion arrives after the first visibility check. The
                    // data would match the next 40 rows if it were committed.
                    obscured=true;
                    frame.SetPixel(6,137,SKColors.Magenta);
                }
                return Task.FromResult<SKBitmap?>(frame);
            }
            testCaptureOutput=png=>
            {
                using var saved=SKBitmap.Decode(png);
                using var expected=MotionList(across,0,241);
                if (!SameScrollPixels(saved,expected)) throw new IOException("Wrong keyboard output");
                copies++;
                return Task.CompletedTask;
            };
            scrollRecognitionFixture=(owner,pixels)=>
            {
                using var expected=MotionList(across,0,241);
                if (!SameScrollPixels(pixels,expected)) throw new IOException("Wrong keyboard OCR input");
                recognitions++;
                return Task.FromResult(true);
            };
            var operation=ScrollToolbar.RunSession(session,area,region,area.Size,1,across,null,null,token,Read,
                guard:visibility,virtualWheel:Wheel);
            var bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
            T Find<T>(string name) where T:Control =>
                bar.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            var auto=Find<CheckBox>("auto");
            var done=Find<Button>("done");
            var status=Find<TextBlock>("dimensions");
            string? Feedback() => Avalonia.Automation.AutomationProperties.GetHelpText(status);
            var menu=bar.GetVisualDescendants().OfType<StackPanel>().Single(p=>p.ContextMenu!=null &&
                p.Children.Contains(done)).ContextMenu!;
            var trim=menu.ItemsSource!.OfType<MenuItem>().Single(i=>i.Header as string=="反向滚动时裁去末端");
            var include=menu.ItemsSource!.OfType<MenuItem>().Single(i=>i.Header as string=="长图保留一个鼠标指针");
            static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            static bool Press(Control c,Key key,KeyModifiers mods=0)
            {
                var ev=new KeyEventArgs { Key=key,KeyModifiers=mods,RoutedEvent=InputElement.KeyDownEvent };
                c.RaiseEvent(ev);
                return ev.Handled;
            }
            async Task Wait(Func<bool> condition,string label)
            {
                for(int n=0;n<260 && !condition();n++) await Task.Delay(20,token);
                if (!condition()) throw new IOException($"{id} {label}: {Feedback()}, {session.Position}/{session.Length}, "+
                    $"reads={reads} steps={directions.Count} samples={samples} visible={bar.IsVisible} enabled={done.IsEnabled}");
            }
            void Next()
            {
                var button=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="下一帧");
                if (button.IsVisible) Click(button);
            }
            async Task Move(int to,int position,int length)
            {
                int before=reads;
                origin=to;
                Next();
                await Wait(()=>bar.IsVisible && done.IsEnabled && reads>before &&
                    session.Position==position && session.Length==length,"move "+to);
            }
            void Verify(int firstRow,int length,string step)
            {
                using var result=session.Finish();
                using var expected=MotionList(across,firstRow,length);
                Check(SameScrollPixels(result,expected),"F06-08 "+id+" "+step+" fixed ends and body exact");
            }
            try
            {
                if (id is "trim-v" or "trim-h")
                {
                    await Move(40,40,241);
                    Verify(0,241,"retreat 40 before setting change");
                    trim.IsChecked=true;
                    await Move(16,16,177);
                    Verify(0,177,"cut 64 at an interior point");
                    await Move(-24,0,201);
                    Verify(-24,201,"cross leading edge during trim");
                    await Move(16,40,201);
                    Verify(-24,201,"return to covered rows");
                    await Move(56,80,241);
                    Verify(-24,241,"regrow across trailing edge");
                    Check(!LongCaptureSettings.Read(Portable.Data).LongTrimReverse,"F06-08 transient option not persisted");
                    Click(done);
                    using var result=await operation.WaitAsync(token);
                    using var expected=MotionList(across,-24,241);
                    Check(SameScrollPixels(result,expected),"F06-08 "+id+" delivered exact rows");
                }
                else if (animated)
                {
                    origin=40;
                    Next();
                    await Wait(()=>bar.IsVisible && Feedback()?.Contains("遮挡")==true,"late obstruction");
                    using(var retained=session.Finish())
                        Check(reads==1 && SameScrollPixels(retained,first),"F06-09 late centre obstruction rejects a matching but contaminated frame");
                    phase=1;
                    obscured=false;
                    await Move(40,40,201);
                    Click(done);
                    using var result=await operation.WaitAsync(token);
                    using var expected=MotionList(across,0,201);
                    bool clean=result is { Width:96,Height:201 } &&
                        Enumerable.Range(0,201).All(y=>Enumerable.Range(0,80).All(x=>result.GetPixel(x,y)==expected.GetPixel(x,y)));
                    Check(clean && result!.GetPixel(90,26)==SKColors.Gold && result.GetPixel(90,170)==SKColors.Black,
                        "F06-09 dynamic sidebar survives, no poisoned row or displacement in recovered list");
                }
                else if (automatic)
                {
                    await Wait(()=>Feedback()?.Contains("重新读取")==true,"pending repaint");
                    mode="recover";
                    Press(done,Key.A);
                    await Wait(()=>directions.Count>0 && auto.IsChecked==false,"three sent events after recovery");
                    Check(directions.Count==3 && Feedback()?.Contains("连续未变")==true,
                        "F06-07 "+id+" recovery before the first wheel event never counts as an idle step");
                    mode="rollback";
                    Press(done,Key.A);
                    await Wait(()=>directions.Count>3 && auto.IsChecked==false,"transient reversal");
                    Check(directions.Count==7 && directions.All(d=>d==(across,1)) &&
                        session.Position==40 && session.Length==241 && Feedback()?.Contains("连续未变")==true,
                        "F06-07 "+id+" within-range rollback keeps wheel direction until three stationary frames");
                    Press(done,Key.A);
                    Press(done,Key.A);
                    Check(cycles==3 && !auto.IsChecked.GetValueOrDefault() && directions.Count==7,
                        "F06-07 "+id+" pause cancels an unissued wheel step");
                    trim.IsChecked=true;
                    mode="trim";
                    Press(done,Key.A);
                    await Wait(()=>directions.Count>7 && auto.IsChecked==false,"stop after shortening");
                    Check(directions.Count==8 && Feedback()?.Contains("裁去")==true && session.Length==181 &&
                        session.Position==20,"F06-07 "+id+" actual shortening immediately stops auto");
                    Click(done);
                    using var result=await operation.WaitAsync(token);
                    using var expected=MotionList(across,0,181);
                    Check(SameScrollPixels(result,expected),"F06-07 "+id+" preserved header and footer after stopped wheel");
                }
                else if (pointer)
                {
                    int start=0,length=161;
                    if (id=="fresh-pointer")
                    {
                        mode="fresh";
                        Click(Find<Button>("restart"));
                        await Wait(()=>done.IsEnabled && reads==1 && Feedback()=="已从当前画面重新开始","restart stamp");
                    }
                    else
                    {
                        mode="first";
                        await Move(40,40,241);
                        mode="second";
                        await Move(0,0,241);
                        if (!portal)
                        {
                            mode="lost";
                            await Wait(()=>Feedback()?.Contains("重新读取")==true,"unmatched pointer");
                        }
                        mode="outside";
                        await Move(-40,0,281);
                        start=-40;
                        length=281;
                    }
                    Click(done);
                    using var result=await operation.WaitAsync(token);
                    using var expected=MotionList(across,start,length);
                    if (portal)
                    {
                        Check(!include.IsVisible && samples==0 && SameScrollPixels(result,expected),
                            "F06-11 portal cannot provide a cursor, no native sampling or synthetic stamps");
                    }
                    else
                    {
                        int left=9-(across?start:0), top=7-(across?0:start);
                        for(int y=0;y<4;y++)
                            for(int x=0;x<4;x++) expected.SetPixel(left+x,top+y,SKColors.Magenta);
                        Check(!wrongTarget && samples>=(id=="fresh-pointer"?1:3) && SameScrollPixels(result,expected),
                            "F06-11 "+id+" only the latest accepted sample is drawn, including reverse prepend or immediate finish");
                    }
                }
                else
                {
                    var ctrl=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control;
                    var other=new Button { Content="target" };
                    var doc=new Window { Width=210,Height=100,Content=other,Title="模拟滚动目标" };
                    try
                    {
                        doc.Show();
                        doc.Activate();
                        other.Focus();
                        await Wait(()=>other.IsKeyboardFocusWithin,"target focus");
                        bool received=false;
                        other.KeyDown+=(_,e)=>received=e.Key==Key.C && e.KeyModifiers==ctrl;
                        Press(other,Key.C,ctrl);
                        Check(received && done.IsEnabled && !operation.IsCompleted && copies==0,
                            "F06-12 "+id+" focused target retains its own Ctrl/Cmd+C");
                    }
                    finally { doc.Close(); }
                    bar.Activate();
                    done.Focus();
                    await Wait(()=>done.IsKeyboardFocusWithin,"controller focus");
                    if (id=="keys-off")
                    {
                        (Key Key,KeyModifiers Mods)[] keys=[(Key.L,0),(Key.C,KeyModifiers.Shift),(Key.C,ctrl),
                            (Key.S,ctrl),(Key.T,ctrl),(Key.S,ctrl|KeyModifiers.Shift)];
                        foreach(var k in keys)
                            Check(!Press(done,k.Key,k.Mods) && done.IsEnabled && done.IsKeyboardFocusWithin && !operation.IsCompleted,
                                $"F06-12 disabled focused {k.Mods}+{k.Key} not consumed");
                        Click(Find<Button>("closeLong"));
                        using var result=await operation.WaitAsync(token);
                        Check(result==null && pinEditor==null && copies==0 && recognitions==0 && pins.Count==0 &&
                            !File.Exists(Path.Combine(Root,"key-output.png")),"F06-12 disabled actions never dispatched");
                    }
                    else if (id=="keys-on")
                    {
                        Check(Press(done,Key.C,KeyModifiers.Shift),"F06-12 focused Shift+C");
                        await Wait(()=>recognitions==1 && done.IsEnabled,"recognition");
                        var save=Find<Button>("saveLong");
                        save.Focus();
                        await Wait(()=>save.IsKeyboardFocusWithin,"save button focus");
                        Check(Press(save,Key.S,ctrl),"F06-12 focused Ctrl/Cmd+S");
                        await Wait(()=>pinEditor is { IsVisible:true },"save dialog");
                        Click(pinEditor!.CancelExport);
                        await Wait(()=>pinEditor==null && save.IsKeyboardFocusWithin && done.IsEnabled,"return from dialog");
                        Check(Press(save,Key.S,ctrl|KeyModifiers.Shift),"F06-12 focused Ctrl/Cmd+Shift+S");
                        using var result=await operation.WaitAsync(token);
                        using var saved=SKBitmap.Decode(Path.Combine(Root,"key-output.png"));
                        using var expected=MotionList(across,0,241);
                        Check(result==null && !bar.IsVisible && SameScrollPixels(saved,expected),
                            "F06-12 restored focus after cancel dispatches only quick save");
                    }
                    else
                    {
                        Check(Press(done,Key.C,ctrl),"F06-12 focused Ctrl/Cmd+C");
                        await Wait(()=>operation.IsCompleted || done.IsEnabled,"copy completion");
                        if (!operation.IsCompleted && copies==0) throw new IOException("Copy rejected: "+Feedback());
                        using var result=await operation.WaitAsync(token);
                        Check(copies==1 && result==null && !bar.IsVisible && !IsVisible,
                            "F06-12 focused copy exactly once without waking the workbench");
                    }
                }
            }
            finally
            {
                if (pinEditor is { IsVisible:true }) pinEditor.Close();
                if (bar.IsVisible) bar.Close();
                ScrollPointer.SyntheticPointer=null;
                testCaptureOutput=null;
                scrollRecognitionFixture=null;
            }
        }
    }
}
#endif
