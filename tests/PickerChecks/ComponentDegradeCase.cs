#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// The ordinary portable trees live under an explicit temporary staging
// directory. Inspect their manifests in place. Nothing in them is executed,
// restored or written by this test.
public partial class SaveWindow
{
    internal async Task CheckComponentDegrade(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || source!=null || testCaptureSource!=null || testCaptureOutput!=null ||
            repairFixtureRoot!=null || testMediaSelection!=null || testRepairSelection!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh private Windows test desktop required");
        string[] all=["ffmpeg","recorder"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_COMPONENT_DEGRADE")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected ffmpeg,recorder");
        string staging=Environment.GetEnvironmentVariable("FLYPIN_COMPONENT_TEST_ROOT") ??
            throw new ArgumentException("FLYPIN_COMPONENT_TEST_ROOT must name the temporary portable copies");
        if (!Path.IsPathFullyQualified(staging) ||
            !Path.GetFullPath(staging).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))+
                Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use temporary portable copies");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=deadline.Token;
        Window? Visible(string title)=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
        async Task Wait(Func<bool> ready,string label)
        {
            for (int i=0;i<430 && !ready();i++) await Task.Delay(20,token);
            if (!ready()) throw new IOException($"{label}: {Message.Text} {pinEditor?.Message.Text} "+
                string.Join(" / ",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
        }
        async Task Click(Window window,Button button)
        {
            await Wait(()=>button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds.Width>0 && button.Bounds.Height>0,"button "+button.Tag);
            var middle=button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
            var origin=window.PointToScreen(default);
            int point=(middle.X-origin.X)|((middle.Y-origin.Y)<<16);
            RegionPicker.ReleasePost(window,0x200,0,point);
            await Task.Delay(65,token);
            RegionPicker.ReleasePost(window,0x201,1,point);
            RegionPicker.ReleasePost(window,0x202,0,point);
        }
        int copies=0,handoffs=0;
        testCaptureOutput=_=> { copies++; return Task.CompletedTask; };
        testRepairSelection=(_,_,_)=>
        {
            handoffs++;
            throw new IOException("Unexpected recording handoff. No recorder may start.");
        };
        foreach (string route in routes)
        {
            string package=Path.Combine(staging,route);
            if (routes.Length==1 && File.Exists(Path.Combine(staging,"FlyPin.exe"))) package=staging;
            for (var dir=new DirectoryInfo(package);dir!=null;dir=dir.Parent)
                if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Missing or redirected fixture directory");
            const string encoder="env/bin/ffmpeg.exe", worker="env/recorder/FlyPin.Recording.exe";
            string missing=route=="ffmpeg" ? encoder : worker;
            string feature=route=="ffmpeg" ? "录屏与视频导出" : "录屏与音频";
            string data=Path.Combine(package,"env","data");
            if (!File.Exists(Path.Combine(package,"FlyPin.exe")) ||
                !File.Exists(Path.Combine(package,"env","runtime-manifest.json")) ||
                Directory.Exists(data) && Directory.EnumerateFileSystemEntries(data).Any() ||
                Path.Exists(Path.Combine(package,missing)) ||
                !File.Exists(Path.Combine(package,route=="ffmpeg" ? worker : encoder)))
                throw new IOException("Expected a clean portable tree missing only "+missing);
            repairFixtureRoot=package;
            var availability=UpdateRecordingAvailability();
            if (!availability.Included || availability.CanRecord || availability.Missing!=missing)
                throw new IOException("Unexpected recording availability "+availability);
            var output=Directory.CreateDirectory(Path.Combine(Root,"output",route)).FullName;
            Folder.Text=output;
            using var pattern=new SKBitmap(343,195,SKColorType.Bgra8888,SKAlphaType.Premul);
            for (int y=0;y<pattern.Height;y++)
                for (int x=0;x<pattern.Width;x++)
                    pattern.SetPixel(x,y,new SKColor((byte)(x%251),(byte)y,(byte)((x+3*y)%253)));
            int frames=0;
            PixelRect selected=default;
            testCaptureSource=(area,cancel)=>
            {
                cancel.ThrowIfCancellationRequested();
                if (++frames>2) throw new IOException("Unexpected recapture");
                var work=Screens.All.Select(s=>s.WorkingArea.Intersect(area)).First(r=>r.Width>=650 && r.Height>=480);
                selected=new PixelRect(work.X+166,work.Y+119,pattern.Width,pattern.Height);
                var bitmap=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                using var canvas=new SKCanvas(bitmap);
                canvas.Clear(SKColors.MediumPurple);
                canvas.DrawBitmap(pattern,selected.X-area.X,selected.Y-area.Y);
                return Task.FromResult<SKBitmap?>(bitmap);
            };
            async Task Choose(RegionAction action,Task pending)
            {
                await Wait(()=>Visible("选择截图区域") is { ClientSize.Width:>300 } || pending.IsCompleted,
                    route+" selector "+action);
                if (pending.IsCompleted) await pending;
                var picker=Visible("选择截图区域") ?? throw new IOException("No selector");
                await Task.Delay(130,token);
                var origin=picker.PointToScreen(default);
                int PointAt(int x,int y)=>(x-origin.X)|((y-origin.Y)<<16);
                int first=PointAt(selected.X,selected.Y),last=PointAt(selected.Right,selected.Bottom);
                foreach (var (message,key,point) in new[] { (0x200u,0,first),(0x201u,1,first),
                    (0x200u,1,last),(0x202u,0,last) })
                {
                    RegionPicker.ReleasePost(picker,message,key,point);
                    await Task.Delay(70,token);
                }
                if (pending.IsCompleted || pinEditor!=null || !picker.IsVisible)
                    throw new IOException("Releasing the selection bypassed the toolbar");
                var target=picker.GetVisualDescendants().OfType<Button>()
                    .Single(b=>b.Tag is RegionAction kind && kind==action && b.IsEffectivelyVisible);
                await Click(picker,target);
            }
            try
            {
                var record=Capture(cancel:token);
                await Choose(RegionAction.Record,record);
                await Wait(()=>Visible("FlyPin 组件检查与修复")!=null || record.IsCompleted,route+" component notice");
                if (record.IsCompleted) await record;
                var dialog=Visible("FlyPin 组件检查与修复") ?? throw new IOException("No component report: "+Message.Text);
                Button? Find(string label)=>dialog.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b=>b.Content as string==label && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
                await Wait(()=>Find("关闭") is { Bounds.Width:>0 },route+" package scan");
                var report=dialog.GetVisualDescendants().OfType<TextBox>()
                    .SingleOrDefault(t=>t.IsReadOnly && t.IsEffectivelyVisible)?.Text;
                var messages=string.Join(" / ",dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Where(b=>b.IsEffectivelyVisible).Select(b=>b.Text));
                Check(messages.Contains("检测到 1 个组件缺失或校验不符。") &&
                    report?.Contains(feature+"  ·  1 项")==true && report.Contains("缺失或不可读  "+missing) &&
                    Find("继续设置录屏")==null && !app.Windows.OfType<RecordingOptions>().Any(w=>w.IsVisible) &&
                    handoffs==0 && !Directory.EnumerateFileSystemEntries(output).Any(),
                    $"F11-04 {route} actual package scan after HWND 录屏 names {missing}, report={report}, UI={messages}");
                await Snap(dialog,"missing-"+route);
                // Select exactly the close command, never any of the adjacent
                // repair, launcher or clipboard commands.
                Find("关闭")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await record.WaitAsync(token);
                if (capturing || dialog.IsVisible || pinEditor!=null || Message.Text!="已取消录屏。")
                    throw new IOException("Could not return after component report: "+Message.Text);
                var capture=Capture(cancel:token);
                await Choose(RegionAction.Save,capture);
                await Wait(()=>pinEditor is { IsVisible:true } || capture.IsCompleted,route+" save window");
                if (capture.IsCompleted) await capture;
                var editor=pinEditor ?? throw new IOException("No save window");
                string stem="缺少组件仍可截图-"+route;
                string path=Path.Combine(output,stem+".png");
                editor.Folder.Text=output;
                editor.Stem.Text=stem;
                editor.Format.SelectedIndex=0;
                editor.UpdatePreview();
                await editor.pendingPreview.WaitAsync(token);
                if (!editor.classicImageSave || editor.Folder.Text!=output || editor.encoded==null)
                    throw new IOException("Unexpected static output path or preview");
                await Click(editor,editor.Save);
                await Wait(()=>File.Exists(path) && pinEditor==null,route+" PNG written");
                await capture.WaitAsync(token);
                using var actual=SKBitmap.Decode(path) ?? throw new IOException("Unreadable PNG");
                if (actual.Width!=pattern.Width || actual.Height!=pattern.Height)
                    throw new IOException("Unexpected screenshot dimensions");
                for (int y=0;y<pattern.Height;y++)
                    for (int x=0;x<pattern.Width;x++)
                        if (actual.GetPixel(x,y)!=pattern.GetPixel(x,y))
                            throw new IOException($"{route} mismatch at {x},{y}");
                Check(frames==2 && copies==0 && handoffs==0 && !IsVisible && !Path.Exists(Path.Combine(package,missing)) &&
                    Directory.EnumerateFiles(output).Count()==1 && !app.Windows.Any(w=>w.IsVisible && w.Opacity>0),
                    $"F11-04 {route} remains missing, HWND selection and 保存 yield exactly {actual.Width}x{actual.Height} "+
                    $"({actual.Width*actual.Height} matched pixels), no recorder, repair or clipboard");
            }
            finally
            {
                pendingSelection?.Cancel();
                Visible("FlyPin 组件检查与修复")?.Close(false);
                pinEditor?.Close();
            }
        }
        testRepairSelection=null;
        repairFixtureRoot=null;
        testCaptureOutput=null;
        testCaptureSource=null;
    }
}
#endif
