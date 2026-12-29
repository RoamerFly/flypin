using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal void SaveWithArrow(Window selector, bool shortcut)
    {
        var root = this.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing selector root");
        using var pointer = new Pointer(627,PointerType.Mouse,true);
        void Drag(int x1,int y1,int x2,int y2)
        {
            var area = ContentRect();
            Point At(int x,int y) => this.TranslatePoint(new Point(area.X+area.Width*x/selectionSize.Width,
                area.Y+area.Height*y/selectionSize.Height),root)!.Value;
            var from=At(x1,y1);
            var to=At(x2,y2);
            RaiseEvent(new PointerPressedEventArgs(this,pointer,root,from,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,root,to,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            RaiseEvent(new PointerReleasedEventArgs(this,pointer,root,to,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        }
        Drag(240,220,760,460);
        selector.UpdateLayout();
        toolButtons[RegionAction.Arrow].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Drag(300,340,700,340);
        Check(ink?.Marks is [{Tool:PinTool.Arrow}] && recalled == new PixelRect(240,220,520,240),
            "F03-01 annotated crop ready for "+(shortcut?"shortcut":"button"));
        if (shortcut)
            RaiseEvent(new KeyEventArgs { Key=Key.S, KeyModifiers=OperatingSystem.IsMacOS() ?
                KeyModifiers.Meta : KeyModifiers.Control, RoutedEvent=KeyDownEvent });
        else toolButtons[RegionAction.Save].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

public partial class SaveWindow
{
    internal async Task CheckExplicitSave(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            canReactivate || tray != null || IsVisible || testCaptureSource != null)
            throw new IOException("Requires detached desktop with new data directory");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var token = limit.Token;
        async Task Until(Func<bool> ready,string reason)
        {
            for (int i=0;i<270 && !ready();i++) await Task.Delay(20,token);
            if (!ready()) throw new IOException(reason+" / "+Message.Text+" / "+pinEditor?.Message.Text+
                " / "+string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
        }
        async Task<SaveWindow> Dialog()
        {
            await Until(()=>pinEditor is { IsVisible:true } page && page.Save.IsEnabled &&
                page.Stem.IsKeyboardFocusWithin,"No focused export dialog");
            var dialog=pinEditor!;
            await dialog.pendingPreview.WaitAsync(token);
            return dialog;
        }
        string output=Directory.CreateDirectory(Path.Combine(Root,"explicit")).FullName;
        string cancelled=Directory.CreateDirectory(Path.Combine(Root,"cancelled")).FullName;
        var initial=ImageSaveHistory.Load();
        var historyHome=Path.Combine(Portable.Data,"history");
        string[] RecordPaths() => Directory.Exists(historyHome) ?
            Directory.GetFiles(historyHome,"*.flypin").Order(StringComparer.Ordinal).ToArray() : [];
        using var plain = new SKBitmap(190,130,SKColorType.Bgra8888,SKAlphaType.Premul);
        plain.Erase(SKColors.IndianRed);
        PinMark[] layers=[new(PinTool.Cover,0xff000000,2,[new(10,10),new(70,80)])];
        using var view = RegionPicker.RenderSelection(plain,layers);
        LoadSelection(view,plain,layers,null,null);
        workbenchNote!.Text="未保存的工作台备注";
        var document=source;
        var original=uncropped;
        bool Draft() => source==document && uncropped==original && editorMarks==layers &&
            source!.GetPixel(40,45)==SKColors.Black && uncropped!.GetPixel(40,45)==SKColors.IndianRed &&
            workbenchNote.Text=="未保存的工作台备注" && !baselineStored;
        int calls=0, copies=0;
        testCaptureTray=true;
        testCaptureOutput=_=>{ ++copies; return Task.CompletedTask; };
        testCaptureSource=(_,cancel)=>
        {
            cancel.ThrowIfCancellationRequested();
            var frame=new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(++calls==1 ? SKColors.MidnightBlue : SKColors.DarkGreen);
            return Task.FromResult<SKBitmap?>(frame);
        };
        try
        {
            bool boardOnly=Environment.GetEnvironmentVariable("FLYPIN_EXPLICIT_SAVE")=="workbench";
            if (boardOnly)
                initial.Update(h => { h.LastFolder=output; h.LastFormat=".bmp"; h.Recent.Add(output); });
            foreach(bool shortcut in boardOnly ? Array.Empty<bool>() : new[]{false,true})
            {
                string route=shortcut ? "selection shortcut" : "toolbar save";
                var color=shortcut ? SKColors.DarkGreen : SKColors.MidnightBlue;
                var before=RecordPaths();
                PrimaryTrayClick();
                Window? Selector() => app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                await Until(()=>Selector()?.ClientSize.Width>300,route+" missing selector");
                var host=Selector()!;
                await Task.Delay(125,token);
                host.GetVisualDescendants().OfType<RegionPicker>().Single().SaveWithArrow(host,shortcut);
                var save=await Dialog();
                if (OperatingSystem.IsWindows())
                    Check(save.Owner==null && app.Windows.Single(w=>w.IsVisible)==save,
                        "F03-01 Windows tray save has no mapped placeholder owner");
                Check(!capturing && !host.IsVisible && !IsVisible && save.classicImageSave &&
                    save.Title=="保存图片" && app.Windows.Count(w=>w.IsVisible && w.Opacity>0)==1 &&
                    save.source is {Width:520,Height:240} && save.uncropped==null && save.editorMarks.Length==0 &&
                    save.source.GetPixel(3,3)==color && save.source.GetPixel(260,120)!=color && Draft(),
                    "F03-01 F02-22 "+route+" opens only flattened visible pixels, keeps hidden draft");
                var records=RecordPaths();
                var review=LegacyReview.OpenPin(records.Except(before).Single(),false);
                using var raw=SKBitmap.Decode(review.Original);
                Check(review.Marks is [{Tool:PinTool.Arrow}] && raw.Width==520 && raw.Height==240 &&
                    raw.GetPixel(260,120)==color,"F03-03 "+route+" one editable history entry before response");
                save.Folder.Text=shortcut ? output : cancelled;
                save.Stem.Text="annotated";
                save.Format.SelectedIndex=2;
                await save.pendingPreview.WaitAsync(token);
                await Until(()=>save.Save.IsEnabled,route+" preview not ready");
                var arrow=save.source!.GetPixel(260,120);
                (shortcut?save.Save:save.CancelExport).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(()=>pinEditor==null && !save.IsVisible,route+" did not close");
                var prefs=ImageSaveHistory.Load();
                Check(!IsVisible && Draft() && RecordPaths().SequenceEqual(records) && copies==0 &&
                    CaptureDialog==null,"F03-03 "+route+" releases modal, no extra capture, copy or draft change");
                if (!shortcut)
                    Check(!Directory.EnumerateFileSystemEntries(cancelled).Any() &&
                        prefs.LastFolder==initial.LastFolder && prefs.LastFormat==initial.LastFormat &&
                        prefs.Recent.SequenceEqual(initial.Recent),"F03-03 cancel writes no image or path history");
                else
                {
                    using var bmp=SKBitmap.Decode(Path.Combine(output,"annotated.bmp"));
                    Check(bmp is { Width:520, Height:240 } && bmp.GetPixel(3,3)==color && bmp.GetPixel(260,120)==arrow &&
                        Directory.GetFiles(output).Length==1 && prefs.LastFormat==".bmp" && SameFolder(prefs.LastFolder,output) &&
                        prefs.Recent.Any(p=>SameFolder(p,output)),"F03-03 successful annotated BMP and path/format history");
                }
            }

            var paths=RecordPaths();
            var saved=ImageSaveHistory.Load();
            Show();
            Activate();
            await Until(()=>Save.IsEnabled,"workbench export disabled");
            workbenchNote.Focus();
            await Until(()=>workbenchNote.IsKeyboardFocusWithin,"note focus missing");
            workbenchNote.RaiseEvent(new KeyEventArgs { Key=Key.S, KeyModifiers=OperatingSystem.IsMacOS() ?
                KeyModifiers.Meta : KeyModifiers.Control,RoutedEvent=InputElement.KeyDownEvent });
            await Dispatcher.UIThread.InvokeAsync(() => {}, DispatcherPriority.Background);
            Check(pinEditor==null && workbenchNote.IsKeyboardFocusWithin && Draft(),
                "F02-21 Ctrl+S in a focused note leaves the draft in place");
            var export=workbenchCommands["导出图片…"];
            Check(export.IsEffectivelyEnabled && export.IsEffectivelyVisible,"F02-22 visible export command");
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var page=await Dialog();
            Check(IsVisible && page.Owner==this && page.Format.SelectedIndex==2 && SameFolder(page.CurrentFolder,output) &&
                page.source is { Width:190, Height:130 } && page.source.GetPixel(40,45)==SKColors.Black &&
                page.uncropped==null && page.editorMarks.Length==0,"F02-22 workbench exports visible draft using remembered format");
            page.Folder.Text=cancelled;
            page.Format.SelectedIndex=0;
            page.Stem.Text="close";
            page.Close();
            await Until(()=>pinEditor==null && workbenchNote.IsKeyboardFocusWithin,"owner focus not restored");
            var final=ImageSaveHistory.Load();
            Check(IsVisible && Draft() && calls==(boardOnly ? 0 : 2) && copies==0 && !Directory.EnumerateFileSystemEntries(cancelled).Any() &&
                final.LastFolder==saved.LastFolder && final.LastFormat==saved.LastFormat &&
                final.Recent.SequenceEqual(saved.Recent) && paths.SequenceEqual(RecordPaths()) &&
                !File.Exists(LegacyReview.BaselinePath),"F03-03 window close restores note focus and unsaved layers without side effects");
        }
        finally
        {
            pendingSelection?.Cancel();
            testCaptureSource=null;
            testCaptureOutput=null;
            testCaptureTray=null;
        }
    }
}
