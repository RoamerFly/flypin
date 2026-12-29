using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static async Task ProofreadPalette(OcrTextTransfer transfer,CancellationToken token)
    {
        using var source=new SKBitmap(100,40);
        source.Erase(SKColors.White);
        OcrWindow.pinReadFixture=(_,_,_)=>Task.FromResult("文档 101\n第二行\n\n复核\n完成");
        var dialog=new OcrWindow(SKImage.FromBitmap(source),0,fromSelection:true) { TextTransfer=transfer };
        dialog.Show();
        try
        {
            await dialog.Reading.WaitAsync(token);
            foreach(bool dark in new[]{false,true})
            {
                dialog.RequestedThemeVariant=dark?ThemeVariant.Dark:ThemeVariant.Light;
                string file=dark?"ocr-selection-night":"ocr-selection-day";
                await Snap(dialog,file);
                var button=dialog.GetVisualDescendants().OfType<Button>().Single(c=>c.Name=="copyOcr");
                var at=button.TranslatePoint(new Point(16,button.Bounds.Height/2),dialog)!.Value;
                using var pixels=SKBitmap.Decode(Path.Combine(Root,file+".png"));
                var color=pixels.GetPixel((int)at.X,(int)at.Y);
                Check(color==new SKColor(dark?0xff7ceec0:0xff14684f),
                    $"F07-02 {file} primary mint fill, actual={color}");
            }
        }
        finally { dialog.Close(); }
    }

    internal async Task CheckProofreadRoute(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate ||
            tray!=null || registered.Count!=0 || IsVisible) throw new IOException("Private profile required");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        string[] all=["shortcut","toolbar","direct","cancel","corrupt","palette"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_PROOFREAD_ROUTE")?.Split(',') ?? all;
        if (cases.Length==0 || cases.Except(all).Any()) throw new IOException("Unknown proofread case");
        Directory.CreateDirectory(Portable.Data);
        var path=Path.Combine(Portable.Data,ProfilePreferences.OcrCopyFile);
        if (File.Exists(path) || OcrCopyPreference.Read(Portable.Data))
            throw new IOException("Start proofread checks with fresh settings");
        foreach(var name in cases)
        {
            var clipboard=new TextFixtures.Board();
            var adapter=clipboard.Adapter;
            OcrWindow.previewTransferFixture=adapter;
            try
            {
                if (name=="palette")
                {
                    await ProofreadPalette(adapter,stop.Token);
                    continue;
                }
                if (name=="direct") OcrCopyPreference.Write(Portable.Data,true);
                if (name=="corrupt") File.WriteAllText(path,"unreadable");
                await RegionPicker.ProofreadRoute(app,name,clipboard,(source,read)=>
                    DeliverSelectionText(source,null,adapter,read),stop.Token);
                Check(!IsVisible && app.Windows.All(w=>w is not OcrWindow {IsVisible:true}),
                    $"F01-27 {name} no workbench, save window or orphaned OCR preview");
            }
            finally
            {
                OcrWindow.pinReadFixture=null;
                OcrWindow.previewTransferFixture=null;
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}

internal sealed partial class RegionPicker
{
    // Real modal windows and routed pointer/key events on a synthetic frame.
    // OCR runs against the actual cropped composited pixels with an in-memory
    // response and transfer target. No capture API, keyboard, or OS clipboard.
    internal static async Task ProofreadRoute(IClassicDesktopStyleApplicationLifetime app,string name,
        TextFixtures.Board clipboard,Func<SKBitmap,Func<SKImage,CancellationToken,Task<string>>,Task> direct,
        CancellationToken token)
    {
        const string scanned="文档 101\n第二行\n\n复核\n完成";
        var selected=new PixelRect(150,96,206,78);
        using var frame=new SKBitmap(620,380,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        frame.SetPixel(selected.X+5,selected.Y+6,SKColors.Navy);
        var pending=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=0;
        bool matching=false;
        Task<string> Read(SKImage source,int turn,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            reads++;
            using var data=source.Encode(SKEncodedImageFormat.Png,100);
            using var actual=SKBitmap.Decode(data);
            matching=turn==0 && actual.Width==selected.Width && actual.Height==selected.Height &&
                actual.GetPixel(5,6)==SKColors.Navy && actual.GetPixel(0,0)==SKColors.White &&
                actual.GetPixel(100,24)==new SKColor(DesktopTheme.InkColor);
            return pending.Task.WaitAsync(cancel);
        }
        OcrWindow.pinReadFixture=Read;
        var prior=app.Windows.ToHashSet();
        var sent=new List<RegionAction>();
        PinMark[]? delivered=null;
        var result=Select(frame,new PixelRect(0,0,992,608),switchScreen:_=>{},picked:_=>{},
            action:sent.Add,annotated:marks=>delivered=marks,revoked:token);
        Window? Selector()=>app.Windows.SingleOrDefault(w=>!prior.Contains(w) && w.IsVisible && w.Title=="选择截图区域");
        await InkUndoCase.Until(()=>Selector()!=null,name+" selector",token);
        var host=Selector()!;
        OcrWindow? Modal()=>host.OwnedWindows.OfType<OcrWindow>().SingleOrDefault(w=>w.IsVisible);
        try
        {
            RegionPicker? Current()=>host.GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault();
            await InkUndoCase.Until(()=>Current()?.Bounds.Width>100 && Current()?.Bounds.Height>100,name+" layout",token);
            var picker=Current()!;
            Point Map(MarkPoint p)
            {
                var area=picker.ContentRect();
                return new(area.X+p.X*area.Width/frame.Width,area.Y+p.Y*area.Height/frame.Height);
            }
            using var mouse=new InkEditInput(picker,Map);
            mouse.Drag(selected.X,selected.Y,selected.Right,selected.Bottom);
            host.UpdateLayout();
            void Tool(RegionAction action)
            {
                var button=picker.toolButtons[action];
                if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new IOException("Missing "+action);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Tool(RegionAction.Arrow);
            mouse.Drag(182,120,323,120);
            var marks=picker.ink?.Marks ?? throw new IOException("No arrow");
            var bar=picker.Child;
            if (picker.recalled!=selected || marks is not [{Tool:PinTool.Arrow}] || bar is not { IsVisible:true })
                throw new IOException("Incorrect initial selection "+picker.recalled);
            if (name=="toolbar") Tool(RegionAction.Ocr);
            else
            {
                picker.BeginCaption(picker.toolButtons[RegionAction.Ocr]);
                mouse.Keypress(Key.C,KeyModifiers.Shift);
            }
            if (name=="direct")
            {
                Check(await result.WaitAsync(token)==selected && sent.SequenceEqual([RegionAction.Ocr]) &&
                    delivered is [{ Tool:PinTool.Arrow }] && reads==0 && !host.IsVisible && Modal()==null,
                    "F01-27 opt-in Shift+C delivers the marked selection directly, once");
                pending.SetResult(scanned);
                using var crop=new SKBitmap();
                if (!frame.ExtractSubset(crop,SKRectI.Create(selected.X,selected.Y,selected.Width,selected.Height)))
                    throw new IOException("No direct crop");
                using var composite=RenderSelection(crop,delivered!);
                await direct(composite,(source,stop)=>Read(source,0,stop));
                Check(reads==1 && matching && clipboard.Sets==1 && clipboard.Gets==1 &&
                    clipboard.Value.ReplaceLineEndings("\n")==scanned,
                    "F01-27 opted-in dispatch gives the verified transfer target the complete result");
                return;
            }
            await InkUndoCase.Until(()=>Modal()!=null || result.IsCompleted,name+" preview",token);
            var dialog=Modal() ?? throw new IOException("Earlier delivery "+string.Join("/",sent));
            await InkUndoCase.Until(()=>reads==1 && dialog.ClientSize.Width>100,name+" recognition",token);
            dialog.UpdateLayout();
            T Field<T>(string id) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(v=>v.Name==id);
            var editor=Field<TextBox>("ocrText");
            var copy=Field<Button>("copyOcr");
            var next=Field<CheckBox>("ocrDirectNext");
            var layout=Field<ComboBox>("ocrFormat");
            bool Retained()=>!result.IsCompleted && host.IsVisible && sent.Count==0 && delivered==null &&
                picker.recalled==selected && picker.ink?.Marks==marks && picker.Child==bar && bar.IsVisible;
            Check(dialog.Owner==host && matching && picker.reviewingText && Retained() &&
                picker.hoverTarget==null && picker.hoverDelay?.IsEnabled!=true && clipboard.Sets==0,
                $"F07-01 {name} proofreads arrow pixels and native crop, keeps selection with no stale tip");
            if (name=="cancel")
            {
                Check(dialog.Title=="正在识别文字…" && editor.IsReadOnly && !copy.IsEnabled && !layout.IsEnabled,
                    "F07-02 pending recognition has the original busy caption and disabled outputs");
                InkUndoCase.KeyPress(editor,Key.Escape);
                await dialog.Reading.WaitAsync(token);
                Check(!pending.Task.IsCompleted && clipboard.Sets==0,"F01-27 early Escape cancels the pending read");
            }
            else
            {
                pending.SetResult(scanned);
                await dialog.Reading.WaitAsync(token);
                if (name=="shortcut")
                {
                    await Snap(dialog,"ocr-selection-review");
                    dialog.UpdateLayout();
                    var banner=Field<TextBlock>("ocrBanner");
                    var sky=dialog.GetVisualDescendants().OfType<AuroraSky>().Single();
                    var footer=Field<WrapPanel>("ocrBar");
                    double Y(Control control)=>control.TranslatePoint(default,dialog)!.Value.Y;
                    Check(dialog.Name=="captureOcrPreview" && dialog.Topmost &&
                        dialog.WindowStartupLocation==WindowStartupLocation.CenterOwner &&
                        dialog.Title=="识别文字 · 可编辑" && banner.Text==dialog.Title &&
                        Math.Abs(dialog.ClientSize.Width-572)<=1 && Math.Abs(sky.Bounds.Height-41)<=1 &&
                        Math.Abs(dialog.ClientSize.Height-sky.Bounds.Height-315)<=1 &&
                        Y(banner)<Y(editor) && Y(editor)+editor.Bounds.Height<=Y(footer)+1,
                        $"F07-02 572x315 plus Aurora band, actual={dialog.ClientSize}, header={sky.Bounds.Height}, "+
                        $"caption={dialog.Title}, field={Y(editor)}..{Y(editor)+editor.Bounds.Height}, footer={Y(footer)}");
                    Check(footer.Children.SequenceEqual(new Control[]{next,layout,copy}) &&
                        next.Content as string=="下次直接复制文本" && next.IsChecked==false &&
                        AutomationProperties.GetName(layout)=="排版" && layout.SelectedIndex==0 &&
                        layout.ItemsSource!.Cast<string>().SequenceEqual(["保留换行","合并成段"]) &&
                        copy.Content as string=="复制" && copy.IsEnabled && layout.IsEnabled &&
                        Math.Abs(next.Bounds.Width-152)<=1 && Math.Abs(layout.Bounds.Width-118)<=1 &&
                        Math.Abs(copy.Bounds.Width-104)<=1 && Math.Abs(footer.Bounds.Height-52)<=1 &&
                        next.Bounds.Right<layout.Bounds.Left && layout.Bounds.Right<copy.Bounds.Left &&
                        footer.Children.All(c=>Math.Abs(c.Bounds.Height-37)<=1),
                        $"F07-02 footer left to right {next.Bounds}, {layout.Bounds}, {copy.Bounds}, bar={footer.Bounds}");
                    Check(editor.IsFocused && editor.AcceptsReturn && !editor.IsReadOnly &&
                        editor.CaretIndex==0 && editor.SelectionStart==editor.SelectionEnd,
                        $"F07-02 first focus on editable text, caret={editor.CaretIndex}, focused={editor.IsFocused}");
                    InkUndoCase.KeyPress(editor,Key.Escape);
                }
                else if (name=="toolbar")
                {
                    layout.SelectedIndex=1;
                    const string joined="文档 101 第二行\n\n复核 完成";
                    Check(dialog.Result.ReplaceLineEndings("\n")==joined,"F07-03 toolbar joins soft breaks, keeps blank line");
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await InkUndoCase.Until(()=>clipboard.Gets==1 && copy.IsEnabled,"verified preview copy",token);
                    layout.SelectedIndex=0;
                    Check(clipboard.Value.ReplaceLineEndings("\n")==joined && clipboard.Sets==1 &&
                        dialog.Title=="已复制识别文字" && dialog.Result.ReplaceLineEndings("\n")==scanned &&
                        dialog.IsVisible && Retained(),"F07-03 copied layout and restored source lines inside selection");
                    dialog.Close();
                }
                else
                {
                    Check(!next.IsChecked.GetValueOrDefault() && !editor.IsReadOnly && clipboard.Sets==0,
                        "F01-27 damaged preference cannot implicitly close selection or trigger direct delivery");
                    dialog.Close();
                }
            }
            await InkUndoCase.Until(()=>!dialog.IsVisible && !picker.reviewingText,name+" return",token);
            Check(Retained() && picker.IsFocused && picker.inkMode && picker.ink!.Tool==PinTool.Arrow,
                $"F07-01 {name} focus, toolbar, active tool and same arrow restored, focus={picker.IsFocused}");
            if (name=="shortcut")
            {
                Tool(RegionAction.Box);
                mouse.Drag(179,137,234,158);
                mouse.Drag(selected.Right,selected.Bottom,386,197);
                Check(picker.ink!.Marks is [{Tool:PinTool.Arrow},{Tool:PinTool.Box}] &&
                    picker.ink.Marks[0]==marks[0] && picker.recalled==new PixelRect(150,96,236,101) &&
                    !result.IsCompleted && picker.Child?.IsVisible==true && sent.Count==0,
                    $"F01-27 new box and resized original selection after OCR, bounds={picker.recalled}");
                await Snap(host,"ocr-selection-return");
            }
        }
        finally
        {
            Modal()?.Close();
            if (host.IsVisible) host.Close();
            await result.WaitAsync(token);
        }
    }
}
