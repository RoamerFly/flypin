#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static async Task TypeMacPinyin(Window host,TextBox input,bool multiline,CancellationToken token,Func<Task>? edit=null)
    {
        var rid=ProfileTestDesktop.RequireProfileDesktop();
        var workspace=Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!;
        if (!OperatingSystem.IsMacOS() || rid!=Environment.GetEnvironmentVariable("RID") ||
            Root!=Path.Combine(workspace,"artifacts","parity",rid,"controls-ime-mac") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            !MacPointer.MacCueAllowed()) throw new IOException("Hosted Mac and existing event permissions required");
        host.Activate();
        input.Focus();
        await InkUndoCase.Until(()=>host.IsActive && input.IsFocused,"native Pinyin focus",token);
        if (multiline)
        {
            // Establish the AppKit text client through the normal pointer path.
            await Task.Delay(300,token);
            var at=input.PointToScreen(new Avalonia.Point(input.Bounds.Width*.65,14));
            void Guard()
            {
                if (!host.IsActive || !input.IsFocused || !MacPointer.MacCueAllowed())
                    throw new IOException("Lost foreground style editor");
            }
            bool received=false;
            input.AddHandler(InputElement.PointerPressedEvent,(_,_)=>received=true,
                Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
            MacPointer.InkMouse(5,at,Guard);
            await Task.Delay(140,token);
            MacPointer.CueMouse(false,true,at,Guard);
            MacPointer.CueMouse(false,false,at,Guard);
            await InkUndoCase.Until(()=>received && input.IsFocused,"native label field click",token);
        }
        var presenter=input.GetVisualDescendants().OfType<TextPresenter>().Single();
        input.SelectionStart=input.SelectionEnd=input.CaretIndex=input.Text?.Length??0;
        string Content()=>(input.Text??"").ReplaceLineEndings("\n");
        bool Composing()=>!string.IsNullOrEmpty(presenter.PreeditText);
        string stage=multiline?"edit":"add";
        if (!multiline)
        {
            MacPointer.ImeKey(host,input,0,1UL<<17); // Shift+A before switching to Pinyin
            await InkUndoCase.Until(()=>Content()=="A","native uppercase A",token);
            MacPointer.ImeKey(host,input,49);
            await InkUndoCase.Until(()=>Content()=="A ","native space",token);
        }
        async Task Type(params ushort[] keys)
        {
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                MacPointer.ImeKey(host,input,key);
                await Task.Delay(105,token);
            }
        }
        async Task Compose()
        {
            if (multiline)
            {
                // A new native field can restore its document's previous
                // keyboard. Select Pinyin in the actual target field first.
                await MacPointer.VerifyEditSource(token);
                await Type(36); // Return
                await InkUndoCase.Until(()=>Content()=="A 你好\n","multiline Return",token);
            }
            var before=multiline?"A 你好\n":"A ";
            if (Content()!=before) throw new IOException("Unexpected initial label");
            await Type(45,34,4,0,31); // nihao
            await Task.Delay(480,token);
            if (!Composing() || Content()!=before)
                throw new IOException($"Pinyin {stage} did not start preedit. text={Content().ReplaceLineEndings("/")} marked={Composing()}");
            await Type(53); // Escape should dismiss the candidate, never the editor.
            await InkUndoCase.Until(()=>!Composing(),"cancel Pinyin",token);
            Check(host.IsActive && input.IsFocused && Content()==before,"F02-09 Mac "+stage+" native Escape cancelled preedit only");
            await Type(45,34,4,0,31);
            if (!Composing() || Content()!=before) throw new IOException("Missing second marked range");
            await Type(49); // Space accepts the top candidate.
            await InkUndoCase.Until(()=>Content()==before+"你好" && !Composing(),"commit native 你好",token);
            Check(host.IsActive && input.IsFocused,"F02-09 Mac "+stage+" selected 你好 once without closing");
            if (!multiline) await Type(36);
            else
            {
                bool delivered=false;
                input.AddHandler(InputElement.KeyDownEvent,(_,e)=>
                {
                    if (e.Key==Key.S && e.KeyModifiers==KeyModifiers.Meta) delivered=true;
                },Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
                MacPointer.ImeKey(host,input,1,1UL<<20); // Command+S
                await InkUndoCase.Until(()=>delivered,"native Cmd+S reached label",token);
                await Task.Delay(220,token);
                Check(input.IsFocused && Content()==before+"你好","F02-09 native Cmd+S kept editing");
            }
        }
        if (multiline) await Compose();
        else await MacPointer.WithPinyin(async ()=>
        {
            await Compose();
            await edit!();
        },token);
    }
}

internal static partial class MacPointer
{
    private const string ImeCarbon="/System/Library/Frameworks/Carbon.framework/Carbon";
    [DllImport(ImeCarbon)] private static extern nint TISCopyCurrentKeyboardInputSource();
    [DllImport(ImeCarbon)] private static extern nint TISCreateInputSourceList(nint properties,byte includeAll);
    [DllImport(ImeCarbon)] private static extern nint TISGetInputSourceProperty(nint source,nint property);
    [DllImport(ImeCarbon)] private static extern int TISSelectInputSource(nint source);
    [DllImport(ImeCarbon)] private static extern int TISEnableInputSource(nint source);
    [DllImport(ImeCarbon)] private static extern int TISDisableInputSource(nint source);
    [DllImport(Foundation)] private static extern byte CFBooleanGetValue(nint value);
    internal static void ImeKey(Window host,TextBox input,ushort key,ulong flags=0)
    {
        var front=Send(Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace")),
            sel_registerName("frontmostApplication"));
        if (!host.IsActive || !input.IsFocused || !MacCueAllowed() ||
            GetInteger(front,sel_registerName("processIdentifier"))!=Environment.ProcessId ||
            !(flags==0 && key is (45 or 34 or 4 or 0 or 31 or 36 or 49 or 53) ||
              flags==(1UL<<17) && key==0 || flags==(1UL<<20) && key==1))
            throw new IOException("Refusing native Pinyin input outside active editor");
        foreach (byte down in new byte[]{1,0})
        {
            var evt=CGEventCreateKeyboardEvent(0,key,down);
            if (evt==0) throw new IOException("No Pinyin key event");
            try { CGEventSetFlags(evt,flags); CGEventPost(0,evt); }
            finally { CFRelease(evt); }
        }
    }
    private static Func<CancellationToken,Task>? verifyEditSource;
    internal static Task VerifyEditSource(CancellationToken token) =>
        (verifyEditSource ?? throw new IOException("No selected Pinyin source"))(token);

    internal static async Task WithPinyin(Func<Task> body,CancellationToken token)
    {
        var lib=NativeLibrary.Load(ImeCarbon);
        nint Property(string name)=>Marshal.ReadIntPtr(NativeLibrary.GetExport(lib,"kTISProperty"+name));
        var id=Property("InputSourceID");
        var enabled=Property("InputSourceIsEnabled");
        var selectable=Property("InputSourceIsSelectCapable");
        string Name(nint source)
        {
            var text=TISGetInputSourceProperty(source,id);
            var bytes=new byte[512];
            return text!=0 && CFStringGetCString(text,bytes,bytes.Length,0x08000100)!=0
                ? Encoding.UTF8.GetString(bytes,0,Array.IndexOf(bytes,(byte)0)) : "";
        }
        bool Enabled(nint source)=>TISGetInputSourceProperty(source,enabled) is var p && p!=0 && CFBooleanGetValue(p)!=0;
        string Current()
        {
            var current=TISCopyCurrentKeyboardInputSource();
            if (current==0) return "";
            try { return Name(current); } finally { CFRelease(current); }
        }
        string[] ActiveModes()
        {
            var list=TISCreateInputSourceList(0,0);
            if (list==0) throw new IOException("Missing enabled input sources");
            try
            {
                return Enumerable.Range(0,(int)CFArrayGetCount(list)).Select(i=>CFArrayGetValueAtIndex(list,i))
                    .Where(Enabled).Select(Name).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
            }
            finally { CFRelease(list); }
        }
        var baseline=ActiveModes();
        var original=TISCopyCurrentKeyboardInputSource();
        var all=TISCreateInputSourceList(0,1);
        try
        {
            if (original==0 || all==0 || Name(original)=="") throw new IOException("Missing keyboard input source");
            var sources=Enumerable.Range(0,(int)CFArrayGetCount(all)).Select(i=>CFArrayGetValueAtIndex(all,i)).ToArray();
            var source=sources.FirstOrDefault(s=>Name(s) is "com.apple.inputmethod.SCIM.ITABC" or "com.apple.inputmethod.SCIM.Pinyin");
            if (source==0) throw new IOException("No Simplified Pinyin source. SCIM="+
                string.Join(',',sources.Select(Name).Where(n=>n.Contains("SCIM"))));
            var name=Name(source);
            bool added=!Enabled(source);
            Console.WriteLine($"::notice title=F02-09 IME::source={name} previouslyEnabled={!added}");
            var engine=sources.FirstOrDefault(s=>Name(s)=="com.apple.inputmethod.SCIM");
            bool enableEngine=engine!=0 && !Enabled(engine);
            Console.WriteLine("::notice title=F02-09 SCIM::"+string.Join(',',sources.Select(Name).Where(n=>n.Contains("SCIM"))));
            if (enableEngine && TISEnableInputSource(engine)!=0)
                throw new IOException("Cannot enable system SCIM engine");
            nint active=0;
            try
            {
                if (enableEngine) await Task.Delay(400,token);
                if (added && TISEnableInputSource(source) is int enable && enable!=0)
                    throw new IOException($"TIS enable {name} failed {enable}");
                // The includeAll list also contains disabled input modes. Re-query
                // the active list after the system has processed the enable.
                nint currentMode=0;
                for (int attempt=0;attempt<20;attempt++)
                {
                    await Task.Delay(125,token);
                    if (active!=0) CFRelease(active);
                    active=TISCreateInputSourceList(0,0);
                    if (active==0) continue;
                    var available=Enumerable.Range(0,(int)CFArrayGetCount(active))
                        .Select(i=>CFArrayGetValueAtIndex(active,i)).ToArray();
                    currentMode=available.FirstOrDefault(s=>Name(s)==name && Enabled(s));
                    if (currentMode!=0) break;
                    if (attempt==19) throw new IOException("No enabled "+name+" in "+
                        string.Join(',',available.Select(Name).Where(n=>n.Contains("SCIM"))));
                }
                if (currentMode==0) throw new IOException("No TIS active list");
                var cap=TISGetInputSourceProperty(currentMode,selectable);
                Console.WriteLine($"::notice title=F02-09 source::enabled={Enabled(currentMode)} sameRef={source==currentMode} selectable={cap!=0 && CFBooleanGetValue(cap)!=0}");
                int result=TISSelectInputSource(currentMode);
                if (result!=0) throw new IOException($"TIS select {name} failed {result}");
                await InkUndoCase.Until(()=>Current()==name,"select "+name,token);
                await Task.Delay(550,token);
                verifyEditSource=async ct=>
                {
                    await Task.Delay(420,ct);
                    Console.WriteLine($"::notice title=F02-09 edit keyboard::current={Current()} expected={name}");
                    if (Current()!=name && TISSelectInputSource(currentMode)!=0)
                        throw new IOException("Cannot select Pinyin for the second document");
                    await InkUndoCase.Until(()=>Current()==name,"select Pinyin in second editor",ct);
                    await Task.Delay(350,ct);
                };
                try { await body(); }
                catch (Exception error)
                {
                    Console.WriteLine("::error title=Mac input scenario::"+error.Message.ReplaceLineEndings(" "));
                    throw;
                }
            }
            finally
            {
                verifyEditSource=null;
                int restore=TISSelectInputSource(original);
                await Task.Delay(180);
                if (active!=0) CFRelease(active);
                bool RestoreState(string target,bool disable)
                {
                    var list=TISCreateInputSourceList(0,1);
                    if (list==0) throw new IOException("Cannot query current TIS input sources");
                    try
                    {
                        var fresh=Enumerable.Range(0,(int)CFArrayGetCount(list))
                            .Select(i=>CFArrayGetValueAtIndex(list,i)).FirstOrDefault(s=>Name(s)==target);
                        if (fresh==0) throw new IOException("Missing TIS mode "+target);
                        if (disable && Enabled(fresh))
                        {
                            int code=TISDisableInputSource(fresh);
                            Console.WriteLine($"::notice title=F02-09 IME::disable {target} result={code}");
                        }
                        return Enabled(fresh);
                    }
                    finally { CFRelease(list); }
                }
                if (added) RestoreState(name,true);
                await Task.Delay(200);
                if (enableEngine) RestoreState("com.apple.inputmethod.SCIM",true);
                await Task.Delay(300);
                // Disabling the engine can re-enable its default child mode.
                if (added && RestoreState(name,false))
                {
                    RestoreState(name,true);
                    await Task.Delay(300);
                }
                await Task.Delay(1200);
                bool stillOn=RestoreState(name,false);
                bool engineOn=engine!=0 && RestoreState("com.apple.inputmethod.SCIM",false);
                // The all-sources catalog retains a preferred child for a disabled
                // engine. Verify the entire enabled list, not just the selected ID.
                var after=ActiveModes();
                Console.WriteLine("::notice title=Mac input difference::added="+string.Join(',',after.Except(baseline))+
                    " removed="+string.Join(',',baseline.Except(after)));
                if (stillOn==added)
                    Console.WriteLine($"::warning title=F02-09 catalog::mode={stillOn} engine={engineOn} available={after.Contains(name)}");
                if (restore!=0 || Current()!=Name(original) || engine!=0 && engineOn==enableEngine ||
                    (Environment.GetEnvironmentVariable("FLYPIN_VERIFY_TIS")!="external" &&
                        (!baseline.SequenceEqual(after) || stillOn==added)))
                    throw new IOException($"Failed restoring input select={restore} current={Current()} original={Name(original)} mode={stillOn} engine={engineOn}");
                Console.WriteLine("::notice title=F02-09 IME::original keyboard and engine restored, verify full list at process exit");
            }
        }
        finally
        {
            if (original!=0) CFRelease(original);
            if (all!=0) CFRelease(all);
            NativeLibrary.Free(lib);
        }
    }
}
#endif
