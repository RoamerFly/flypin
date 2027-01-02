#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Reflection;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Single-purpose entry for the private desktop test runner. File pickers
    // and monitor grabs are replaced at their input boundaries, never invoked.
    internal async Task VerifyScrollCompletion(string output)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(output),"env","data") ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !workbench || capturing || source!=null)
            throw new IOException("Fresh isolated workbench required");
        using var report=new StreamWriter(Path.Combine(output,"scroll-finish.txt")) { AutoFlush=true };
        var only=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_CASES")?.Split(',');
        var failures=new List<Exception>();
        var monitor=Screens.Primary ?? Screens.All.First();
        var display=monitor.WorkingArea.Width>0 ? monitor.WorkingArea : monitor.Bounds;
        var selection=new PixelRect(72,65,192,180);
        var anchor=new ReviewAnchor(display,display.Size,selection,ReviewAnchor.CurrentBackend);
        using var pixels=new SKBitmap(192,228,SKColorType.Bgra8888,SKAlphaType.Premul);
        var random=new Random(481);
        for (int y=0;y<228;y++)
        for (int x=0;x<192;x++) pixels.SetPixel(x,y,new SKColor((byte)x,(byte)y,(byte)random.Next(256)));
        using var last=HoldPixels(pixels,new PinCrop(0,48,192,180));
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        static void Click(Button action) => action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void NativeClick(NativeMenu menu,string name)
        {
            var item=menu.Items.OfType<NativeMenuItem>().Single(c=>c.Header==name);
            typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(item,null);
        }
        static async Task Wait(Func<bool> condition,string error)
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (!condition())
            {
                if (timeout.IsCancellationRequested) throw new IOException(error);
                await Task.Delay(20);
            }
        }
        foreach (string id in new[]{"02","17","17-finish","18","22-v","22-h"})
        {
            if (only!=null && !only.Contains(id)) continue;
            void Check(bool valid,string label)
            {
                if (!valid) throw new IOException(label);
                report.WriteLine("PASS F06-"+id+" "+label);
            }
            SetSource(HoldPixels(pixels,new PinCrop(0,0,192,180)),anchor:anchor);
            var before=source;
            var note=workbenchNote!;
            note.Text="原稿";
            try
            {
                if (id=="02")
                {
                    var active=CurrentReviewAnchor() ?? throw new IOException("Workbench anchor missing");
                    bool Refused(ReviewAnchor item,PixelRect[] displays,bool across=false)
                    {
                        try { ResolveScrollAnchor(item,displays,across); return false; }
                        catch (Exception ex) when (ex is IOException or ArgumentException) { return true; }
                    }
                    Check(Refused(active with { Backend="window" },[display]) &&
                        Refused(active with { Backend="portal" },[display]),"previous grants never become an implicit source");
                    if (!DesktopCapture.UsesPortal)
                    {
                        var narrow=active with { Selection=new PixelRect(9,5,32,44) };
                        Check(ResolveScrollAnchor(active,[display],false)==active &&
                            ResolveScrollAnchor(active,[display],true)==active && ResolveScrollAnchor(narrow,[display],false)==narrow &&
                            Refused(narrow,[display],true),"workbench anchor reused, orientation applied before grabbing");
                        Check(Refused(active with { NeedsWindow=true },[display]) &&
                            Refused(active,[new PixelRect(-700,-300,640,420)]) && source==before && note.Text=="原稿",
                            "stale window and changed display rejected without replacing draft");
                        if (!OperatingSystem.IsMacOS())
                        {
                            PixelRect left=new(-1280,0,1280,720), right=new(0,0,1280,720), both=new(-1280,0,2560,720);
                            var combined=new ReviewAnchor(both,both.Size,selection.WithX(1352),ReviewAnchor.CurrentBackend);
                            var local=ResolveScrollAnchor(combined,[left,right],false);
                            var seam=combined with { Selection=selection.WithX(1210) };
                            Check(local.Display==right && local.Selection==selection &&
                                ResolveScrollAnchor(seam,[left,right],false)==seam &&
                                Refused(seam,[left,new PixelRect(5,0,1275,720)]),
                                "combined desktop maps one monitor, keeps a covered seam and rejects gaps");
                        }
                    }
                    continue;
                }
                if (id.StartsWith("22"))
                {
                    await VerifyJoinPagination(output,id=="22-h",Check);
                    continue;
                }
                Hide();
                using var frame=new SKBitmap(display.Width,display.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                using (var canvas=new SKCanvas(frame))
                {
                    canvas.Clear(SKColors.DarkGray);
                    canvas.DrawBitmap(before,selection.X,selection.Y);
                }
                int reads=0;
                ScrollToolbar.SyntheticScrollFrame=_=>{ ++reads; return Task.FromResult<SKBitmap?>(last.Copy()); };
                capturing=true;
                var task=UseSelection(frame,display,selection,false,false,null);
                try
                {
                    var bar=desktop.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
                    var controller=scrollController ?? throw new IOException("No active controller");
                    var menu=BuildClassicTrayMenu();
                    controller.AttachMenu(menu);
                    var next=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="下一帧");
                    if (next.IsVisible) Click(next);
                    var dimensions=bar.GetVisualDescendants().OfType<TextBlock>().Single(b=>b.Name=="dimensions");
                    await Wait(()=>dimensions.Text=="192 × 228" && bar.IsVisible,"synthetic capture did not become ready");
                    if (id=="17-finish")
                    {
                        NativeClick(menu,"完成长截图");
                        await task.WaitAsync(TimeSpan.FromSeconds(3));
                        Check(IsVisible && workbench && scrollController==null && source!=before &&
                            source?.Height==228 && scrollAxis==false,"finish explicitly transfers the result, unlike end");
                    }
                    else if (id=="17")
                    {
                        bool OnScreen() => Screens.All.Any(s=>s.WorkingArea.Contains(bar.Position));
                        if (!DesktopCapture.UsesPortal)
                        {
                            bar.Position=new PixelPoint(-25000,-25000);
                            if (OperatingSystem.IsLinux())
                                await Wait(()=>!OnScreen(),"X11 did not confirm initial offscreen move");
                        }
                        ActivateEditor(true);
                        if (!DesktopCapture.UsesPortal)
                            await Wait(OnScreen,"window system did not confirm the restored toolbar position");
                        Check(scrollController==controller && desktop.Windows.Count(w=>w.Title=="FlyPin 滚动截图")==1 &&
                            (DesktopCapture.UsesPortal || OnScreen()),
                            $"F1 returns one existing toolbar to the work area ({bar.Position})");
                        NativeClick(menu,"配置…");
                        await Wait(()=>desktop.Windows.OfType<ClassicPreferences>().Any(w=>w.IsVisible),"tray config unavailable");
                        var preferences=desktop.Windows.OfType<ClassicPreferences>().Single(w=>w.IsVisible);
                        int paused=reads;
                        NativeClick(menu,"完成长截图");
                        await Task.Delay(320);
                        var done=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="done");
                        Check(paused==reads && !task.IsCompleted && !done.IsEnabled && preferences.IsVisible,
                            $"settings pause polling and block finish ({paused}/{reads}, done enabled: {done.IsEnabled})");
                        preferences.Close(false);
                        await Wait(()=>bar.IsEnabled && done.IsEnabled,"toolbar did not resume after settings");
                        NativeClick(menu,"结束长截图");
                        await task.WaitAsync(TimeSpan.FromSeconds(3));
                        Check(source==before && note.Text=="原稿" && scrollController==null &&
                            !menu.Items.OfType<NativeMenuItem>().Any(i=>i.Header is "结束长截图" or "完成长截图" or "找回长截图控制窗"),
                            "tray end discards without replacing the draft, controller detached");
                    }
                    else
                    {
                        bar.RaiseEvent(new KeyEventArgs{ RoutedEvent=KeyDownEvent,Key=Key.E });
                        await task.WaitAsync(TimeSpan.FromSeconds(3));
                        Check(IsVisible && workbench && scrollController==null && pinEditor==null &&
                            !desktop.Windows.OfType<SaveWindow>().Any(w=>w!=this && w.IsVisible) && scrollAxis==false,
                            "E returns to original workbench without a save dialog");
                        Check(source!=null && source.Width==192 && source.Height==228 &&
                            source.GetPixelSpan().SequenceEqual(pixels.GetPixelSpan()) && note.Text=="" && editorAnchor==null,
                            "full source pixels retained, no stale selection or note");
                        var ink=ActiveBoard() ?? throw new IOException("No editable workbench");
                        ink.Tool=PinTool.Cover;
                        ink.Color=0xffea2975;
                        ink.Begin(new MarkPoint(8,182));
                        await CommitBoardEdits(ink.End(new MarkPoint(54,221)));
                        using var visible=CurrentPixels();
                        Check(visible?.GetPixel(20,201)==new SKColor(234,41,117) &&
                            uncropped?.GetPixel(20,201)==pixels.GetPixel(20,201),"editable mark on stitched tail preserves clean base");
                    }
                }
                finally
                {
                    if (!task.IsCompleted)
                    {
                        foreach (var dialog in desktop.Windows.OfType<ClassicPreferences>().ToArray()) dialog.Close(false);
                        desktop.Windows.FirstOrDefault(w=>w.Title=="FlyPin 滚动截图")?.Close();
                    }
                    await task.WaitAsync(TimeSpan.FromSeconds(3));
                    ScrollToolbar.SyntheticScrollFrame=null;
                    capturing=false;
                }
            }
            catch (Exception error)
            {
                report.WriteLine("FAIL F06-"+id+" "+error);
                failures.Add(error);
            }
        }
        if (failures.Count!=0) throw new AggregateException(failures);

        async Task VerifyJoinPagination(string target,bool across,Action<bool,string> check)
        {
            Show();
            string key=across?"horizontal":"vertical";
            string Make(string label,int length,int cross,SKColor color)
            {
                using var img=new SKBitmap(across?length:cross,across?cross:length,SKColorType.Bgra8888,SKAlphaType.Premul);
                img.Erase(color);
                using (var canvas=new SKCanvas(img))
                using (var paint=new SKPaint { BlendMode=SKBlendMode.Clear })
                    canvas.DrawRect(10,10,22,22,paint);
                string path=Path.Combine(target,key+"-"+label+".png");
                using var encoded=img.Encode(SKEncodedImageFormat.Png,100);
                File.WriteAllBytes(path,encoded.ToArray());
                return path;
            }
            string first=Make("red",1200,100,SKColors.Red), second=Make("blue",500,80,SKColors.Blue);
            var original=source;
            var joining=EditJoin(()=>Task.FromResult(new[]{first,second}));
            var dialog=desktop.Windows.Single(w=>w.Title=="多图拼接");
            Button ActionButton(string name) => dialog.GetVisualDescendants().OfType<Button>()
                .Single(b=>b.Content as string==name);
            try
            {
                await Wait(()=>dialog.IsVisible && dialog.GetVisualDescendants().OfType<ListBox>().Any(),"joining UI");
                var controls=dialog.GetVisualDescendants().ToArray();
                var list=controls.OfType<ListBox>().Single();
                var axis=controls.OfType<ComboBox>().Single(c=>c.Items.Contains("纵向拼接"));
                var gap=controls.OfType<TextBox>().Single(t=>t.MaxLength==4);
                var clear=controls.OfType<CheckBox>().Single(t=>t.Content as string=="透明背景");
                var pdf=ActionButton("分页 PDF…");
                Click(ActionButton("添加图片…"));
                await Wait(()=>list.Items.Count==2 && pdf.IsEnabled,"synthetic join inputs not ready");
                axis.SelectedIndex=across?1:0;
                gap.Text="12";
                clear.IsChecked=true;
                Click(ActionButton("上移"));
                check(list.Items[0]!.ToString()!.Contains("blue"),"reorder before PDF");
                Click(pdf);
                await Wait(()=>pinEditor?.IsVisible==true,"no PDF save dialog");
                var editor=pinEditor!;
                await editor.pendingPreview;
                check(editor.classicImageSave && editor.scrollAxis==across && !editor.Format.IsEnabled &&
                    Extensions[editor.Format.SelectedIndex]==".pdf" && editor.Save.IsEnabled &&
                    editor.source?.Width==(across?1712:100) && editor.source?.Height==(across?100:1712),
                    "classic save dialog keeps explicit PDF axis and original dimensions");
                editor.Folder.Text=target;
                editor.Stem.Text=key;
                await editor.SaveImageAsync();
                await Wait(()=>pinEditor==null && dialog.IsEnabled && pdf.IsEnabled,"save did not return to join UI");
                string path=Path.Combine(target,key+".pdf");
                var raw=System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
                check(System.Text.RegularExpressions.Regex.Matches(raw,@"/Type\s*/Page\b").Count==2 &&
                    source==original && list.Items[0]!.ToString()!.Contains("blue") &&
                    axis.SelectedIndex==(across?1:0) && gap.Text=="12" && clear.IsChecked==true,
                    "two pages, original document untouched, order and spacing retained");
                Click(ActionButton("下移"));
                Click(ActionButton("送到工作台"));
                await joining.WaitAsync(TimeSpan.FromSeconds(3));
                SKColor Pixel(int distance,int perpendicular) => source!.GetPixel(across?distance:perpendicular,
                    across?perpendicular:distance);
                check(scrollAxis==across && Pixel(50,40)==SKColors.Red && Pixel(1250,40)==SKColors.Blue &&
                    Pixel(1205,40).Alpha==0 && Pixel(1250,95).Alpha==0,"reorder after PDF and finish preserves transparent gap");
            }
            finally
            {
                if (pinEditor is { IsVisible:true } child) child.Close();
                if (dialog.IsVisible) dialog.Close(false);
                await joining.WaitAsync(TimeSpan.FromSeconds(3));
            }
        }
    }
}
#endif
