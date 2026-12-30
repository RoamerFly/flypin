#if CLASSIC_NATIVE
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckAskPaste(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] ids=["text","image","multiline","busy"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_ASK_PASTE")?.Split(',',StringSplitOptions.TrimEntries) ?? ids;
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || app.Windows.Any(w=>w.IsVisible) ||
            requested.Except(ids).Any() || requested.Distinct().Count()!=requested.Length ||
            questions!=null || source!=null || tray!=null || canReactivate || LanguageService.Vision!=null)
            throw new IOException("Requires a detached editor and empty local question profile");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        foreach (var id in requested)
        {
            var chat=questions=new QuestionWindow(this);
            try { await chat.ExerciseAskPaste(id,limit.Token); }
            finally { chat.Close(); questions=null; }
        }
    }
}

public partial class QuestionWindow
{
    internal async Task ExerciseAskPaste(string id,CancellationToken token)
    {
        if (connection!=null || instructions.Length!=0 || pending.Count!=0 || running!=null || queue.Count!=0)
            throw new IOException("Expected a new offline conversation");
        using var reply=new FirstReply(id=="busy");
        using var client=new HttpClient(reply);
        captureTestTransport=client;
        connection=ChatConnection.Create(OfflineQuestionUri,OfflineQuestionModel,"");
        int textReads=0,imageReads=0;
        string? text=null;
        SKColor? swatch=null;
        Task<string?> Text()
        {
            ++textReads;
            return Task.FromResult(text);
        }
        Task<Bitmap?> Picture()
        {
            ++imageReads;
            if (swatch is not { } color) return Task.FromResult<Bitmap?>(null);
            using var source=new SKBitmap(72,48,SKColorType.Bgra8888,SKAlphaType.Premul);
            source.Erase(color);
            using var data=source.Encode(SKEncodedImageFormat.Png,100);
            using var stream=data.AsStream();
            return Task.FromResult<Bitmap?>(new Bitmap(stream));
        }
        pasteFixture=(Text,Picture);
        // A missed tunnel handler must fail the fixture, never reach the
        // native clipboard. SharedRules should fall through to its own editor.
        int bypassed=0;
        void BlockNative(object? sender,KeyEventArgs e)
        {
            if (e.Key is not (Key.Insert or Key.V)) return;
            ++bypassed;
            e.Handled=true;
        }
        foreach (var target in new Control[]{Draft,SharedRules,Reset})
            target.AddHandler(KeyDownEvent,BlockNative,RoutingStrategies.Tunnel);
        bool KeyAt(Control target,Key key,KeyModifiers modifiers=0)
        {
            if (!target.IsFocused) throw new IOException("Lost "+target.Name+" focus before "+key);
            var e=new KeyEventArgs { Key=key, KeyModifiers=modifiers, RoutedEvent=KeyDownEvent };
            target.RaiseEvent(e);
            return e.Handled;
        }
        async Task FocusOn(Control control)
        {
            control.Focus();
            await InkUndoCase.Until(()=>control.IsFocused,"question focus "+control.Name,token);
        }
        async Task Paste(Control target,bool insert)
        {
            int before=bypassed;
            bool handled=insert ? KeyAt(target,Key.Insert,KeyModifiers.Shift) : KeyAt(target,Key.V,DesktopKeys.Primary);
            await InkUndoCase.Until(()=>!selecting,id+" paste",token);
            if (!handled || bypassed!=before) throw new IOException("Unrouted paste "+target.Name);
        }
        async Task<JsonElement> Delivered(int count)
        {
            await InkUndoCase.Until(()=>running==null && queue.Count==0 && history.Count==count,
                id+" delivery "+count+" "+Status.Text,token);
            if (reply.Requests.Count!=count) throw new IOException("Unexpected request count "+reply.Requests.Count);
            var messages=reply.Requests.Last().Messages;
            return messages[messages.GetArrayLength()-1].GetProperty("content");
        }
        static string Lines(string? value)=>(value??"").ReplaceLineEndings("\n");
        try
        {
            Show();
            await InkUndoCase.Until(()=>Draft.IsEffectivelyVisible && Draft.Bounds.Width>0,id+" mounted",token);
            await FocusOn(Draft);
            if (id=="text")
            {
                Draft.Text="图中占位是什么意思？";
                Draft.SelectionStart=2;
                Draft.SelectionEnd=4;
                text="蓝色";
                await Paste(Draft,false);
                Check(Draft.Text=="图中蓝色是什么意思？" && pending.Count==0 && textReads==1 && imageReads==1,
                    "F08-15 primary paste replaces the selected text once, got "+Draft.Text);
                Draft.CaretIndex=Draft.SelectionStart=Draft.SelectionEnd=4;
                text="箭头";
                await Paste(Draft,true);
                const string question="图中蓝色箭头是什么意思？";
                Check(Draft.Text==question && textReads==2 && imageReads==2 && reply.Requests.IsEmpty,
                    "F08-15 Shift+Insert inserts plain text at caret without sending "+Draft.Text);
                await FocusOn(SharedRules);
                KeyAt(SharedRules,Key.V,DesktopKeys.Primary);
                Check(bypassed==1 && textReads==2 && imageReads==2 && Draft.Text==question,
                    "F08-15 rules paste remains in the rules editor");
                await FocusOn(Draft);
                KeyAt(Draft,Key.Enter);
                Check((await Delivered(1)).GetString()==question && string.IsNullOrEmpty(Draft.Text),
                    "F08-15 Enter transmits a single plain-text question");
            }
            else if (id=="image")
            {
                const string words="解释这一处";
                Draft.Text=words;
                text="不应插入这段文字";
                swatch=SKColors.Blue;
                await FocusOn(Reset);
                await Paste(Reset,false);
                Check(pending.Count==1 && RemovePasted.IsEnabled && Draft.Text==words && Draft.IsFocused &&
                    imageReads==1 && textReads==0 && reply.Requests.IsEmpty,
                    $"F08-15 primary paste outside the editors stages only a picture, pending={pending.Count} {Status.Text}");
                var prior=Attachments.Children.Single();
                swatch=SKColors.Teal;
                await Paste(Draft,true);
                Check(pending.Count==1 && Attachments.Children.Count==1 && Attachments.Children.Single()!=prior &&
                    Draft.Text==words && imageReads==2 && textReads==0 && reply.Requests.IsEmpty,
                    "F08-15 Shift+Insert replaces the previous pasted picture without auto-send");
                KeyAt(Draft,Key.Enter);
                var content=await Delivered(1);
                var data=content[1].GetProperty("image_url").GetProperty("url").GetString()!;
                using var image=SKBitmap.Decode(Convert.FromBase64String(data[(data.IndexOf(',')+1)..]));
                Check(content.GetArrayLength()==2 && content[0].GetProperty("text").GetString()==words &&
                    image is {Width:72,Height:48} && image.Pixels.All(p=>p==SKColors.Teal) &&
                    pending.Count==0 && !RemovePasted.IsEnabled && Attachments.Children.Count==0,
                    "F08-15 one follow-up includes only the final pasted pixels and typed prompt");
            }
            else if (id=="multiline")
            {
                text="第一行\r\n第二行";
                await Paste(Draft,false);
                Draft.CaretIndex=Draft.SelectionStart=Draft.SelectionEnd=Draft.Text!.Length;
                KeyAt(Draft,Key.Enter,KeyModifiers.Shift);
                Check(Lines(Draft.Text)=="第一行\n第二行\n" && reply.Requests.IsEmpty && queue.Count==0,
                    "F08-15 Shift+Enter adds one newline without submitting "+JsonSerializer.Serialize(Draft.Text));
                text="第三行？";
                await Paste(Draft,true);
                KeyAt(Draft,Key.Enter);
                Check(Lines((await Delivered(1)).GetString())=="第一行\n第二行\n第三行？",
                    "F08-15 multiline paste and shifted newline reach a single request intact");
            }
            else
            {
                Draft.Text="第一问";
                KeyAt(Draft,Key.Enter);
                await InkUndoCase.Until(()=>reply.Requests.Count==1 && running!=null,"pending first reply",token);
                Draft.Text="尚未准备好的追问";
                KeyAt(Draft,Key.Enter);
                KeyAt(Draft,Key.Enter,KeyModifiers.Control);
                Check(running is {IsCancellationRequested:false} && queue.Count==1 && reply.Requests.Count==1 &&
                    Draft.Text=="尚未准备好的追问","F08-15 Enter repeats neither queue nor stop an active answer");
                reply.Resume.TrySetResult();
                var first=await Delivered(1);
                Check(first.GetString()=="第一问" && Draft.Text=="尚未准备好的追问",
                    "F08-15 answering leaves the typed follow-up editable");
                KeyAt(Draft,Key.Enter);
                KeyAt(Draft,Key.Enter);
                var second=await Delivered(2);
                var messages=reply.Requests.Last().Messages;
                Check(second.GetString()=="尚未准备好的追问" && messages.GetArrayLength()==3 &&
                    messages[0].GetProperty("content").GetString()=="第一问" &&
                    messages[1].GetProperty("content").GetString()=="离线完成" && string.IsNullOrEmpty(Draft.Text),
                    "F08-15 the next Enter sends once with its preceding exchange");
            }
        }
        finally
        {
            reply.Resume.TrySetResult();
            Close();
            pasteFixture=null;
            captureTestTransport=null;
        }
    }
}
#endif
