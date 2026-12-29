#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class WindowsImeSession
{
    // Call only our own observer with synthetic boundaries. Never send a
    // native input message or request a system input context.
    internal static void Signal(TextBox input,bool begin)
    {
        if (!editors.TryGetValue(input,out var observer) || observer.owner is not { IsActive:true } owner ||
            TopLevel.GetTopLevel(input) != owner || !input.IsFocused)
            throw new IOException("Missing focused editor in private window");
        bool handled = false;
        observer.Observe(RegionPicker.ReleaseHandle(owner),begin ? Start : End,0,0,ref handled);
        if (handled || Active(input) != begin) throw new IOException("Composition lifecycle was not observed");
    }

    internal static bool Released(TextBox input) => editors.TryGetValue(input,out var state) &&
        !state.composing && state.owner == null;

    internal static void Gap(TextBox input)
    {
        var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
        if (!string.IsNullOrEmpty(presenter.PreeditText)) throw new IOException("Expected empty preedit before start");
        string? original = input.Text;
        input.SelectionStart = input.SelectionEnd = input.CaretIndex = original?.Length ?? 0;
        Signal(input,true);
        InkUndoCase.KeyPress(input,Key.Enter);
        if (!Active(input) || original != input.Text) throw new IOException("Enter changed the input before preedit");
        var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        input.RaiseEvent(request);
        var client = request.Client ?? throw new IOException("Missing text input client");
        client.SetPreeditText("pin",3);
        InkUndoCase.KeyPress(input,Key.Enter,KeyModifiers.Control);
        if (!Active(input) || original != input.Text) throw new IOException("Ctrl+Enter changed a composing input");
        client.SetPreeditText("",0);
        InkUndoCase.KeyPress(input,Key.Enter,KeyModifiers.Control);
        InkUndoCase.KeyPress(input,Key.Escape);
        if (!Active(input) || original != input.Text || !string.IsNullOrEmpty(presenter.PreeditText))
            throw new IOException("Input changed before the composition ended");
    }
}

public partial class SaveWindow
{
    internal async Task CheckImeSessionWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all = ["prompt","pin","save","draft"];
        var cases = Environment.GetEnvironmentVariable("FLYPIN_IME_SESSION_WIN")?.Split(',') ?? all;
        if (cases.Except(all).Any() || cases.Distinct().Count() != cases.Length ||
            app.MainWindow != this || !workbench || IsVisible || closed || capturing || source != null ||
            canReactivate || tray != null || registered.Count != 0 || questions != null || LanguageService.Vision != null ||
            ForegroundFullscreen.TestForegroundSource != null || EditorClipboardText != null ||
            Portable.Data != Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Clean isolated Windows workbench required");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = limit.Token;
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);
        async Task FocusEditor(Window window,TextBox input)
        {
            ProfileTestDesktop.Require();
            await Wait(() => window.IsVisible && input.IsEffectivelyVisible && input.Bounds.Width > 0,"map editor");
            var own = RegionPicker.ReleaseHandle(window);
            CaptureFocus.SetActiveWindow(own);
            CaptureFocus.SetFocus(own);
            input.Focus();
            await Wait(() => window.IsActive && input.IsFocused && CaptureFocus.GetFocus() == own,"focus own editor");
        }
        EditorClipboardText = false;
        ForegroundFullscreen.TestForegroundSource = () => 0;
        try
        {
            foreach (string route in cases)
            {
                if (route == "prompt")
                {
                    var input = new TextBox { Text = "标注 A" };
                    var prompt = AnnotationPrompt(input,false);
                    var answer = ShowCapturableDialog<bool>(prompt,this);
                    try
                    {
                        await FocusEditor(prompt,input);
                        WindowsImeSession.Gap(input);
                        Check(!answer.IsCompleted && prompt.IsVisible,"F02-09 empty preedit transitions cannot accept or cancel the prompt");
                        WindowsImeSession.Signal(input,false);
                        InkUndoCase.KeyPress(input,Key.Escape);
                        Check(!await answer.WaitAsync(token) && WindowsImeSession.Released(input),
                            "F02-09 Escape after composition end cancels the prompt and removes the observer");
                    }
                    finally { if (prompt.IsVisible) prompt.Close(false); }
                    continue;
                }
                if (route == "draft")
                {
                    var chat = new QuestionWindow(this);
                    try
                    {
                        chat.Show();
                        await FocusEditor(chat,chat.Draft);
                        await chat.CheckImeDraftGap(token);
                        await FocusEditor(chat,chat.Draft);
                        WindowsImeSession.Signal(chat.Draft,true);
                    }
                    finally { chat.Close(); }
                    Check(WindowsImeSession.Released(chat.Draft),"F10-26 closing a composing question clears its session");
                    continue;
                }
                using var pixels = new SKBitmap(384,218,SKColorType.Bgra8888,SKAlphaType.Premul);
                pixels.Erase(SKColors.Teal);
                if (route == "pin")
                {
                    var pin = new PinWindow(CopyPreview(pixels),Report) { SessionOwner = this };
                    var originalCopy = copyDialog;
                    var snapshots = new List<Window>();
                    copyDialog = (window,_) => { snapshots.Add(window); return Task.FromResult(false); };
                    try
                    {
                        pin.Show();
                        await Wait(() => pin.IsVisible && pin.Bounds.Width > 0,"pin");
                        pin.BeginAnnotation();
                        await Wait(() => pin.ImeInkReady,"pin canvas");
                        using var mouse = pin.ImeInkInput();
                        async Task<(Window Dialog,TextBox Field)> Open(PinTool tool,string title,int x,int y,bool edit=false)
                        {
                            pin.ClickPinTool(tool);
                            mouse.Click(x,y,edit ? 2 : 1);
                            Window? Current() => pin.OwnedWindows.OfType<Window>().SingleOrDefault(w => w.Title == title && w.IsVisible);
                            await Wait(() => Current() != null,title);
                            var dialog = Current()!;
                            var field = dialog.GetVisualDescendants().OfType<TextBox>().Single();
                            await FocusEditor(dialog,field);
                            Check(field.AcceptsReturn == edit && (edit || (field.Name == "annotationText" &&
                                !dialog.CanResize && Math.Abs(dialog.ClientSize.Width-410)*dialog.RenderScaling <= 1.001 &&
                                Math.Abs(dialog.ClientSize.Height-190)*dialog.RenderScaling <= 1.001)),
                                $"F02-09 pin {title} {dialog.ClientSize}, multiline={field.AcceptsReturn}");
                            return (dialog,field);
                        }
                        async Task CloseWith(Window dialog,TextBox field,Key key,KeyModifiers mods=0)
                        {
                            InkUndoCase.KeyPress(field,key,mods);
                            await Wait(() => !dialog.IsVisible && pin.ImeInkReady && WindowsImeSession.Released(field),
                                $"return from {dialog.Title}");
                        }

                        var (cancel,draft) = await Open(PinTool.Watermark,"添加水印",165,132);
                        draft.Text = "不保留";
                        await CloseWith(cancel,draft,Key.Escape);
                        Check(pin.ImeMarks.Length == 0 && pin.ImeUndoCount == 0,"F02-09 Escape discards the watermark and leaves no undo entry");

                        var (dialog,field) = await Open(PinTool.Text,"添加文字",42,36);
                        field.Text = "图中 A";
                        InkUndoCase.KeyPress(field,Key.F1);
                        Check(snapshots.Count == 1 && snapshots[0] == dialog && field.Text == "图中 A" && dialog.IsVisible,
                            "F02-09 F1 routes the first pin prompt to the isolated receiver and retains the draft");
                        WindowsImeSession.Gap(field);
                        Check(dialog.IsVisible && pin.ImeMarks.Length == 0,"F02-09 pin Enter, Ctrl+Enter and Escape retained the pending label");
                        WindowsImeSession.Signal(field,false);
                        await CloseWith(dialog,field,Key.Enter);
                        Check(pin.ImeMarks is [{ Tool:PinTool.Text,Label.Text:"图中 A" }] && pin.ImeUndoCount == 1,
                            "F02-09 plain Enter after composition adds one text mark");

                        var (edit,multi) = await Open(PinTool.Select,"编辑文字",45,39,true);
                        Check(multi.Text == "图中 A","F02-09 double click reopens the existing pin label");
                        multi.Text = "图中 A\n第二行 B";
                        WindowsImeSession.Gap(multi);
                        Check(edit.IsVisible && pin.ImeMarks.Single().Label?.Text == "图中 A",
                            "F02-09 composition protects the multiline editor from early replacement");
                        WindowsImeSession.Signal(multi,false);
                        await CloseWith(edit,multi,Key.Enter,KeyModifiers.Control);
                        Check(pin.ImeMarks.Length == 1 && pin.ImeMarks[0].Label?.Text.ReplaceLineEndings("\n") == "图中 A\n第二行 B"
                            && pin.ImeUndoCount == 2,"F02-09 released Ctrl+Enter replaces one pin label with two lines");

                        var (watermark,water) = await Open(PinTool.Watermark,"添加水印",165,132);
                        Check(string.IsNullOrEmpty(water.Text),"F02-09 discarded watermark draft stays discarded");
                        water.Text = "水印 C";
                        await CloseWith(watermark,water,Key.Enter);
                        Check(pin.ImeMarks is [{ Tool:PinTool.Text },{ Tool:PinTool.Watermark,Label.Text:"水印 C" }]
                            && pin.ImeUndoCount == 3,"F02-09 plain Enter adds one watermark alongside the edited text");
                    }
                    finally
                    {
                        copyDialog = originalCopy;
                        pin.ExitSession(false);
                    }
                    continue;
                }
                string folder = Directory.CreateDirectory(Path.Combine(Root,"临时目录")).FullName;
                var saving = ShowImageSave(pixels,null);
                await Wait(() => pinEditor is { IsVisible:true },"private save dialog");
                var editor = pinEditor!;
                try
                {
                    editor.Folder.Text = folder;
                    editor.Stem.Text = "路径测试";
                    await FocusEditor(editor,editor.Folder);
                    await editor.pendingPreview.WaitAsync(token);
                    await Wait(() => editor.Save.IsEnabled && editor.encoded != null,"enabled save");
                    WindowsImeSession.Gap(editor.Folder);
                    await FocusEditor(editor,editor.Stem);
                    Check(WindowsImeSession.Released(editor.Folder) && !WindowsImeSession.Active(editor.Stem),
                        "F10-26 focus transfer releases the path composition without moving it to filename");
                    WindowsImeSession.Gap(editor.Stem);
                    Check(editor.IsVisible && !editor.savingImage && !editor.waitingToSave && !saving.IsCompleted &&
                        !Directory.EnumerateFileSystemEntries(folder).Any(),"F10-26 no save or cancel in either empty preedit interval");
                    WindowsImeSession.Signal(editor.Stem,false);
                    InkUndoCase.KeyPress(editor.Stem,Key.Escape);
                    await saving.WaitAsync(token);
                    Check(!editor.IsVisible && !Directory.EnumerateFileSystemEntries(folder).Any(),
                        "F10-26 only the Escape after composition end cancels save");
                }
                finally { if (editor.IsVisible) editor.Close(); }
            }
        }
        finally
        {
            EditorClipboardText = null;
            ForegroundFullscreen.TestForegroundSource = null;
        }
    }
}

internal sealed partial class PinWindow
{
    internal bool ImeInkReady => Editing && IsEnabled && PictureBounds().Width > 0 && palette?.Child != null;
    internal InkEditInput ImeInkInput() => new((Grid)preview!.Parent!,OnPin);
    internal PinMark[] ImeMarks => marks;
    internal int ImeUndoCount => undo.Count;
}

public partial class QuestionWindow
{
    internal async Task CheckImeDraftGap(CancellationToken token)
    {
        if (connection != null || queue.Count != 0 || pending.Count != 0 || history.Count != 0)
            throw new IOException("Empty local question required");
        using var reply = new CompositionReply();
        using var transport = new HttpClient(reply);
        captureTestTransport = transport;
        connection = ChatConnection.Create("https://chat.invalid/v1/chat/completions","local","");
        Draft.Text = "候选 A";
        WindowsImeSession.Gap(Draft);
        Check(IsVisible && reply.Calls == 0 && running == null && queue.Count == 0 && history.Count == 0,
            "F10-26 pending IME before and after visible preedit blocks submission and queuing");
        WindowsImeSession.Signal(Draft,false);
        InkUndoCase.KeyPress(Draft,Key.Enter,KeyModifiers.Control);
        await InkUndoCase.Until(() => history.Count == 1 && running == null,"Ctrl+Enter after end",token);
        Check(reply.Calls == 1 && reply.Last == "候选 A","F10-26 Ctrl+Enter after end sends once to memory transport");
    }
}
#endif
