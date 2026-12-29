#if CLASSIC_NATIVE
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Use the actual control's text input client. No native input method, global
// input or clipboard is involved. The Enter probe records whether it reached
// the focused editor unhandled, before any default button could act on it.
internal static class CompositionProbe
{
    internal static async Task Compose(TextBox field,string name,Action verify,CancellationToken token)
    {
        field.Focus();
        await InkUndoCase.Until(()=>field.IsFocused,name+" focus",token);
        var before=field.Text ?? "";
        field.SelectionStart=field.SelectionEnd=field.CaretIndex=before.Length;
        var request=new TextInputMethodClientRequestedEventArgs { RoutedEvent=InputElement.TextInputMethodClientRequestedEvent };
        field.RaiseEvent(request);
        var client=request.Client ?? throw new IOException(name+" missing text client");
        var presenter=field.GetVisualDescendants().OfType<TextPresenter>().Single();
        bool received=false;
        void Record(object? sender,KeyEventArgs e) { received=e.Key==Key.Enter && !e.Handled; }
        client.SetPreeditText("zhongwen",8);
        field.AddHandler(InputElement.KeyDownEvent,Record,RoutingStrategies.Tunnel,true);
        try { InkUndoCase.KeyPress(field,Key.Enter); }
        finally { field.RemoveHandler(InputElement.KeyDownEvent,Record); }
        verify();
        Check(received && presenter.PreeditText=="zhongwen" && field.IsFocused && field.Text==before,
            $"F10-26 {name} Enter reached the active editor before handling, preserved preedit and draft (received={received}, preedit={presenter.PreeditText}, focused={field.IsFocused})");
        client.SetPreeditText("",0);
        field.RaiseEvent(new TextInputEventArgs { RoutedEvent=InputElement.TextInputEvent,Text="中文" });
        Check(field.Text==before+"中文" && string.IsNullOrEmpty(presenter.PreeditText),
            "F10-26 "+name+" committed once without inserting a line break");
    }

    internal static async Task<MenuItem[]> Menu(Control control,bool images,CancellationToken token)
    {
        var menu=control.ContextMenu ?? throw new IOException("Missing text context menu");
        menu.Open(control);
        await InkUndoCase.Until(()=>menu.IsOpen && menu.Bounds.Width>0,"text menu",token);
        var actions=menu.Items.OfType<MenuItem>().ToArray();
        string[] expected=["撤销","剪切","复制","粘贴","删除","全选"];
        if (images) expected=[..expected,"添加原图","粘贴图片"];
        if (!actions.Select(a=>a.Header as string).SequenceEqual(expected))
            throw new IOException("Wrong text menu: "+string.Join("/",actions.Select(a=>a.Header)));
        return actions;
    }

    internal static async Task Editable(TextBox field,string name,CancellationToken token)
    {
        var sample=field.Text ?? throw new IOException(name+" needs text");
        field.Focus();
        await InkUndoCase.Until(()=>field.IsFocused,name+" menu focus",token);
        field.SelectionStart=field.SelectionEnd=field.CaretIndex=sample.Length;
        SaveWindow.EditorClipboardText=false;
        var items=await Menu(field,name=="draft",token);
        try
        {
            Check(items[0].IsEnabled==field.CanUndo && items.Skip(1).Take(4).All(a=>!a.IsEnabled) && items[5].IsEnabled,
                "F10-26 "+name+" collapsed, no text format, plain menu and select all");
            items[5].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (field.SelectedText!=sample) throw new IOException(name+" Select All");
        }
        finally { field.ContextMenu!.Close(); }
        field.Focus();
        field.SelectionStart=sample.Length-1;
        field.SelectionEnd=sample.Length;
        SaveWindow.EditorClipboardText=true;
        items=await Menu(field,name=="draft",token);
        try
        {
            Check(items[0].IsEnabled==field.CanUndo && items.Skip(1).Take(5).All(a=>a.IsEnabled),
                "F10-26 "+name+" selection and advertised text enable cut/copy/paste/delete/select all");
            items[4].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (field.Text!=sample[..^1]) throw new IOException(name+" did not delete just the selection");
        }
        finally { field.ContextMenu!.Close(); SaveWindow.EditorClipboardText=false; }
        field.Focus();
        items=await Menu(field,name=="draft",token);
        try
        {
            if (!items[0].IsEnabled) throw new IOException(name+" Delete unavailable to Undo");
            items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(field.Text==sample,"F10-26 "+name+" delete and undo restore the field");
        }
        finally { field.ContextMenu!.Close(); }
    }
}

public partial class SaveWindow
{
    internal async Task CheckTextCompositionWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || source!=null || questions!=null || LanguageService.Vision!=null ||
            ForegroundFullscreen.TestForegroundSource!=null || EditorClipboardText!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Detached empty workbench required");
        string[] all=["note","save","draft","result"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_TEXT_COMPOSITION_WIN")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected note,save,draft,result");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=deadline.Token;
        async Task Activate(Window window,TextBox input)
        {
            await InkUndoCase.Until(()=>window.IsVisible && input.IsEffectivelyVisible && input.Bounds.Width>0,
                "map "+input.Name,token);
            var handle=RegionPicker.ReleaseHandle(window);
            CaptureFocus.SetActiveWindow(handle);
            CaptureFocus.SetFocus(handle);
            input.Focus();
            await InkUndoCase.Until(()=>window.IsActive && input.IsFocused,"activate "+input.Name,token);
        }
        EditorClipboardText=false;
        ForegroundFullscreen.TestForegroundSource=()=>0;
        try
        {
            foreach (string route in routes.OrderBy(s=>s=="note"))
            {
                if (route is "draft" or "result")
                {
                    var chat=new QuestionWindow(this);
                    try
                    {
                        chat.Show();
                        await Activate(chat,chat.Draft);
                        await chat.CheckComposedQuestion(route,token);
                    }
                    finally { chat.Close(); }
                    continue;
                }
                using var sample=new SKBitmap(207,112,SKColorType.Bgra8888,SKAlphaType.Premul);
                sample.Erase(SKColors.OrangeRed);
                if (route=="note")
                {
                    SetSource(sample.Copy());
                    Show();
                    await pendingPreview.WaitAsync(token);
                    var note=workbenchNote!;
                    await Activate(this,note);
                    note.Text="当天记录";
                    await CompositionProbe.Editable(note,route,token);
                    await CompositionProbe.Compose(note,route,()=>
                    {
                        if (pinEditor!=null || !IsVisible || savingImage) throw new IOException("Unexpected workbench action");
                    },token);
                    InkUndoCase.KeyPress(note,Key.Enter);
                    Check(note.Text?.ReplaceLineEndings("\n")=="当天记录中文\n" && note.IsFocused && pinEditor==null,
                        "F10-26 ordinary Enter in workbench note inserts one newline");
                    continue;
                }
                string initial=Directory.CreateDirectory(Path.Combine(Root,"图片目录")).FullName;
                string final=Directory.CreateDirectory(initial+"中文").FullName;
                var opening=ShowImageSave(sample,null);
                await InkUndoCase.Until(()=>pinEditor is { IsVisible:true },"show image save",token);
                var editor=pinEditor!;
                try
                {
                    editor.Format.SelectedIndex=0;
                    editor.Folder.Text=initial;
                    editor.Stem.Text="保存测试";
                    await Activate(editor,editor.Folder);
                    await editor.pendingPreview.WaitAsync(token);
                    await InkUndoCase.Until(()=>editor.Save.IsEnabled && editor.encoded!=null,"save enabled",token);
                    void NoSave()
                    {
                        if (!editor.IsVisible || editor.savingImage || editor.waitingToSave || opening.IsCompleted ||
                            Directory.EnumerateFiles(initial).Any() || Directory.EnumerateFiles(final).Any())
                            throw new IOException("Preedit Enter saved a file");
                    }
                    foreach (var (input,label) in new[] { (editor.Folder,"path"), (editor.Stem,"filename") })
                    {
                        await CompositionProbe.Editable(input,label,token);
                        await CompositionProbe.Compose(input,label,NoSave,token);
                        NoSave();
                    }
                    InkUndoCase.KeyPress(editor.Stem,Key.Enter);
                    await opening.WaitAsync(token);
                    Check(File.Exists(Path.Combine(final,"保存测试中文.png")) && Directory.EnumerateFiles(final).Count()==1 &&
                        !Directory.EnumerateFiles(initial).Any(),"F10-26 Enter after commits saves once in the composed directory");
                }
                finally { if (editor.IsVisible) editor.Close(); }
            }
        }
        finally
        {
            EditorClipboardText=null;
            ForegroundFullscreen.TestForegroundSource=null;
        }
    }
}

public partial class QuestionWindow
{
    private sealed class CompositionReply : HttpMessageHandler
    {
        internal int Calls;
        internal string? Last;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            if (request.RequestUri?.Host!="chat.invalid" || request.Headers.Authorization!=null)
                throw new IOException("Unexpected conversation target");
            using var payload=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
            Last=payload.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                """{"choices":[{"message":{"content":"这是一段回答"},"finish_reason":"stop"}]}""",
                Encoding.UTF8,"application/json") };
        }
    }

    internal async Task CheckComposedQuestion(string route,CancellationToken token)
    {
        if (connection!=null || queue.Count!=0 || history.Count!=0 || pending.Count!=0)
            throw new IOException("Empty offline question required");
        if (route=="result")
        {
            Transcript.Begin("我","问题",null);
            DisplayTurn("我\n问题\n\n回答\n这是一段回答\n\n",true);
            await InkUndoCase.Until(()=>Transcript.GetVisualDescendants().OfType<Border>()
                .Any(b=>b.Name=="answerBubble" && b.Bounds.Width>0),"real answer bubble",token);
            var bubble=Transcript.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="answerBubble");
            var body=bubble.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            var items=await CompositionProbe.Menu(body,false,token);
            try
            {
                Check(items.Take(5).All(i=>!i.IsEnabled) && items[5].IsEnabled,"F10-26 unselected answer allows select all only");
                items[5].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally { body.ContextMenu!.Close(); }
            items=await CompositionProbe.Menu(body,false,token);
            try
            {
                Check(body.Text=="这是一段回答" && Math.Abs(body.SelectionEnd-body.SelectionStart)==body.Text.Length &&
                    items.Where(i=>i.IsEnabled).Select(i=>i.Header as string).SequenceEqual(["复制","全选"]),
                    "F10-26 selected read-only answer has Chinese copy and select all, no write actions");
            }
            finally { body.ContextMenu!.Close(); }
            return;
        }
        using var reply=new CompositionReply();
        using var transport=new HttpClient(reply);
        captureTestTransport=transport;
        connection=ChatConnection.Create("https://chat.invalid/v1/chat/completions","local","");
        Draft.Text="追问";
        await CompositionProbe.Editable(Draft,route,token);
        await CompositionProbe.Compose(Draft,route,()=>
        {
            if (reply.Calls!=0 || running!=null || queue.Count!=0 || history.Count!=0)
                throw new IOException("Preedit Enter dispatched the draft");
        },token);
        InkUndoCase.KeyPress(Draft,Key.Enter);
        await InkUndoCase.Until(()=>history.Count==1 && queue.Count==0 && running==null,"ordinary Enter submit",token);
        Check(reply.Calls==1 && reply.Last=="追问中文","F10-26 Enter after commit sends exactly one complete draft to memory transport");
        var paused=new Turn("待发",[],[]);
        queue.Enqueue(paused);
        RefreshActions();
        Draft.Text="排队";
        await CompositionProbe.Compose(Draft,"queued draft",()=>
        {
            if (reply.Calls!=1 || queue.Count!=1 || !ReferenceEquals(queue.Peek(),paused)) throw new IOException("Preedit changed queue");
        },token);
        InkUndoCase.KeyPress(Draft,Key.Enter);
        Check(queue.Count==2 && queue.Last().Text=="排队中文" && reply.Calls==1 && string.IsNullOrEmpty(Draft.Text),
            "F10-26 preedit keeps the paused queue intact, committed Enter enqueues exactly once");
    }
}
#endif
