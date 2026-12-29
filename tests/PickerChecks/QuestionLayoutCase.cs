#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckQuestionLayout(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Root,"env","data") || canReactivate || IsVisible ||
            source!=null || tray!=null || registered.Count!=0) throw new IOException("Isolated host required");
        string[] all=["frame","history","overlap"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_QUESTION_LAYOUT")?.Split(',') ?? all;
        if (routes.Except(all).Any()) throw new IOException("Unknown question layout branch");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var chat=new QuestionWindow(this);
        try
        {
            chat.Show();
            await InkUndoCase.Until(()=>chat.IsVisible && chat.Bounds.Height>300,"chat attached",limit.Token);
            await chat.InspectQuestionLayout(routes,limit.Token);
            Check(app.Windows.All(w=>!w.IsVisible || w==chat),"question layout: no extra dialog");
        }
        finally { chat.Close(); }
    }
}

public partial class QuestionWindow
{
    internal async Task InspectQuestionLayout(string[] cases,CancellationToken stop)
    {
        Rect Box(Control control)=>new(control.TranslatePoint(default,this) ??
            throw new IOException("Detached "+control.Name),control.Bounds.Size);
        static bool Near(double a,double b)=>Math.Abs(a-b)<=1.6;
        void Frame(string state)
        {
            var shared=Box(SharedRules);
            var messages=Box(Transcript);
            var input=Box(Draft);
            var send=Box(Send);
            Check(Near(shared.Top,89) && Near(shared.Height,52) && Near(input.Height,48) &&
                Near(ClientSize.Height-input.Bottom,57) && Near(ClientSize.Height-send.Bottom,19) &&
                Box(Connect).Bottom<shared.Top && shared.Bottom<messages.Top && messages.Bottom<=Box(Status).Top &&
                Box(AttachmentRow).Bottom<=input.Top && input.Bottom<send.Top && Box(Again).Right<send.Left &&
                send.Right<=ClientSize.Width && SharedRules.IsEffectivelyEnabled && Draft.IsEffectivelyEnabled,
                $"F08-12 {state} rules={shared} history={messages} draft={input} send={send} client={ClientSize}");
        }
        if (cases.Contains("frame"))
        {
            await Snap(this,"chat-first");
            Check(Topmost && Near(ClientSize.Width,520) && Near(ClientSize.Height,630) &&
                MinWidth==385 && MinHeight==450 && SharedRules.MaxLength==4000 && Draft.MaxLength==8000,
                "F08-12 520x630 topmost, minimum 385x450 with both inline fields");
            Frame("first");
            PixelRect[] areas=[new(-1220,0,1220,880),new(0,24,1440,852)];
            var seam=new PixelRect(-512,100,520,630);
            Check(ChatPlacement(seam,24,true,areas,areas[1])==null &&
                ChatPlacement(new(-1219,-23,520,630),24,true,areas,areas[1])==null &&
                ChatPlacement(new(130,-30,520,630),24,true,areas,areas[1])==new PixelRect(920,24,520,630) &&
                ChatPlacement(seam,24,false,areas,new(-455,40,440,480))==new PixelRect(-455,40,440,480),
                "F08-12 crossing monitors and one visible title pixel preserve position, hidden title returns to pointer work area");
            Width=385; Height=450;
            await InkUndoCase.Until(()=>Near(ClientSize.Width,385) && Near(ClientSize.Height,450),"minimum size",stop);
            await Snap(this,"chat-small");
            Frame("minimum");
        }
        if (cases.Contains("overlap"))
        {
            var other = new Window { Width=204,Height=120,WindowDecorations=WindowDecorations.None,
                WindowStartupLocation=WindowStartupLocation.Manual,Title="FlyPin chat overlap fixture",
                Content=new Border { Background=Avalonia.Media.Brushes.Firebrick } };
            try
            {
                if (!DesktopCapture.UsesPortal)
                {
                    var center=this.PointToScreen(new Point(Bounds.Width/2,Bounds.Height/2));
                    other.Position=new PixelPoint(center.X-80,center.Y-48);
                }
                other.Show();
                other.Activate();
                await InkUndoCase.Until(()=>other.IsVisible && other.Bounds.Width>0,"overlap fixture",stop);
                await Task.Delay(100,stop);
                if (DesktopCapture.UsesPortal)
                    Check(Topmost && IsVisible && !other.Topmost && other.IsVisible,
                        "F08-12 Wayland checks client state only; compositor stacking unknown");
                else
                {
                    PixelRect Area(Window item)=>new(item.PointToScreen(default),
                        PixelSize.FromSize(item.Bounds.Size,item.RenderScaling));
                    bool Above()
                    {
                        var common=Area(this).Intersect(Area(other));
                        return common.Width>25 && common.Height>25 && DesktopCapture.FixtureAbove(this,other,
                            new PixelPoint(common.X+common.Width/2,common.Y+common.Height/2));
                    }
                    await InkUndoCase.Until(Above,"chat above overlap fixture",stop);
                    Check(Topmost && !other.Topmost && Above(),"F08-12 topmost chat stays over an activated ordinary fixture");
                }
            }
            finally { other.Close(); }
        }
        if (!cases.Contains("history")) return;
        Draft.Text="未发出的追问";
        static Bitmap Thumb(int w,int h,SKColor color)
        {
            using var sample=new SKBitmap(w,h);
            sample.Erase(color);
            using var data=HistoryThumbnail(sample);
            using var stream=data.AsStream();
            return new Bitmap(stream);
        }
        using var first=Thumb(600,300,SKColors.Teal);
        using var second=Thumb(140,1100,SKColors.Gold);
        const string prompt="这张图的重点是什么？";
        const string prefix="我  ·  1 张图\n"+prompt+"\n\n回答\n";
        for (int i=0;i<5;i++)
        {
            Transcript.Begin("我  ·  1 张图",prompt,[i%2==0 ? first : second]);
            DisplayTurn(prefix+"第 "+(i+1)+" 次回答。\n\n",true);
        }
        await Snap(this,"chat-recent");
        var anchor=Box(Draft);
        var rows=(StackPanel)Transcript.Content!;
        var cards=rows.Children.OfType<Border>().ToArray();
        var thumbs=rows.GetVisualDescendants().OfType<Image>().Where(c=>c.Name=="screenshotThumbnail").ToArray();
        Check(cards.Length==10 && thumbs.Length==5 && first.PixelSize==new PixelSize(256,128) &&
            second.PixelSize==new PixelSize(140,140) && thumbs.All(t=>t.Bounds.Height>15 && t.Bounds.Height<=129) &&
            cards.Select((b,i)=>i%2==0 ? b.Name=="questionBubble" && Near(b.Bounds.Right,rows.Bounds.Width) :
                b.Name=="answerBubble" && Near(b.Bounds.Left,0)).All(b=>b),
            "F08-13 five sent thumbnails with 256px size cap and 128px display cap, right questions and left answers");
        double recent=Transcript.Offset.Y;
        Transcript.Offset=default;
        await Snap(this,"chat-earliest");
        Check(recent>0 && Near(Transcript.Offset.Y,0) && Box(Draft)==anchor && Box(thumbs[0]).Top>=Box(Transcript).Top &&
            Box(thumbs[0]).Top<Box(Transcript).Bottom && Draft.Text=="未发出的追问",
            $"F08-13 scroll from {recent} to {Transcript.Offset.Y}, visible={Box(Transcript)} range={Transcript.Extent} "+
            $"viewport={Transcript.Viewport} first={Box(thumbs[0])} draft={Box(Draft)} was={anchor}");
        Latest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await InkUndoCase.Until(()=>Near(Transcript.Offset.Y,recent),"return to newest reply",stop);
        Transcript.ShowError("本地模拟错误");
        await Snap(this,"chat-error");
        Check(rows.Children[^1] is Border { Name:"errorBubble", HorizontalAlignment:HorizontalAlignment.Left } error &&
            Near(error.Bounds.Left,0) && Box(Draft)==anchor && Draft.Text=="未发出的追问",
            "F08-13 latest scroll and left error leave composer fixed");
    }
}
#endif
