#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPickerDetail(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || !workbench || IsVisible || tray != null || canReactivate ||
            registered.Count != 0 || source != null || Portable.Data != Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected isolated empty workbench");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var cases = (Environment.GetEnvironmentVariable("FLYPIN_PICKER_DETAIL") ?? "guides,keys,board,save").Split(',');
        if (cases.Except(["guides","keys","board","save"]).Any() || cases.Distinct().Count()!=cases.Length)
            throw new ArgumentException("Invalid picker detail case");
        foreach (var part in cases)
        {
            if (part == "board") await BoardModifiers(limit.Token);
            else if (part == "save") await SaveChoiceDetail(limit.Token);
            else await RegionPicker.CheckPickerDetail(app,part,limit.Token);
        }
    }

    private static async Task SaveChoiceDetail(CancellationToken stop)
    {
        using var input=new SKBitmap(465,471);
        input.Erase(SKColors.White);
        var editor=new SaveWindow { pinExport=true,ShowInTaskbar=false };
        try
        {
            editor.ConfigureImageSave();
            editor.LoadSelection(input,null,[],null,null);
            var output=Directory.CreateDirectory(Path.Combine(Root,"choice-scratch")).FullName;
            editor.Folder.Text=output;
            editor.Show();
            await editor.pendingPreview.WaitAsync(stop);
            // Keep the window's Enter handler active but block any disk write
            // even if that handler swallows a dropdown key by mistake.
            editor.waitingToSave=true;
            foreach (var choice in new[] { editor.Format,editor.Units })
            {
                choice.SelectedIndex=0;
                choice.Focus();
                await InkUndoCase.Until(()=>choice.IsKeyboardFocusWithin,"focus save option",stop);
                void Press(Key key,KeyModifiers mods=0)=>InkUndoCase.KeyPress(choice,key,mods);
                async Task Open(Key key,KeyModifiers mods=0)
                {
                    Press(key,mods);
                    await InkUndoCase.Until(()=>choice.IsDropDownOpen && choice.ContainerFromIndex(0)!=null,
                        $"open {choice.Name} using {mods} {key}",stop);
                }
                await Open(Key.Enter);
                Press(Key.Down);
                Check(choice.IsDropDownOpen && choice.SelectedIndex==0,
                    $"F03-02 {choice.Name} Enter opens and Down browses without changing output");
                Press(Key.Escape);
                Check(!choice.IsDropDownOpen && choice.SelectedIndex==0 && editor.IsVisible,
                    $"F03-02 {choice.Name} Escape only cancels the pending option");
                await Open(Key.F4);
                Press(Key.Down);
                Press(Key.Enter);
                Check(!choice.IsDropDownOpen && choice.SelectedIndex==1 && !editor.savingImage,
                    $"F03-02 {choice.Name} F4 and Enter commit the option only");
                await Open(Key.Down,KeyModifiers.Alt);
                Press(Key.Up);
                Press(Key.Space);
                Check(!choice.IsDropDownOpen && choice.SelectedIndex==0 && choice.CornerRadius.Equals(new CornerRadius(12)),
                    $"F03-02 {choice.Name} Alt+Down opens and Space commits the previous option");
            }
            editor.RequestedThemeVariant=ThemeVariant.Dark;
            editor.Stem.Focus();
            await InkUndoCase.Until(()=>editor.Stem.IsKeyboardFocusWithin && editor.Stem.ActualThemeVariant==ThemeVariant.Dark,
                "focus filename in dark theme",stop);
            Check(editor.Stem.CornerRadius.Equals(new CornerRadius(8)) &&
                editor.Stem.BorderBrush is Avalonia.Media.ISolidColorBrush border &&
                border.Color==Avalonia.Media.Color.Parse("#7CEEC0") && !Directory.EnumerateFileSystemEntries(output).Any(),
                "F03-02 dark filename focus uses the classic mint border, no export");
        }
        finally
        {
            editor.waitingToSave=false;
            if (!editor.closed) editor.Close();
        }
    }

    private async Task BoardModifiers(CancellationToken stop)
    {
        var data = new SKBitmap(480,300,SKColorType.Bgra8888,SKAlphaType.Premul);
        data.Erase(SKColors.White);
        SetSource(data);
        Show();
        try
        {
            bool Ready() => !editingInk && preview != null && pendingPreview.IsCompleted && PreviewArea.Bounds.Width>100;
            void Tool(PinTool tool) => boardButtons[tool].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await InkUndoCase.Until(Ready,"working canvas",stop);
            // Workbench.ProcessCmdKey exits before handling export while
            // the memo is focused. Disable the destination as a guard even
            // against regressions: the outer command would still mark S handled.
            var note=workbenchNote ?? throw new IOException("No workbench note");
            note.Text="保留备注";
            if (!note.Focus()) throw new IOException("No focus for workbench note");
            bool enabled=Save.IsEnabled;
            Save.IsEnabled=false;
            try
            {
                var key=new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=Key.S,
                    KeyModifiers=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control };
                note.RaiseEvent(key);
                Check(!key.Handled && note.IsKeyboardFocusWithin && note.Text=="保留备注" && CaptureDialog==null,
                    "F02-21/03-01 memo owns keyboard focus without dispatching image export");
            }
            finally { Save.IsEnabled=enabled; }
            Tool(PinTool.Box);
            using (var draw = new InkEditInput(PreviewArea,BoardPosition)) draw.Drag(80,80,220,160);
            await InkUndoCase.Until(()=>Ready() && editorMarks.Length==1,"box for modifier change",stop);
            Tool(PinTool.Select);
            using var pointer = new Pointer(399,PointerType.Mouse,true);
            var root = PreviewArea.GetPresentationSource()?.RootVisual ?? throw new IOException("No canvas root");
            Point At(int x,int y) => PreviewArea.TranslatePoint(BoardPosition(new(x+.2f,y+.2f)),root)!.Value;
            void Press(int x,int y) => PreviewArea.RaiseEvent(new PointerPressedEventArgs(PreviewArea,pointer,root,At(x,y),1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            void Move(int x,int y) => PreviewArea.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,
                PreviewArea,pointer,root,At(x,y),2,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),KeyModifiers.Shift));
            void Release(int x,int y,KeyModifiers mods) => PreviewArea.RaiseEvent(new PointerReleasedEventArgs(
                PreviewArea,pointer,root,At(x,y),3,new(0,PointerUpdateKind.LeftButtonReleased),mods,MouseButton.Left));
            // AnnotationCanvas.ConstrainMove re-reads Shift during drag and on
            // release. No movement follows the modifier change on mouse-up.
            Press(120,80);
            Move(160,103);
            Check(board is { Active:true } && board.Preview.Single().Points[0] == new MarkPoint(120,80),
                "F02-17 workbench Shift pressed after mouse-down constrains preview");
            Release(160,103,0);
            await InkUndoCase.Until(Ready,"commit unconstrained mark",stop);
            Check(editorMarks.Single().Points[0]==new MarkPoint(120,103),
                "F02-17 releasing Shift without another move restores both axes");
            Press(160,103);
            Move(450,187);
            Release(450,187,KeyModifiers.Shift);
            await InkUndoCase.Until(Ready,"commit edge clamped mark",stop);
            Check(editorMarks.Single().Points[^1]==new MarkPoint(479,183),
                "F02-17 workbench Shift held at release clamps to width minus one");
        }
        finally { Hide(); }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckPickerDetail(IClassicDesktopStyleApplicationLifetime app,string part,CancellationToken stop)
    {
        if (part == "guides")
        {
            using var sample = new RenderTargetBitmap(new PixelSize(720,460));
            var p = new RegionPicker(sample,_=>throw new IOException("Unexpected guide output"))
            {
                guides = new CaptureGuideSettings(), recalled = new PixelRect(96,80,202,112)
            };
            var owner = new Window { Width=720,Height=460,Content=p.Surface(),WindowDecorations=WindowDecorations.None };
            owner.Show();
            try
            {
                await InkUndoCase.Until(()=>p.Bounds.Width>=550 && p.Bounds.Height>=350,"guide overlay",stop);
                foreach (bool dark in new[]{ false,true })
                {
                    owner.RequestedThemeVariant=dark?ThemeVariant.Dark:ThemeVariant.Light;
                    await InkUndoCase.Until(()=>p.Dark==dark,"guide theme",stop);
                    var area=p.ContentRect();
                    p.hasPointer=true;
                    p.cursor=new Point(Math.Round(area.X+area.Width*.64),Math.Round(area.Y+area.Height*.72));
                    p.SetGuideModifier(true);
                    using var image=new RenderTargetBitmap(new PixelSize((int)p.Bounds.Width,(int)p.Bounds.Height),new Vector(96,96));
                    using (var drawing=image.CreateDrawingContext()) p.DrawGuides(drawing,area);
                    using var stream=new MemoryStream();
                    image.Save(stream,new PngBitmapEncoderOptions());
                    File.WriteAllBytes(Path.Combine(Root,dark?"guide-night.png":"guide-day.png"),stream.ToArray());
                    using var rendered=SKBitmap.Decode(stream.ToArray()) ?? throw new IOException("Missing guide pixels");
                    // AuroraTheme.cs 16–17, SelectionGuides.cs 39 and 104.
                    var color=dark?new SKColor(124,238,192):new SKColor(20,104,79);
                    var lens=p.LensBounds(area);
                    var edge=rendered.GetPixel((int)lens.Center.X,(int)lens.Y);
                    Check(edge==color,$"F01-15 {dark} opaque lens border {edge}");
                    var box=p.GuideSelection(area);
                    var x=(int)box.Center.X;
                    bool Mint(SKColor pixel) => pixel.Alpha is >62 and <=213 &&
                        Math.Abs(pixel.Red-color.Red)<=3 && Math.Abs(pixel.Green-color.Green)<=3 && Math.Abs(pixel.Blue-color.Blue)<=3;
                    Check(Enumerable.Range((int)area.Y+2,40).Count(y=>Mint(rendered.GetPixel(x,y)) ||
                        Mint(rendered.GetPixel(x-1,y)))>8,$"F01-15 {dark} dashed centre uses translucent theme colour");
                }
            }
            finally { owner.Close(); }
            return;
        }

        // Synthetic frames only. No desktop/snap source, pointer provider,
        // system bindings, clipboard sink or destination command is installed.
        using var frame = new SKBitmap(1000,620,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.SteelBlue);
        var bounds = new PixelRect(0,0,frame.Width,frame.Height);
        var calls = new List<RegionAction>();
        foreach (bool direct in new[]{false,true})
        {
            using var layers = new Layers(_=>{},null,()=>false);
            var result = Select(frame,bounds,revoked:stop,picked:_=>{},layers:layers,action:direct?null:calls.Add);
            Window? Owner() => app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
            await InkUndoCase.Until(()=>Owner()?.ClientSize.Width>0 || result.IsCompleted,"key picker",stop);
            if (result.IsFaulted) await result;
            var owner = Owner() ?? throw new IOException("Missing detail picker");
            try
            {
                var p = owner.GetVisualDescendants().OfType<RegionPicker>().Single();
                var cmd = OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control;
                if (direct)
                {
                    InkUndoCase.KeyPress(p,Key.A,cmd);
                    Check(await result.WaitAsync(stop)==bounds && calls.Count==0 && p.Child==null,
                        "F01-02/12 select all accepts immediate mode without an action bar");
                    continue;
                }
                var box=new PixelRect(80,40,357,203);
                p.recalled=box;
                foreach (var key in new[]{Key.P,Key.O,Key.T,Key.Q,Key.L})
                {
                    InkUndoCase.KeyPress(p,key,key==Key.L?KeyModifiers.Shift:KeyModifiers.None);
                    Check(!result.IsCompleted && calls.Count==0 && !p.reviewingText && p.recalled==box,
                        $"F01-28/29 no implicit output from {key}");
                }
                if (OperatingSystem.IsMacOS())
                {
                    InkUndoCase.KeyPress(p,Key.Right,cmd);
                    Check(p.recalled==new PixelRect(80,40,358,203),"F01-09 Command expands right by one source pixel");
                }
                InkUndoCase.KeyPress(p,Key.Escape);
                Check(await result.WaitAsync(stop)==null && calls.Count==0,"F01-19 no stale delivery after cancel");
            }
            finally { if (owner.IsVisible) owner.Close(); }
        }
    }
}
#endif
