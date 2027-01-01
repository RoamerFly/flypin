#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Synthetic, silent media only. Six vertical black/white bands encode
    // the zero-based frame number. No capture worker, desktop or file picker.
    internal async Task CheckClipKeys(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || editingVideo || capturing || IsVisible || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected an isolated clip editor");
        string[] all=["keys","entry","trim","accent","overlay","banner"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_CLIP_KEYS")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unknown or repeated clip branch");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(31));
        var token=timeout.Token;
        var tool=Path.Combine(AppContext.BaseDirectory,"env","bin",OperatingSystem.IsWindows()?"ffmpeg.exe":"ffmpeg");
        if (!File.Exists(tool)) throw new IOException("Missing bundled FFmpeg");
        async Task Media(params string[] args)
        {
            var info=new ProcessStartInfo(tool) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file"} };
            info.Environment.Remove("FFREPORT");
            foreach (var arg in args) info.ArgumentList.Add(arg);
            if (!await VideoExport.Encode(info,token)) throw new IOException("Synthetic clip processing failed: "+args[^1]);
        }
        var session=Directory.CreateDirectory(Path.Combine(Root,".FlyPin-"+Guid.NewGuid().ToString("N"))).FullName;
        string raw=Path.Combine(Root,"frames.gray"), clip=Path.Combine(session,"clip-000000-0000000048.mkv");
        string external=Path.Combine(Root,"external.mp4"), movie=Path.Combine(Root,"trim.mp4");
        const int width=192,height=108,stride=width*height;
        var frames=new byte[48*stride];
        for (int i=0;i<frames.Length;i++)
            frames[i]=((i/stride) & (1<<(i%width/32)))==0 ? (byte)24 : (byte)232;
        await File.WriteAllBytesAsync(raw,frames,token);
        await Media("-f","rawvideo","-pixel_format","gray","-video_size","192x108","-framerate","12","-i",raw,
            "-an","-c:v","ffv1","-pix_fmt","yuv420p",clip);
        var draft=new RecordingDraft(session,new PixelSize(width,height),48,false,false);
        async Task<VideoExportDialog> Opened(Task editing)
        {
            while (!editing.IsCompleted)
            {
                if (app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible) is { } editor)
                {
                    await editor.ClipReady(token);
                    return editor;
                }
                await Task.Delay(25,token);
            }
            await editing;
            throw new IOException("Expected clip editor: "+Message.Text);
        }
        Show();
        try
        {
            if (routes.Contains("keys") || routes.Contains("trim"))
            {
                var editing=EditStoppedRecording(draft);
                var editor=await Opened(editing);
                try
                {
                    if (routes.Contains("keys")) await editor.ClipKeys(token);
                    if (routes.Contains("trim")) await editor.ClipTrim(movie,token);
                }
                finally { editor.CloseClipFixture(); }
                var saved=await editing.WaitAsync(token);
                if (routes.Contains("trim"))
                {
                    Check(saved==movie && !editingVideo && File.Exists(movie),"F09-20 trimmed clip returned to owner");
                    string decoded=Path.Combine(Root,"decoded.gray");
                    await Media("-i",movie,"-map","0:v:0","-an","-fps_mode","passthrough","-pix_fmt","gray",
                        "-f","rawvideo",decoded);
                    var output=await File.ReadAllBytesAsync(decoded,token);
                    var ids=Enumerable.Range(0,output.Length/stride).Select(i=>
                        ReadClipNumber(bit=>output[i*stride+height/2*width+bit*32+16])).ToArray();
                    var proof=await VideoPreview.ReadAsync(movie,0,token);
                    using (proof.Bitmap)
                        Check(output.Length==24*stride && ids.SequenceEqual(Enumerable.Range(12,24)) &&
                            proof.FrameRate is >=17.99 and <=18.01 && Math.Abs(proof.DurationSeconds-24d/18)<.012,
                            $"F09-20 trimmed MP4 decoded frames {string.Join(",",ids)} at {proof.FrameRate}fps for {proof.DurationSeconds}s");
                }
            }
            if (routes.Contains("banner"))
            {
                var editing=EditStoppedRecording(draft);
                var editor=await Opened(editing);
                try
                {
                    var frame=editor.GetVisualDescendants().OfType<Image>().Single(image=>image.Name=="framePreview");
                    var output=editor.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="export");
                    Check(RecordingHeaderMatches(editor,"剪辑录屏",680,500) && editor.Title=="剪辑录屏" &&
                        Math.Abs(editor.ClientSize.Height-541)<1.6 && frame.Source!=null && frame.IsEffectivelyVisible &&
                        frame.TranslatePoint(default,editor) is { Y:>41 } && output.IsEffectivelyVisible &&
                        output.TranslatePoint(default,editor) is { Y:>480 and <510 } && output.IsEffectivelyEnabled,
                        "F09-19 41px title above 680x500 session editor with live preview and export");
                    await Snap(editor,"clip-banner");
                }
                finally { editor.CloseClipFixture(); }
                await editing.WaitAsync(token);
            }
            if (routes.Contains("overlay"))
            {
                var editing=EditStoppedRecording(draft);
                var editor=await Opened(editing);
                try { await editor.CheckClipOverlay(token); }
                finally { editor.CloseClipFixture(); }
                await editing.WaitAsync(token);
            }
            if (routes.Contains("accent"))
            {
                var editing=EditStoppedRecording(draft);
                var editor=await Opened(editing);
                try
                {
                    await editor.CheckClipAccent(token);
                    await Snap(editor,"clip-appearance");
                }
                finally { editor.CloseClipFixture(); }
                await editing.WaitAsync(token);
            }
            if (routes.Contains("entry"))
            {
                await Media("-i",clip,"-an","-c:v","libx264","-pix_fmt","yuv420p",external);
                var editing=EditStoppedRecording(draft);
                var editor=await Opened(editing);
                await EditVideoAsync(external).WaitAsync(token);
                Check(app.Windows.OfType<VideoExportDialog>().Count(w=>w.IsVisible)==1 && editingVideo &&
                    editor.IsSessionOnly(draft),"F09-19 current session is isolated from external video commands");
                await Snap(editor,"clip-session");
                await editor.CheckDiscardRoute(token);
                Check(await editing.WaitAsync(token)==null && editor.Discarded && !editingVideo && editor.LastExport==null,
                    "F09-19 discard explicitly confirmed, no new output");
                var externalEdit=EditVideoAsync(external);
                var separate=await Opened(externalEdit);
                bool blocked=false;
                try { await EditStoppedRecording(draft).WaitAsync(token); }
                catch (IOException) { blocked=true; }
                Check(blocked && app.Windows.OfType<VideoExportDialog>().Count(w=>w.IsVisible)==1 &&
                    separate.IsExternalOnly(external),"F09-19 local MP4 remains a separate editor, no live draft replacement");
                separate.Close();
                await externalEdit.WaitAsync(token);
                Check(!editingVideo && !separate.Discarded && !separate.IsVisible && File.Exists(external) &&
                    File.Exists(clip),"F09-19 closing external file never discards a recording or removes source media");
            }
        }
        finally { Hide(); }
    }

    private static int ReadClipNumber(Func<int,byte> sample)
    {
        int frame=0;
        for (int bit=0;bit<6;bit++)
        {
            byte value=sample(bit);
            if (value>=192) frame|=1<<bit;
            else if (value>64) throw new IOException($"Unrecognizable frame marker {bit}: {value}");
        }
        return frame;
    }

    private sealed partial class VideoExportDialog
    {
        internal async Task CheckClipAccent(CancellationToken token)
        {
            await Task.Delay(100,token);
            if (Application.Current?.TryGetResource("FlyPinMint",ActualThemeVariant,out var mint)!=true ||
                mint is not Avalonia.Media.ISolidColorBrush expected || export.Background is not Avalonia.Media.ISolidColorBrush actual)
                throw new IOException("Missing clip export brush");
            Check(actual.Color==expected.Color && !export.Classes.Contains("accent") && export.IsEffectivelyEnabled,
                $"F09-19 session export background {actual.Color}, theme {expected.Color}");
        }
        internal async Task ClipReady(CancellationToken token)
        {
            await pending.WaitAsync(token);
            UpdateLayout();
            if (preview.Source==null || !cursor.IsEnabled || cursor.Bounds.Width<300)
                throw new IOException("Clip not ready: "+frameStatus.Text+" "+cursor.Bounds);
        }

        internal void CloseClipFixture()
        {
            if (!IsVisible) return;
            Discarded=true;
            Close(false);
        }

        private static void PressClip(Button button)
        {
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible)
                throw new IOException("Unavailable clip action: "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        internal bool IsSessionOnly(RecordingDraft session) =>
            draft==session && Title=="剪辑录屏" && Width==680 && Height==541 && MinWidth==565 && MinHeight==438 &&
            RecordingHeaderMatches(this,"剪辑录屏",680,500) &&
            WindowStartupLocation==WindowStartupLocation.CenterScreen && preview.Name=="framePreview" &&
            dismiss.Content as string=="放弃录制" && export.Content as string=="导出文件…" &&
            cursor.Name=="playhead" && AutomationProperties.GetName(cursor)=="预览帧与保留范围" &&
            this.GetVisualDescendants().OfType<Button>().All(b=>b.Content as string is not ("更换视频…" or "刷新预览")) &&
            this.GetVisualDescendants().OfType<ComboBox>().SequenceEqual(new[]{speed});

        internal bool IsExternalOnly(string file) =>
            draft==null && path==file && Title=="录屏剪辑与导出" && dismiss.Content as string=="关闭" &&
            new[]{"更换视频…","刷新预览"}.All(c=>this.GetVisualDescendants().OfType<Button>()
                .Any(b=>b.Content as string==c && b.IsEffectivelyVisible && b.IsEffectivelyEnabled));

        internal async Task CheckDiscardRoute(CancellationToken token)
        {
            async Task Reply(string action)
            {
                Window? prompt;
                while ((prompt=OwnedWindows.SingleOrDefault(w=>w.IsVisible))==null)
                    await Task.Delay(25,token);
                prompt.UpdateLayout();
                Check(prompt.Title=="剪辑录屏" && !Discarded && IsVisible &&
                    prompt.GetVisualDescendants().OfType<Button>().Any(b=>b.Content as string=="是" && b.IsDefault && !b.IsCancel) &&
                    prompt.GetVisualDescendants().OfType<Button>().Any(b=>b.Content as string=="否" && b.IsCancel && !b.IsDefault) &&
                    prompt.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="放弃此次录制？"),
                    "F09-19 confirmation before "+action);
                PressClip(prompt.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==action));
                while (confirming) await Task.Delay(25,token);
            }
            // V already checked cancelling the button. Here close via the
            // window first, then actually accept the separate discard action.
            Close();
            await Reply("否");
            Check(IsVisible && preview.Source!=null && !Discarded && dismiss.IsEffectivelyEnabled,
                "F09-19 title close cancelled, same session preview available");
            PressClip(dismiss);
            await Reply("是");
        }

        private void ClipState(int frame,int first,int last,string step)
        {
            static string Sec(double frames)=>(frames/12).ToString("0.00")+" 秒";
            double stop=string.IsNullOrEmpty(end.Text)?duration:ParseSeconds(end.Text);
            string position=$"预览  {Sec(frame)}    第 {frame+1} / 48 帧";
            double rate=speed.SelectedIndex switch { 2=>1, 3=>1.5, 4=>2, _=>throw new IOException("Unexpected rate") };
            string range=$"保留 {Sec(first)} 至 {Sec(last+1)}     导出时长 {Sec((last-first+1)/rate)}";
            Check(Math.Abs(cursor.Value*12-frame)<.00001 && Math.Abs(ParseSeconds(start.Text)*12-first)<.00001 &&
                Math.Abs(stop*12-last-1)<.00001 && time.Text==position && selection.Text==range,
                $"{step} expected frame {frame}, inclusive {first}..{last}, got {time.Text} / {selection.Text}");
        }

        private async Task ClipPixels(int expected,string label,CancellationToken token)
        {
            await pending.WaitAsync(token);
            using var image=new MemoryStream();
            (shown ?? throw new IOException("Preview unavailable: "+frameStatus.Text)).Save(image,new PngBitmapEncoderOptions());
            using var pixels=SKBitmap.Decode(image.ToArray()) ?? throw new IOException("Preview unreadable");
            int number=ReadClipNumber(bit=>pixels.GetPixel(pixels.Width*(2*bit+1)/12,pixels.Height/2).Green);
            Check(number==expected,$"{label} decoded preview frame {number}, expected {expected}");
        }

        internal async Task ClipKeys(CancellationToken token)
        {
            // 5aa87bb RecordingRange.cs:115-132 moves in source frames,
            // even when export speed changes. Include both overshoots.
            (Key Key,int Target)[] route=[(Key.Right,1),(Key.Left,0),(Key.Left,0),(Key.PageUp,0),
                (Key.PageDown,12),(Key.Right,13),(Key.PageUp,1),(Key.PageUp,0),(Key.End,47),
                (Key.Right,47),(Key.PageDown,47),(Key.Left,46),(Key.PageDown,47),(Key.PageUp,35),(Key.Home,0)];
            foreach (int choice in new[]{2,4})
            {
                speed.SelectedIndex=choice;
                cursor.Focus();
                string label="F09-21 "+(choice==2?"1x":"2x");
                foreach (var (key,frame) in route)
                {
                    var e=new KeyEventArgs { Key=key,RoutedEvent=InputElement.KeyDownEvent };
                    cursor.RaiseEvent(e);
                    if (!e.Handled) throw new IOException("Unhandled "+key);
                    ClipState(frame,0,47,label+" "+key);
                    if (frame is 12 or 35 || key==Key.End) await ClipPixels(frame,label,token);
                }
            }
        }

        internal async Task ClipTrim(string output,CancellationToken token)
        {
            speed.SelectedIndex=2;
            UpdateLayout();
            using var pointer=new Pointer(903,PointerType.Mouse,true);
            var root=cursor.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached timeline");
            int X(int frame)=>11+(int)Math.Round(frame/47d*(cursor.Bounds.Width-22));
            int y=(int)(cursor.Bounds.Height/2);
            void Drag(int from,int to,bool lower=true,int offset=0)
            {
                Point At(int frame,int dx)=>cursor.TranslatePoint(new Point(X(frame)+dx,y+(lower?7:0)),root)!.Value;
                cursor.RaiseEvent(new PointerPressedEventArgs(cursor,pointer,root,At(from,offset),1,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                cursor.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,cursor,pointer,root,At(to,0),2,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                cursor.RaiseEvent(new PointerReleasedEventArgs(cursor,pointer,root,At(to,0),3,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
            }
            Drag(0,6);
            ClipState(6,6,47,"F09-20 drag start");
            Drag(47,31);
            ClipState(31,6,31,"F09-20 drag end");
            Drag(20,22);
            ClipState(22,6,31,"F09-20 lower track outside either handle seeks only");
            using (var ruler=new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(cursor.Bounds.Width),2*y)))
            {
                using (var dc=ruler.CreateDrawingContext()) cursor.Render(dc);
                var file=Path.Combine(Root,"clip-ruler.png");
                ruler.Save(file,new PngBitmapEncoderOptions());
                using var pixels=SKBitmap.Decode(file);
                var mint=new SKColor(ActualThemeVariant==ThemeVariant.Dark ? 0xff7ceec0u : 0xff14684fu);
                var track=new SKColor(0xff34534f);
                Check(y==15 && pixels.GetPixel(X(2),y)==track && pixels.GetPixel(X(39),y)==track &&
                    pixels.GetPixel(X(16),y)==mint && pixels.GetPixel(X(22),y)==SKColors.White &&
                    pixels.GetPixel(X(6),y+7)==mint && pixels.GetPixel(X(31),y+7)==mint,
                    "F09-20 decoded unselected and retained track, both lower grips and white playhead");
            }
            Drag(6,40);
            ClipState(31,31,31,"F09-20 crossing clamps to one frame");
            Drag(31,39);
            ClipState(39,31,39,"F09-20 coincident grips centre chooses end");
            Drag(39,1);
            ClipState(31,31,31,"F09-20 end clamps to start");
            Drag(31,10,offset:-1);
            ClipState(10,10,31,"F09-20 left side reopens start");
            Drag(40,40,false);
            PressClip(startHere);
            ClipState(40,40,40,"F09-20 explicit start past end");
            Drag(12,12,false);
            PressClip(endHere);
            ClipState(12,12,12,"F09-20 explicit end before start");
            PressClip(reset);
            ClipState(12,0,47,"F09-20 reset range retains playhead");
            PressClip(startHere);
            await ClipPixels(12,"F09-20 start",token);
            Drag(35,35,false);
            PressClip(endHere);
            speed.SelectedIndex=3;
            ClipState(35,12,35,"F09-20 explicit marks at 1.5x");
            await ClipPixels(35,"F09-20 end",token);
            await Export(output).WaitAsync(token);
            if (LastExport!=output) throw new IOException("Cannot export trim: "+feedback.Text);
        }
    }
}
#endif
