using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Separate STA process. All paste messages target our own two native
// controls. Observe the inserted text and embedded image, never substitute
// GetClipboardData for a paste, or dispatch keyboard input to the desktop.
internal static class FeedbackPasteReceiver
{
    private const int Paste=0x302, PasteSpecial=0x400+64, GetOleInterface=0x400+60;
    private const int BitmapFormat=2, Dib=8, UnicodeText=13, DibV5=17;
    [DllImport("user32")] private static extern nint GetClipboardOwner();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] private static extern bool IsClipboardFormatAvailable(int format);
    [DllImport("user32",EntryPoint="SendMessageW")]
    private static extern nint Send(nint control,int message,nint format,nint argument);
    [DllImport("user32",EntryPoint="SendMessageW")]
    private static extern nint GetInterface(nint control,int message,nint parameter,out nint value);
    [DllImport("ole32")] private static extern int OleDraw(nint obj,int aspect,nint dc,ref Rect bounds);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ReObject
    {
        public int Size,Position;
        public Guid Class;
        public nint Object,Storage,Site;
        public int Width,Height,Aspect,Flags,User;
    }
    [ComImport,Guid("00020D00-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRichEditOle
    {
        [PreserveSig] int GetClientSite(out nint site);
        [PreserveSig] int GetObjectCount();
        [PreserveSig] int GetLinkCount();
        [PreserveSig] int GetObject(int index,ref ReObject item,int flags);
    }

    private static string Env(string name)=>Environment.GetEnvironmentVariable(name) ?? "";
    private static void Require(bool ok,string message)
    {
        if (!ok) throw new IOException(message);
    }

    // Ask RichEdit for the object in its own document. Render the embedded
    // OLE content at source dimensions into a private bitmap, without taking
    // a screenshot or copying anything back to the clipboard.
    private static Bitmap? EmbeddedImage(RichTextBox rich,Size size)
    {
        Require(GetInterface(rich.Handle,GetOleInterface,0,out nint pointer)!=0 && pointer!=0,
            "No native RichEdit OLE interface");
        var doc=(IRichEditOle)Marshal.GetObjectForIUnknown(pointer);
        Marshal.Release(pointer);
        var item=new ReObject { Size=Marshal.SizeOf<ReObject>() };
        try
        {
            int count=doc.GetObjectCount();
            if (count==0) return null;
            Require(count==1 && doc.GetLinkCount()==0,"Unexpected multiple or linked objects");
            Marshal.ThrowExceptionForHR(doc.GetObject(0,ref item,1)); // REO_GETOBJ_POLEOBJ
            Require(item.Object!=0 && size.Width>0 && size.Height>0,"Unexpected embedded object");
            var bitmap=new Bitmap(size.Width,size.Height,PixelFormat.Format24bppRgb);
            try
            {
                using var graphics=Graphics.FromImage(bitmap);
                graphics.Clear(Color.Magenta);
                var bounds=new Rect { Right=size.Width,Bottom=size.Height };
                nint dc=graphics.GetHdc();
                try { Marshal.ThrowExceptionForHR(OleDraw(item.Object,1,dc,ref bounds)); }
                finally { graphics.ReleaseHdc(dc); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        finally
        {
            if (item.Object!=0) Marshal.Release(item.Object);
            Marshal.ReleaseComObject(doc);
        }
    }

    private static void CheckPixels(Bitmap actual,Bitmap expected)
    {
        Require(actual.Width==516 && actual.Height>182 &&
            actual.GetPixel(42,42).ToArgb()==Color.FromArgb(20,60,90).ToArgb() &&
            actual.GetPixel(294,42)!=actual.GetPixel(42,42) &&
            actual.GetPixel(62,76).ToArgb()==unchecked((int)0xffca2430) &&
            actual.GetPixel(314,76).ToArgb()==unchecked((int)0xffca2430),
            "RichEdit baseline, retake or two cover marks differ");
        for (int y=0;y<actual.Height;y++)
        for (int x=0;x<actual.Width;x++)
            if (actual.GetPixel(x,y).ToArgb()!=expected.GetPixel(x,y).ToArgb())
                throw new IOException($"Embedded sheet differs at {x},{y} including labels or caption");
    }

    private static void Verify(string mode,string directory,Process sender,Action<string> log)
    {
        void Owner()
        {
            nint hwnd=GetClipboardOwner();
            Require(!sender.HasExited && hwnd!=0 && GetWindowThreadProcessId(hwnd,out uint id)!=0 && id==sender.Id,
                "Clipboard is not owned by the isolated FlyPin process");
        }
        Owner();
        Require(uint.Parse(File.ReadAllText(Path.Combine(directory,"ready")),CultureInfo.InvariantCulture)==
            GetClipboardSequenceNumber(),"Clipboard changed before paste");
        bool image=mode!="text",text=mode!="image";
        var available=new[]{Dib,BitmapFormat,DibV5}.Where(IsClipboardFormatAvailable).ToArray();
        bool hasText=IsClipboardFormatAvailable(UnicodeText);
        log($"offered bitmap formats [{string.Join(',',available)}], Unicode text {hasText}");
        Require((available.Length>0)==image && hasText==text,"Unexpected Windows clipboard formats");
        var first=new DateTime(2023,3,2,14,36,0);
        var last=new DateTime(2023,3,3,14,45,0);
        string expected=$"前后对照  ·  240 × 120 px\n基准 {first:g}  /  复拍 {last:g}  /  "+
            (mode=="text"?"未检出显著差异":"橙色区域发生变化")+"\n复核 "+mode+" 甲与乙";
        using var reference=image ? new Bitmap(Path.Combine(directory,"expected.png")) : null;
        using var host=new Form { Text="FlyPin clipboard receiver",ClientSize=new Size(640,500) };
        var rich=new RichTextBox { Dock=DockStyle.Fill,DetectUrls=false };
        var plain=new TextBox { Dock=DockStyle.Top,Multiline=true,Height=130 };
        host.Controls.Add(rich);
        host.Controls.Add(plain);
        host.Show();
        Application.DoEvents();
        void Insert(TextBoxBase field,int format=0)
        {
            field.Clear();
            field.Focus();
            Owner();
            Send(field.Handle,format==0 ? Paste : PasteSpecial,format,0);
            Application.DoEvents();
            Owner();
        }
        Insert(plain);
        Require(plain.Text.ReplaceLineEndings("\n")== (text?expected:""),"EDIT default paste mismatch");
        log(text ? "EDIT default = exact text, timestamps, note and "+(mode=="text"?"no changes":"changes") :
            "EDIT default = empty for image only");
        Insert(rich);
        using var inserted=EmbeddedImage(rich,reference?.Size ?? Size.Empty);
        bool gotText=rich.Text.ReplaceLineEndings("\n")==expected;
        log("RichEdit default = "+(inserted!=null ? "embedded image" : gotText ? "exact text" :
            $"unmatched ({rich.Text.Length} characters)"));
        if (inserted!=null) CheckPixels(inserted,reference!);
        if (mode=="text") Require(gotText && inserted==null,"Expected text-only RichEdit paste");
        if (mode=="image") Require(inserted!=null,"Image-only RichEdit default paste did not insert an image");
        if (mode=="both")
        {
            Require(inserted!=null || gotText,"Neither requested default format arrived");
            if (inserted==null)
            {
                // RichEdit picks one format on WM_PASTE. Exercise the other
                // through the native Paste Special operation, separately.
                bool pasted=false;
                foreach (int format in available)
                {
                    Insert(rich,format);
                    using var special=EmbeddedImage(rich,reference!.Size);
                    if (special==null) continue;
                    CheckPixels(special,reference);
                    log("RichEdit Paste Special = embedded image, format "+format);
                    pasted=true;
                    break;
                }
                Require(pasted,"RichEdit rejected all offered image formats on Paste Special");
            }
            else
            {
                Insert(rich,UnicodeText);
                Require(rich.Text.ReplaceLineEndings("\n")==expected,"RichEdit Unicode Paste Special mismatch");
                log("RichEdit Paste Special = exact Unicode text");
            }
        }
        if (image) log($"embedded {reference!.Width}x{reference.Height} matches every RGB pixel, baseline left, retake right, both marks, dates and note");
    }

    private static void Run(string temp,string mode,Action<string> log)
    {
        string session=Path.Combine(temp,"flypin-feedback-session");
        string folder=Path.Combine(session,mode);
        string program=Path.Combine(temp,"flypin-feedback-publish","FlyPin.Save.exe");
        Require(File.Exists(program) && !Path.Exists(folder) && !Path.Exists(Path.Combine(Path.GetDirectoryName(program)!,"env")),
            "Expected a new feedback publish and empty profile");
        var info=new ProcessStartInfo(program) { UseShellExecute=false,WorkingDirectory=session,ArgumentList={folder} };
        info.Environment.Clear();
        foreach (string variable in new[]{"SystemRoot","WINDIR","SystemDrive","COMSPEC","GITHUB_RUN_ID","GITHUB_ACTIONS",
                     "RUNNER_OS","RUNNER_ENVIRONMENT","RUNNER_TEMP"}) info.Environment[variable]=Env(variable);
        info.Environment["PATH"]=Environment.SystemDirectory;
        foreach (string field in new[]{"USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP"}) info.Environment[field]=session;
        info.Environment["DOTNET_EnableDiagnostics"]="0";
        info.Environment["FLYPIN_FEEDBACK_RECEIVER_PID"]=Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        using var sender=Process.Start(info) ?? throw new IOException("Could not launch isolated FlyPin");
        string result=Path.Combine(folder,"result.txt");
        try
        {
            var timer=Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(folder,"ready")))
            {
                if (sender.HasExited || timer.Elapsed.TotalSeconds>21)
                    throw new IOException(File.Exists(result)?File.ReadLines(result).First():"FlyPin did not publish feedback");
                Thread.Sleep(20);
            }
            Verify(mode,folder,sender,log);
            File.WriteAllText(Path.Combine(folder,"pasted"),"ok");
            Require(sender.WaitForExit(5000) && sender.ExitCode==0 && File.ReadAllText(result).StartsWith("PASS "),
                "FlyPin failed to finish after paste");
        }
        finally { if (!sender.HasExited) { sender.Kill(); sender.WaitForExit(3000); } }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string temp=Env("RUNNER_TEMP");
        Require(OperatingSystem.IsWindows() && Env("GITHUB_ACTIONS")=="true" && Env("RUNNER_OS")=="Windows" &&
            Env("RUNNER_ENVIRONMENT")=="github-hosted" && ulong.TryParse(Env("GITHUB_RUN_ID"),out _) &&
            Path.IsPathFullyQualified(temp) && Environment.ProcessPath==Path.Combine(temp,"flypin-feedback-receiver","FeedbackPasteReceiver.exe") &&
            args.Length>0 && args.All(m=>m is "both" or "image" or "text") && args.Distinct().Count()==args.Length,
            "Requires a dedicated hosted Windows clipboard job with explicit modes");
        string session=Path.Combine(temp,"flypin-feedback-session"), proof=Path.Combine(temp,"flypin-feedback-proof");
        Require(!Path.Exists(session) && !Path.Exists(proof),"Session and proof directories must be fresh");
        Directory.CreateDirectory(session);
        Directory.CreateDirectory(proof);
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("zh-CN");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.OleRequired();
        int failed=0;
        foreach (string mode in args)
        {
            void Log(string step)
            {
                string line=$"F05-23 {mode} {step}";
                File.AppendAllText(Path.Combine(proof,"checks.txt"),line+"\n");
                Console.WriteLine(line);
            }
            try { Run(temp,mode,Log); Log("PASS"); }
            catch (Exception error) { ++failed; Log("FAIL "+error.GetType().Name+" "+error.Message); }
        }
        return failed==0 ? 0 : 1;
    }
}
