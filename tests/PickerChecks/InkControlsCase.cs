#if CLASSIC_NATIVE
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // S28 covers mosaic sampling, S33 covers the basic editor workflow. Use
    // the workbench commands here to test keyboard input and history boundaries.
    internal async Task CheckInkControls(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || tray!=null || canReactivate || registered.Count!=0 ||
            source!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected an isolated empty workbench");
        var parts=(Environment.GetEnvironmentVariable("FLYPIN_INK_CONTROLS") ?? "text,mosaic").Split(',');
        if (parts.Except(["text","mosaic","mac-ime","linux-ime","wayland-ime","windows-ime"]).Any() || parts.Distinct().Count()!=parts.Length)
            throw new ArgumentException("Unknown or repeated ink controls case");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token=limit.Token;
        Task Wait(Func<bool> condition,string why)=>InkUndoCase.Until(condition,why,token);
        bool Ready()=>!editingInk && pendingPreview.IsCompleted && boardText==null &&
            CaptureDialog==null && preview!=null && board!=null && editorMarks.SequenceEqual(board.Marks);
        static void Press(Button b)
        {
            if (!b.IsEffectivelyVisible || !b.IsEffectivelyEnabled) throw new IOException("Unavailable "+b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static TextBox Text(Window dialog,string name)=>dialog.GetVisualDescendants().OfType<TextBox>().Single(b=>b.Name==name);
        static void TypeLabel(TextBox field,string value)=>
            field.RaiseEvent(new TextInputEventArgs { RoutedEvent=InputElement.TextInputEvent,Text=value });
        async Task<Window> Open(string title)
        {
            Window? Dialog()=>OwnedWindows.SingleOrDefault(w=>w.IsVisible && w.Title==title && w.ClientSize.Height>100);
            await Wait(()=>Dialog()!=null,"missing "+title);
            var dialog=Dialog()!;
            dialog.UpdateLayout();
            return dialog;
        }
        async Task<Window> Style()
        {
            Press(boardCommands["编辑样式"]);
            return await Open("编辑标注");
        }
        foreach (var part in parts)
        {
            var frame=new SKBitmap(480,300,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(SKColors.White);
            if (part=="mosaic")
                for (int y=32;y<180;y++)
                    for (int x=30;x<240;x++)
                        frame.SetPixel(x,y,new SKColor((byte)x,(byte)y,(byte)(x>y ? 30 : 180)));
            SetSource(frame);
            Show();
            try
            {
                await Wait(()=>preview!=null && pendingPreview.IsCompleted && PreviewArea.Bounds.Width>100,"workbench canvas");
                using var mouse=new InkEditInput(PreviewArea,BoardPosition);
                Press(boardButtons[part=="mosaic"?PinTool.Mosaic:PinTool.Text]);
                if (part is "linux-ime" or "wayland-ime" or "windows-ime")
                {
                    if (part=="linux-ime") RequirePinXvfb();
                    var platform=part=="linux-ime"?"X11":part=="windows-ime"?"Windows":"Wayland";
                    Func<Window,TextBox,bool,CancellationToken,Task> type=part=="linux-ime"?TypeLinuxPinyin:part=="windows-ime"?TypeWindowsPinyin:TypeWaylandPinyin;
                    mouse.Click(62,66);
                    var add=await Open("添加文字");
                    await type(add,Text(add,"annotationText"),false,token);
                    await Wait(()=>!add.IsVisible && Ready() && editorMarks.Length==1,"Return commits only the new annotation");
                    var original=editorMarks.Single();
                    Check(original.Label?.Text=="A 你好" && pinEditor==null,$"F02-09 {platform} one mixed label");
                    Press(boardButtons[PinTool.Select]);
                    mouse.Click(68,72);
                    var style=await Style();
                    await type(style,Text(style,"markText"),true,token);
                    Check(style.IsVisible && editorMarks.Single()==original && pinEditor==null &&
                        !app.Windows.OfType<SaveWindow>().Any(w=>w!=this),$"F02-09 {platform} Ctrl+S did not deliver");
                    Press(style.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="applyMarkStyle"));
                    await Wait(()=>!style.IsVisible && Ready() && editorMarks.Single()!=original,"Apply re-edited text");
                    Check(editorMarks.Single().Label?.Text.ReplaceLineEndings("\n")=="A 你好\n你好",
                        $"F02-09 {platform} multiline edit applied once");
                    continue;
                }
                if (part=="mac-ime")
                {
                    mouse.Click(62,66);
                    var add=await Open("添加文字");
                    var initialField=Text(add,"annotationText");
                    initialField.Focus();
                    await TypeMacPinyin(add,initialField,false,token,async ()=>
                    {
                        await Wait(()=>!add.IsVisible && Ready() && editorMarks.Length==1,"native Enter accepts 添加文字");
                        var original=editorMarks.Single();
                        Check(original.Label?.Text=="A 你好" && pinEditor==null,"F02-09 native Pinyin committed one label");
                        Press(boardButtons[PinTool.Select]);
                        mouse.Click(68,72);
                        var style=await Style();
                        var message=Text(style,"markText");
                        await TypeMacPinyin(style,message,true,token);
                        Check(style.IsVisible && editorMarks.Single()==original && pinEditor==null &&
                            !app.Windows.OfType<SaveWindow>().Any(w=>w!=this),"F02-09 editor kept save shortcut");
                        Press(style.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="applyMarkStyle"));
                        await Wait(()=>!style.IsVisible && Ready() && editorMarks.Single()!=original,"native edit committed");
                        Check(editorMarks.Single().Label?.Text.ReplaceLineEndings("\n")=="A 你好\n你好",
                            "F02-09 native Pinyin multiline second edit applied once");
                    });
                    continue;
                }
                if (part=="text")
                {
                    mouse.Click(62,66);
                    var prompt=await Open("添加文字");
                    var input=Text(prompt,"annotationText");
                    // JadeDialog.cs:32 and AuroraWindow.cs:89, at the actual output DPI.
                    Check(Math.Abs(prompt.ClientSize.Width-410)*prompt.RenderScaling<=1.001 &&
                        Math.Abs(prompt.ClientSize.Height-190)*prompt.RenderScaling<=1.001 &&
                        AutomationProperties.GetName(input)=="要写在图上的文字" && !input.AcceptsReturn,
                        $"F02-09 添加文字 prompt {prompt.ClientSize} at {prompt.RenderScaling}");
                    input.Focus();
                    TypeLabel(input,"A ");
                    var request=new TextInputMethodClientRequestedEventArgs { RoutedEvent=InputElement.TextInputMethodClientRequestedEvent };
                    input.RaiseEvent(request);
                    var client=request.Client ?? throw new IOException("No annotation text input client");
                    client.SetPreeditText("cuo",3);
                    client.SetPreeditText("",0);
                    TypeLabel(input,"\u001b"); // Wayland may also deliver the consumed Escape as text.
                    Check(input.Text=="A " && prompt.IsVisible && boardText==input && editorMarks.Length==0,
                        "F02-09 cancelled preedit and consumed Escape leave the earlier input and prompt intact");
                    client.SetPreeditText("fuhe",4);
                    client.SetPreeditText("",0);
                    TypeLabel(input,"复核");
                    await Snap(prompt,"add-text");
                    InkUndoCase.KeyPress(input,Key.Enter);
                    await Wait(()=>!prompt.IsVisible && Ready() && editorMarks.Length==1,"Enter accepts 添加文字");
                    var first=editorMarks.Single();
                    Check(first.Label is { Text:"A 复核",EffectiveSize:16.603f } && pinEditor==null,
                        "F02-09 next composition commits once to the image on Enter");
                    Press(boardButtons[PinTool.Select]);
                    mouse.Click(68,72);
                    var edit=await Style();
                    var size=Text(edit,"markSize");
                    var field=Text(edit,"markText");
                    Check(size.Text==16.603m.ToString("0.00",CultureInfo.CurrentCulture) &&
                        ScrollViewer.GetVerticalScrollBarVisibility(field)==ScrollBarVisibility.Visible,
                        "F02-09 two visible decimal places and vertical scrolling for the multiline editor");
                    field.Focus();
                    field.SelectionStart=field.SelectionEnd=field.CaretIndex=field.Text!.Length;
                    InkUndoCase.KeyPress(field,Key.Enter);
                    TypeLabel(field,"B 通过");
                    InkUndoCase.KeyPress(field,Key.S,OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
                    Check(edit.IsVisible && field.Text?.ReplaceLineEndings("\n")=="A 复核\nB 通过" &&
                        editorMarks.Single()==first && pinEditor==null && !app.Windows.OfType<SaveWindow>().Any(w=>w!=this),
                        "F02-09 Enter adds a line, save shortcut stays inside the editor");
                    await Snap(edit,"text-precision");
                    Press(edit.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="applyMarkStyle"));
                    await Wait(()=>!edit.IsVisible && Ready() && editorMarks[0]!=first,"apply multiline change");
                    var applied=editorMarks.Single();
                    Check(applied.Label?.Text.ReplaceLineEndings("\n")=="A 复核\nB 通过" &&
                        applied.Label.EffectiveSize==16.603f,"F02-09 editing only text preserves the exact original size");
                    var discard=await Style();
                    var draft=Text(discard,"markText");
                    draft.Focus();
                    draft.Text="不要提交";
                    InkUndoCase.KeyPress(draft,Key.Escape);
                    await Wait(()=>!discard.IsVisible && Ready(),"Escape dismisses secondary edit");
                    Press(boardCommands["撤销标注"]);
                    await Wait(()=>Ready() && editorMarks.Length==1 && editorMarks[0]==first,"undo only applied edit");
                    Check(board!.CanRedo && !capturing && pinEditor==null,
                        "F02-09 Escape adds no history and one undo restores the first label");
                }
                else
                {
                    mouse.Drag(42,55,227,169);
                    await Wait(()=>Ready() && editorMarks.Length==1,"workbench mosaic drag");
                    var initial=source!.Bytes;
                    Press(boardButtons[PinTool.Select]);
                    mouse.Click(82,76);
                    var edit=await Style();
                    var input=Text(edit,"markWidth");
                    Button Step(string title)=>edit.GetVisualDescendants().OfType<Button>().Single(b=>
                        AutomationProperties.GetName(b)=="块大小（像素），"+title);
                    var plus=Step("增加");
                    var minus=Step("减少");
                    input.Text="127";
                    Press(plus);
                    Press(plus);
                    Check(input.Text=="128" && plus.VerticalContentAlignment==Avalonia.Layout.VerticalAlignment.Center &&
                        minus.VerticalContentAlignment==Avalonia.Layout.VerticalAlignment.Center,
                        "F02-12 centred stepper buttons clamp plus at 128");
                    input.Text="3";
                    Press(minus);
                    input.Focus();
                    InkUndoCase.KeyPress(input,Key.Down);
                    Check(input.Text=="2" && source.Bytes.SequenceEqual(initial) && editorMarks.Single().Width==28,
                        "F02-12 keyboard and minus clamp at 2 with no draft repaint");
                    input.Text="17";
                    InkUndoCase.KeyPress(input,Key.Up);
                    if (input.Text!="18") throw new IOException("Mosaic Up did not step to 18");
                    await Snap(edit,"mosaic-control");
                    InkUndoCase.KeyPress(input,Key.Enter);
                    await Wait(()=>!edit.IsVisible && Ready() && editorMarks.Single().Width==18,"apply mosaic on Enter");
                    var changed=source.Bytes;
                    Check(!initial.SequenceEqual(changed) && uncropped==frame &&
                        source.GetPixel(42,55)==frame.GetPixel(51,64) && source.GetPixel(226,168)==frame.GetPixel(224,166) &&
                        source.GetPixel(227,168)==frame.GetPixel(227,168),
                        "F02-12 first and clipped last block change in the committed workbench view only");
                    Press(boardCommands["撤销标注"]);
                    await Wait(()=>Ready() && editorMarks.Single().Width==28,"undo mosaic size");
                    if (!initial.SequenceEqual(source.Bytes)) throw new IOException("Undo changed original mosaic output");
                    Press(boardCommands["重做"]);
                    await Wait(()=>Ready() && editorMarks.Single().Width==18,"redo mosaic size");
                    Check(changed.SequenceEqual(source.Bytes) && uncropped==frame,
                        "F02-12 one undo and one redo restore the two exact composites and unchanged base");
                }
            }
            finally
            {
                foreach (var dialog in OwnedWindows.ToArray()) dialog.Close(false);
                Hide();
            }
        }
    }

}
#endif
