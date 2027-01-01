#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Native inputs are confined to a disposable desktop and to the current foreground
// editor. The Python runner compares TIS state in two independent processes.
internal static class MacFieldProbe
{
    private static async Task Pointer(Window host,Control field,bool right,string name,CancellationToken token)
    {
        if (OperatingSystem.IsLinux()) await LinuxFieldInput.Focus(host,token);
        else if (OperatingSystem.IsWindows()) await HostedWinInput.Focus(host);
        else if (!host.IsActive) host.Activate();
        await InkUndoCase.Until(()=>(host.IsActive || OperatingSystem.IsLinux() && DesktopCapture.UsesPortal) && field.IsEffectivelyVisible && field.Bounds.Width>10 &&
            field.Bounds.Height>6,"map "+name,token);
        await Task.Delay(220,token);
        void Guard()
        {
            if (!host.IsActive || !field.IsEffectivelyVisible || TopLevel.GetTopLevel(field)!=host ||
                !MacPointer.MacCueAllowed()) throw new IOException("Lost Mac editor "+name);
        }
        var at=field.PointToScreen(new Point(Math.Min(13,field.Bounds.Width/2),Math.Min(14,field.Bounds.Height/2)));
        if (OperatingSystem.IsMacOS())
        {
            MacPointer.InkMouse(5,at,Guard);
            await Task.Delay(110,token);
        }
        bool received=false;
        void Pressed(object? sender,PointerPressedEventArgs e) =>
            received=e.GetCurrentPoint(field).Properties.IsRightButtonPressed==right;
        field.AddHandler(InputElement.PointerPressedEvent,Pressed,RoutingStrategies.Tunnel,true);
        try
        {
            if (OperatingSystem.IsLinux()) await LinuxFieldInput.Click(host,field,at,right,token);
            else if (OperatingSystem.IsWindows()) await HostedWinInput.Click(host,field,right);
            else
            {
                MacPointer.CueMouse(right,true,at,Guard);
                MacPointer.CueMouse(right,false,at,Guard);
            }
            await InkUndoCase.Until(()=>received,"native "+(right?"right":"left")+" click "+name,token);
        }
        finally { field.RemoveHandler(InputElement.PointerPressedEvent,Pressed); }
    }

    internal static async Task Menu(Window host,Control field,string name,CancellationToken token)
    {
        var editor=field as TextBox;
        var result=field as SelectableTextBlock;
        var menu=field.ContextMenu ?? throw new IOException("Missing menu "+name);
        var sample=editor?.Text ?? result?.Text ?? throw new IOException("No text "+name);
        if (sample.Length==0) throw new IOException("Empty "+name);
        if (editor!=null)
        {
            await Pointer(host,editor,false,name,token);
            await InkUndoCase.Until(()=>editor.IsFocused,"focus "+name,token);
            editor.SelectionStart=editor.SelectionEnd=editor.CaretIndex=sample.Length;
            await (host.Clipboard ?? throw new IOException("No hosted clipboard")).SetTextAsync("FlyPin 测试");
        }
        for (int pass=0;pass<2;pass++)
        {
            await Pointer(host,field,true,name,token);
            await InkUndoCase.Until(()=>menu.IsOpen && menu.Bounds.Width>0,"native menu "+name,token);
            try
            {
                var items=menu.Items.OfType<MenuItem>().ToArray();
                string[] expected=["撤销","剪切","复制","粘贴","删除","全选"];
                if (name=="draft") expected=[..expected,"添加原图","粘贴图片"];
                if (!items.Select(a=>a.Header as string).SequenceEqual(expected))
                    throw new IOException(name+" incorrect menu "+string.Join("/",items.Select(i=>i.Header)));
                if (editor!=null) await InkUndoCase.Until(()=>items[3].IsEnabled,"plain clipboard "+name,token);
                bool selection=pass==1;
                bool[] allowed=[editor?.CanUndo==true,editor!=null && selection,selection,editor!=null,
                    editor!=null && selection,true];
                if (!items.Take(6).Select(i=>i.IsEnabled).SequenceEqual(allowed))
                    throw new IOException($"{name} menu pass={pass} enabled="+string.Join(",",items.Take(6).Where(i=>i.IsEnabled).Select(i=>i.Header)));
                if (!selection) items[5].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                int length=editor?.SelectedText.Length ?? Math.Abs(result!.SelectionEnd-result.SelectionStart);
                Check(length==sample.Length && (editor?.Text ?? result?.Text)==sample,
                    $"F10-26 {name} native context menu {(selection?"selected":"collapsed")} and Select All");
            }
            finally { menu.Close(); }
            await InkUndoCase.Until(()=>!menu.IsOpen && host.IsActive,"return from menu "+name,token);
        }
    }

    internal static Task WithPinyin(Func<Task> body,CancellationToken token) =>
        OperatingSystem.IsMacOS()?MacPointer.WithPinyin(body,token):body();

    internal static Task Return(Window host,TextBox field,CancellationToken token)
    {
        if (OperatingSystem.IsLinux()) return LinuxFieldInput.Keys(host,field,true,token);
        if (OperatingSystem.IsWindows()) return HostedWinInput.Keys(host,field,"Return");
        MacPointer.ImeKey(host,field,36);
        return Task.CompletedTask;
    }

    internal static async Task<string> Compose(Window host,TextBox field,string name,Action verify,CancellationToken token)
    {
        var sample=field.Text ?? throw new IOException("No text "+name);
        if (!OperatingSystem.IsLinux() || !DesktopCapture.UsesPortal || !field.IsFocused)
            await Pointer(host,field,false,name,token);
        await InkUndoCase.Until(()=>field.IsFocused,"input focus "+name,token);
        field.SelectionStart=field.SelectionEnd=field.CaretIndex=sample.Length;
        var presenter=field.GetVisualDescendants().OfType<TextPresenter>().Single();
        bool Marked()=>!string.IsNullOrEmpty(presenter.PreeditText) ||
            OperatingSystem.IsWindows() && WindowsImeSession.Active(field);
        if (OperatingSystem.IsLinux()) await LinuxFieldInput.Keys(host,field,false,token);
        else if (OperatingSystem.IsWindows())
        {
            await HostedWinInput.SetPinyin(host,field);
            await HostedWinInput.Keys(host,field,"n","i","h","a","o");
        }
        else
        {
            await MacPointer.VerifyEditSource(token);
            foreach (ushort key in new ushort[]{45,34,4,0,31})
            {
                MacPointer.ImeKey(host,field,key);
                await Task.Delay(110,token);
            }
        }
        await Task.Delay(370,token);
        if (!Marked() || field.Text!=sample)
            throw new IOException($"{name} no native preedit marked={Marked()} text length={field.Text?.Length}");
        verify();
        await MacFieldProbe.Return(host,field,token);
        await Task.Delay(440,token);
        verify();
        // Native Return can accept phonetic text or the selected candidate.
        if (!field.IsFocused || !host.IsActive || Marked() ||
            !(field.Text==sample+"nihao" || field.Text==sample+"你好"))
            throw new IOException($"{name} Return focus={field.IsFocused} marked={Marked()} text length={field.Text?.Length}");
        Check(true,$"F10-26 {name} native marked Return committed once without outer action");
        return field.Text!;
    }
}

public partial class SaveWindow
{
    internal async Task CheckMacFields(IClassicDesktopStyleApplicationLifetime app)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        bool linux=OperatingSystem.IsLinux();
        bool windows=OperatingSystem.IsWindows();
        if (linux) LinuxFieldInput.RequireSeat();
        else if (windows) HostedWinInput.RequireSeat();
        var rid=linux?(DesktopCapture.UsesPortal?Path.Combine("gnome-order",Env("FLYPIN_MAC_FIELDS")!):"x11")
            :windows?"win-x64":ProfileTestDesktop.RequireProfileDesktop();
        var route=Env("FLYPIN_MAC_FIELDS");
        var workspace=Env("GITHUB_WORKSPACE")!;
        if ((!linux && !windows && (!OperatingSystem.IsMacOS() || rid!=Env("RID") || Env("FLYPIN_VERIFY_TIS")!="external" ||
                !MacPointer.MacCueAllowed())) ||
            (route is not ("note" or "save" or "draft" or "result") && !(linux && DesktopCapture.UsesPortal && route=="tray")) ||
            Root!=Path.Combine(workspace,"artifacts","parity",rid,(linux?"fields-linux-":windows?"fields-win-":"fields-mac-")+route) ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || !workbench || IsVisible || canReactivate ||
            capturing || tray!=null || registered.Count!=0 || source!=null || questions!=null ||
            LanguageService.Vision!=null || EditorClipboardText!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Isolated hosted editor required");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=deadline.Token;
        if (route is "draft" or "result")
        {
            var chat=new QuestionWindow(this);
            try
            {
                chat.Show();
                chat.Activate();
                await chat.CheckMacQuestionField(route,token);
            }
            finally { chat.Close(); }
            return;
        }
        using var sample=new SKBitmap(207,112,SKColorType.Bgra8888,SKAlphaType.Premul);
        sample.Erase(SKColors.OrangeRed);
        if (route=="note")
        {
            SetSource(sample.Copy());
            Show();
            await pendingPreview.WaitAsync(token);
            var note=workbenchNote!;
            note.Text="当天记录";
            await MacFieldProbe.Menu(this,note,route,token);
            await MacFieldProbe.WithPinyin(async ()=>
            {
                var text=await MacFieldProbe.Compose(this,note,route,()=>
                {
                    if (pinEditor!=null || !IsVisible || savingImage) throw new IOException("Unexpected workbench action");
                },token);
                await MacFieldProbe.Return(this,note,token);
                await InkUndoCase.Until(()=>note.Text?.ReplaceLineEndings("\n")==text+"\n","ordinary note newline",token);
                Check(note.IsFocused && pinEditor==null,"F10-26 ordinary note Return inserts one newline");
            },token);
            return;
        }
        if (route=="tray")
        {
            var pending=ShowImageSave(sample,null);
            await InkUndoCase.Until(()=>pinEditor is { IsVisible:true, IsActive:true },"automatic save focus",token);
            var traySave=pinEditor!;
            try
            {
                await Task.Delay(1100,token);
                Check(traySave.IsActive && !IsVisible && app.Windows.Count(w=>w.IsVisible)==1,
                    "F01-28 Wayland hidden workbench, one focused save window without anchor");
                await LinuxFieldInput.Click(traySave,traySave.Folder,default,false,token);
                await InkUndoCase.Until(()=>traySave.Folder.IsFocused,"native first path click",token);
                await LinuxFieldInput.Send(traySave,traySave.Folder,["Escape"],token);
                await pending.WaitAsync(token);
                Check(pinEditor==null && !IsVisible && !app.Windows.Any(w=>w.IsVisible) && traySave.exportedPath==null,
                    "F01-28 Wayland native Escape returned to hidden workbench without saving");
            }
            finally { if (traySave.IsVisible) traySave.Close(); }
            return;
        }
        string initial=Directory.CreateDirectory(Path.Combine(Root,"图片目录")).FullName;
        string[] folders=[initial,Directory.CreateDirectory(initial+"nihao").FullName,
            Directory.CreateDirectory(initial+"你好").FullName];
        if (OperatingSystem.IsLinux() && DesktopCapture.UsesPortal)
        {
            SetSource(sample.Copy());
            Show();
            await InkUndoCase.Until(()=>IsActive && IsVisible,"Wayland workbench active before save",token);
        }
        var opening=ShowImageSave(sample,null);
        await InkUndoCase.Until(()=>pinEditor is { IsVisible:true },"show save",token);
        var editor=pinEditor!;
        try
        {
            editor.Format.SelectedIndex=0;
            editor.Folder.Text=initial;
            editor.Stem.Text="保存测试";
            await editor.pendingPreview.WaitAsync(token);
            await InkUndoCase.Until(()=>editor.Save.IsEnabled && editor.encoded!=null,"save enabled",token);
            void NoSave()
            {
                if (!editor.IsVisible || editor.savingImage || editor.waitingToSave || opening.IsCompleted ||
                    folders.Any(f=>Directory.EnumerateFiles(f).Any()))
                    throw new IOException("Unexpected save during composition");
            }
            if (OperatingSystem.IsLinux() && DesktopCapture.UsesPortal)
            {
                await Task.Delay(950,token);
                editor.UpdateLayout();
                editor.AddHandler(InputElement.PointerPressedEvent,(_,e)=>
                    Check(true,$"Wayland save click {e.GetPosition(editor)} target={e.Source?.GetType().Name} folder={e.GetPosition(editor.Folder)}"),
                    RoutingStrategies.Tunnel,true);
            }
            await MacFieldProbe.Menu(editor,editor.Folder,"path",token);
            await MacFieldProbe.WithPinyin(async ()=>
            {
                var folder=await MacFieldProbe.Compose(editor,editor.Folder,"path",NoSave,token);
                await MacFieldProbe.Menu(editor,editor.Stem,"filename",token);
                var stem=await MacFieldProbe.Compose(editor,editor.Stem,"filename",NoSave,token);
                NoSave();
                await MacFieldProbe.Return(editor,editor.Stem,token);
                await opening.WaitAsync(token);
                Check(folders.SelectMany(f=>Directory.EnumerateFiles(f)).SequenceEqual([Path.Combine(folder,stem+".png")]),
                    "F10-26 ordinary Return saved exactly once to composed folder and filename");
            },token);
        }
        finally { if (editor.IsVisible) editor.Close(); }
    }
}

public partial class QuestionWindow
{
    internal async Task CheckMacQuestionField(string route,CancellationToken token)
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
            await MacFieldProbe.Menu(this,body,route,token);
            Check(body.Text=="这是一段回答","F10-26 read-only answer unchanged");
            return;
        }
        using var reply=new CompositionReply();
        using var transport=new HttpClient(reply);
        captureTestTransport=transport;
        connection=ChatConnection.Create("https://chat.invalid/v1/chat/completions","local","");
        Draft.Text="追问";
        await MacFieldProbe.Menu(this,Draft,route,token);
        await MacFieldProbe.WithPinyin(async ()=>
        {
            var text=await MacFieldProbe.Compose(this,Draft,route,()=>
            {
                if (reply.Calls!=0 || running!=null || queue.Count!=0 || history.Count!=0)
                    throw new IOException("Unexpected draft submission");
            },token);
            await MacFieldProbe.Return(this,Draft,token);
            await InkUndoCase.Until(()=>history.Count==1 && queue.Count==0 && running==null,"ordinary submit",token);
            Check(reply.Calls==1 && reply.Last==text,"F10-26 ordinary Return sends one complete draft to memory transport");
        },token);
    }
}
#endif
