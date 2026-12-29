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
    // X2 covers recognition from a text dialog. Here the only substitution
    // is the table reader's response, after the workbench captured its image.
    internal async Task CheckTableEntry(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || tray!=null || canReactivate || registered.Count!=0 ||
            source!=null || testWorkbenchTableRead!=null || CaptureDialog!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TABLE_ENTRY") is not (null or "direct"))
            throw new IOException("Expected the isolated direct table entry case");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token=deadline.Token;
        Task Wait(Func<bool> ready,string step)=>InkUndoCase.Until(ready,step,token);
        var image=new SKBitmap(320,144,SKColorType.Bgra8888,SKAlphaType.Premul);
        image.Erase(SKColors.White);
        using (var canvas=new SKCanvas(image))
        using (var pen=new SKPaint { Color=SKColors.Teal,StrokeWidth=2 })
        {
            foreach (int x in new[]{2,160,318}) canvas.DrawLine(x,2,x,142,pen);
            foreach (int y in new[]{2,72,142}) canvas.DrawLine(2,y,318,y,pen);
        }
        image.SetPixel(12,10,SKColors.Coral);
        SetSource(image);
        workbenchNote!.Text="合成表格 · 保留原稿";
        Show();
        try
        {
            await pendingPreview.WaitAsync(token);
            var button=workbenchCommands["表格转 Excel"];
            button.BringIntoView();
            await Wait(()=>button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width>0,
                "F07-12 table workbench button");
            var opened=new List<Window>();
            using var observe=Window.WindowOpenedEvent.AddClassHandler<Window>((window,_)=>
            {
                if (window is OcrTableWindow or OcrWindow) opened.Add(window);
            },RoutingStrategies.Direct|RoutingStrategies.Bubble);
            int clicks=0;
            button.Click+=CountClick;
            void CountClick(object? sender,RoutedEventArgs e)=>clicks++;
            try
            {
                foreach (string route in new[]{"success","failure","cancel"})
                {
                    string label="F07-12 "+route;
                    var answer=new TaskCompletionSource<TableResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    int calls=0,before=clicks;
                    bool matching=false;
                    CancellationToken lifetime=default;
                    testWorkbenchTableRead=(snapshot,turns,cancel)=>
                    {
                        calls++;
                        lifetime=cancel;
                        using var copy=SKBitmap.FromImage(snapshot);
                        matching=turns==0 && copy.Width==320 && copy.Height==144 &&
                            copy.GetPixel(12,10)==SKColors.Coral && copy.GetPixel(160,30)==SKColors.Teal;
                        return answer.Task.WaitAsync(cancel);
                    };
                    opened.Clear();
                    button.BringIntoView();
                    UpdateLayout();
                    var root=button.GetPresentationSource()?.RootVisual ?? throw new IOException("No workbench root");
                    // Compositors present the scroll position asynchronously, even after UpdateLayout.
                    Point at=default;
                    bool Presented()
                    {
                        at=button.TranslatePoint(new Point(button.Bounds.Width/2,button.Bounds.Height/2),root)!.Value;
                        var hit=(root as IInputElement)?.InputHitTest(at) as Visual;
                        return hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault()==button;
                    }
                    await Wait(Presented,label+" workbench button presented for hit testing");
                    using var pointer=new Pointer(911,PointerType.Mouse,true);
                    button.RaiseEvent(new PointerPressedEventArgs(button,pointer,root,at,1,
                        new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                    button.RaiseEvent(new PointerReleasedEventArgs(button,pointer,root,at,2,
                        new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                    await Wait(()=>calls>0 && OwnedWindows.OfType<OcrTableWindow>().Any(w=>w.IsVisible),
                        label+" direct modal, clicks="+clicks);
                    var table=OwnedWindows.OfType<OcrTableWindow>().Single(w=>w.IsVisible);
                    await Wait(()=>table.ClientSize.Width>0 && table.IsVisible,label+" table layout");
                    Check(calls==1 && matching && clicks==before+1 && opened.SequenceEqual(new Window[]{table}) &&
                        table.Owner==this && table.Title=="表格识别" && table.Name=="ocrResult" &&
                        Math.Abs(table.ClientSize.Width-610)*table.RenderScaling<=1.001 &&
                        Math.Abs(table.ClientSize.Height-430)*table.RenderScaling<=1.001 &&
                        table.WindowStartupLocation==WindowStartupLocation.CenterOwner &&
                        settingsCaptures.Count==1 && settingsCaptures[0].Dialog==table && !table.Reading.IsCompleted &&
                        !lifetime.IsCancellationRequested && !app.Windows.OfType<OcrWindow>().Any(),
                        label+" one real workbench button click opens only the 610x430 table dialog, original image delivered");
                    table.CheckEntryState("busy");
                    if (route!="cancel")
                    {
                        if (route=="failure") answer.SetException(new IOException("未识别到表格。"));
                        else answer.SetResult(new TableResult([["项目","数量"],["样本","17"]],[]));
                        await table.Reading.WaitAsync(token);
                        table.UpdateLayout();
                        table.CheckEntryState(route);
                        if (route=="success") await Snap(table,"table-entry");
                    }
                    table.Close();
                    await table.Reading.WaitAsync(token);
                    await Wait(()=>IsVisible && IsEnabled && !OwnedWindows.Contains(table) &&
                        settingsCaptures.Count==0 && button.IsEffectivelyEnabled && button.IsFocused,
                        label+" return to workbench command");
                    Check(calls==1 && lifetime.IsCancellationRequested && source==image &&
                        image.GetPixel(12,10)==SKColors.Coral && workbenchNote.Text=="合成表格 · 保留原稿" &&
                        opened.SequenceEqual(new Window[]{table}) && CaptureDialog==null,
                        label+" closed with the original image, note, focus and no intermediate text OCR");
                }
            }
            finally { button.Click-=CountClick; }
        }
        finally
        {
            foreach (var window in OwnedWindows.OfType<OcrTableWindow>().ToArray()) window.Close();
            testWorkbenchTableRead=null;
            Hide();
        }
    }
}

internal sealed partial class OcrTableWindow
{
    internal void CheckEntryState(string phase)
    {
        var buttons=this.GetVisualDescendants().OfType<Button>().ToArray();
        var rotations=buttons.Where(b=>b.Content as string is "左转 90° 重识" or "右转 90° 重识").ToArray();
        bool retry=buttons.Any(b=>b.Content as string=="原方向重试" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
        bool busy=phase=="busy",ready=phase=="success";
        Check(selected.IsEffectivelyEnabled==ready && export.IsEffectivelyEnabled==ready &&
            grid.IsEnabled==!busy && rotations.Length==2 && rotations.All(b=>b.IsEffectivelyEnabled==!busy) &&
            retry==(phase=="failure") && (ready ? fields.Count==4 &&
                Values().SelectMany(row=>row).SequenceEqual(new[]{"项目","数量","样本","17"}) &&
                fields.Values.All(b=>b.IsEffectivelyEnabled && !b.IsReadOnly) :
                fields.Count==0 && notice.Text==(busy?"正在识别表格结构和文字…":"未识别到表格。")),
            "F07-12 "+phase+" grid, copy/export, rotation and retry state: "+notice.Text);
    }
}
#endif
